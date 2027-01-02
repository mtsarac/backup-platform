#!/usr/bin/env python3
"""Exercise evidence rejection and, optionally, the real Windows SSH wrappers."""
import argparse
import hashlib
import importlib.util
import io
import json
import os
import re
import subprocess
import tempfile
import unittest
import uuid
from pathlib import Path
from contextlib import redirect_stdout
from types import SimpleNamespace
from unittest.mock import patch

REPO = Path(__file__).resolve().parents[2]
CHECKER = REPO / 'scripts/lib/assert-test-results.py'


class TestEvidence(unittest.TestCase):
    def check_result(self, total, executed, passed, outcomes, expected_success):
        rows = ''.join(f'<UnitTestResult outcome="{outcome}" />' for outcome in outcomes)
        content = f'''<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>{rows}</Results><ResultSummary><Counters total="{total}" executed="{executed}" passed="{passed}" /></ResultSummary></TestRun>'''
        with tempfile.TemporaryDirectory(prefix='bp-script-evidence-') as directory:
            path = Path(directory) / 'results.trx'
            path.write_text(content)
            result = subprocess.run(['python3', str(CHECKER), str(path)], capture_output=True, text=True, timeout=10, check=False)
        self.assertEqual(result.returncode == 0, expected_success, result.stdout + result.stderr)

    def test_executed_passing_selection_is_accepted(self):
        self.check_result(2, 2, 2, ['Passed', 'Passed'], True)

    def test_zero_selected_tests_is_not_success(self):
        self.check_result(0, 0, 0, [], False)

    def test_all_skipped_tests_is_not_success(self):
        self.check_result(2, 0, 0, ['NotExecuted', 'NotExecuted'], False)

    def test_partially_skipped_selection_is_not_full_acceptance(self):
        self.check_result(2, 1, 1, ['Passed', 'NotExecuted'], False)

    def test_failed_test_is_not_success(self):
        self.check_result(2, 2, 1, ['Passed', 'Failed'], False)

    def test_incomplete_evidence_is_rejected(self):
        self.check_result(2, 2, 2, ['Passed'], False)

    def test_missing_evidence_is_rejected(self):
        with tempfile.TemporaryDirectory(prefix='bp-script-evidence-') as directory:
            result = subprocess.run(['python3', str(CHECKER), str(Path(directory) / 'absent.trx')], capture_output=True, timeout=10, check=False)
        self.assertNotEqual(result.returncode, 0)


class RuntimeCleanup(unittest.TestCase):
    def test_original_failure_survives_successful_preceding_cleanup(self):
        with tempfile.TemporaryDirectory(prefix='bp-cleanup-contract-') as directory:
            owned = Path(directory) / 'owned-runtime'
            owned.mkdir()
            (owned / 'credential-fixture').write_text('disposable fixture')
            result = subprocess.run([
                'bash', '-c',
                'source "$1"; register_cleanup_dir "$2"; true; cleanup_runtime 7',
                'cleanup-contract', str(REPO / 'scripts/lib/common.sh'), str(owned),
            ], capture_output=True, text=True, timeout=10, check=False)
            self.assertEqual(result.returncode, 7)
            self.assertFalse(owned.exists())


class DisposableDatabases(unittest.TestCase):
    def test_restore_exports_isolated_endpoints_and_cleans_up(self):
        with tempfile.TemporaryDirectory(prefix='bp-disposable-contract-') as directory:
            root = Path(directory)
            fake = root / 'docker'
            fake.write_text('''#!/usr/bin/env python3
import json, os, sys
args = sys.argv[1:]
with open(os.environ['BP_DOCKER_CALLS'], 'a') as calls:
    calls.write(json.dumps(args) + '\\n')
if args[0] == 'inspect':
    template = args[args.index('--format') + 1]
    if '.State.Running' in template: print('true')
    elif '5432/tcp' in template: print('45101')
    elif 'target' in args[-1]: print('45103')
    else: print('45102')
elif args[0] == 'logs':
    print('SQL Server is now ready for client connections')
''')
            fake.chmod(0o700)
            calls = root / 'calls'
            env = {**os.environ, 'PATH': str(root) + os.pathsep + os.environ['PATH'],
                   'TMPDIR': str(root), 'BP_CREDENTIAL_FILE': str(root / 'absent'),
                   'BP_DOCKER_CALLS': str(calls),
                   'BACKUP_PLATFORM_TEST_MSSQL_HOST': 'production.invalid',
                   'BACKUP_PLATFORM_TEST_MSSQL_PASSWORD': 'existing-secret'}
            env.pop('BP_COMMON_LOADED', None)
            command = ['bash', str(REPO / 'scripts/database/with-disposable-databases.sh'), '--restore', '--',
                       'python3', '-c', 'import os; e=os.environ; assert e["BACKUP_PLATFORM_TEST_MSSQL_HOST"] == "127.0.0.1"; assert e["BACKUP_PLATFORM_TEST_MSSQL_PORT"] == "45102"; assert e["BACKUP_PLATFORM_TEST_MSSQL_RESTORE_TARGET_PORT"] == "45103"; assert "Port=45101" in e["BACKUP_PLATFORM_TEST_CONNECTION_STRING"]; assert e["BACKUP_PLATFORM_TEST_MSSQL_PASSWORD"] != "existing-secret"; assert os.path.isdir(e["BACKUP_PLATFORM_TEST_MSSQL_STAGING_AGENT_DIR"])']
            result = subprocess.run(command, env=env, capture_output=True, text=True, timeout=20, check=False)
            self.assertEqual(result.returncode, 0, result.stderr)
            recorded = [json.loads(line) for line in calls.read_text().splitlines()]
            runs = [args for args in recorded if args[0] == 'run']
            self.assertEqual(len(runs), 3)
            self.assertTrue(all(any(arg.startswith('127.0.0.1::') for arg in args) for args in runs))
            self.assertEqual(len([args for args in recorded if args[:2] == ['rm', '--force']]), 3)
            self.assertFalse(any(root.glob('bp-local.*')))


class DownloadFixture(unittest.TestCase):
    def setUp(self):
        spec = importlib.util.spec_from_file_location('download_smoke', REPO / 'scripts/frontend/download-smoke-fixture.py')
        self.fixture = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.fixture)
        self.clock = 0
        self.polls = 0
        self.state = {'tenantId': 'tenant', 'agents': {}, 'artifacts': {}}
        self.options = SimpleNamespace(state='/unused/state.json', timeout=3, agent_name='smoke',
                                       sql_host='localhost', sql_port=1433, database='smoke', sql_login_file=None,
                                       provider='central', upload_limit=0)

    def sleep(self, seconds):
        self.clock += seconds

    def call(self, method, path, *args, **kwargs):
        if path.endswith('/agents'):
            return 200, [{'agentId': 'agent', 'hostName': 'smoke', 'connectivity': 'online'}]
        if path.endswith('/backup-jobs'):
            return 201, {'id': 'job'}
        if path.endswith('/runs'):
            return 202, {'id': 'run'}
        if path.endswith('/backup-runs/run'):
            self.polls += 1
            return 200, {'status': 'Pending' if self.polls == 1 else 'Succeeded',
                         'attempts': [{'artifacts': [{'id': 'artifact', 'artifactChecksum': 'sha256', 'sizeBytes': 1}]}]}
        self.fail('Unexpected fixture request: ' + path)

    def invoke(self):
        with patch.object(self.fixture, 'tenant_api', return_value=(self.state, self)), \
             patch.object(self.fixture.shared, 'store_sql_login', return_value='stored-login'), \
             patch.object(self.fixture.shared, 'write_private'), \
             patch.object(self.fixture.time, 'monotonic', side_effect=lambda: self.clock), \
             patch.object(self.fixture.time, 'sleep', side_effect=self.sleep), redirect_stdout(io.StringIO()):
            self.fixture.backup(self.options)

    def test_starts_without_exhausting_timeout(self):
        self.invoke()
        self.assertEqual(self.state['artifacts']['central']['id'], 'artifact')
        self.assertEqual(self.clock, 1)



class BackendRunners(unittest.TestCase):
    """Exercise real runner routing and fail-closed evidence without building .NET."""

    def setUp(self):
        self.runtime = tempfile.TemporaryDirectory(prefix='bp-runner-contract-')
        self.addCleanup(self.runtime.cleanup)
        self.root = Path(self.runtime.name)
        self.bin = self.root / 'bin'
        self.bin.mkdir()
        self.log = self.root / 'dotnet-calls.jsonl'
        fake_dotnet = self.bin / 'dotnet'
        fake_dotnet.write_text('''#!/usr/bin/env python3
import json
import os
from pathlib import Path
import sys

arguments = sys.argv[1:]
with open(os.environ['BP_CONTRACT_CALLS'], 'a') as calls:
    calls.write(json.dumps(arguments) + '\\n')
failure = int(os.environ.get('BP_CONTRACT_DOTNET_EXIT', '0'))
if failure:
    sys.exit(failure)
directory = Path(arguments[arguments.index('--results-directory') + 1])
outcome = os.environ.get('BP_CONTRACT_OUTCOME', 'Passed')
total = 0 if outcome == 'Empty' else 1
executed = 0 if outcome in ('Empty', 'NotExecuted') else 1
passed = 1 if outcome == 'Passed' else 0
rows = '' if outcome == 'Empty' else f'<UnitTestResult outcome=\"{outcome}\" />'
(directory / 'result.trx').write_text(f'<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><Results>{rows}</Results><ResultSummary><Counters total=\"{total}\" executed=\"{executed}\" passed=\"{passed}\" /></ResultSummary></TestRun>')
''')
        fake_dotnet.chmod(0o700)
        self.environment = {
            **os.environ,
            'PATH': str(self.bin) + os.pathsep + os.environ['PATH'],
            'BP_CREDENTIAL_FILE': str(self.root / 'absent-credentials'),
            'BP_CONTRACT_CALLS': str(self.log),
            'BACKUP_PLATFORM_TEST_CONNECTION_STRING': '',
            'TMPDIR': str(self.root),
        }
        self.environment.pop('BP_COMMON_LOADED', None)

    def invoke(self, runner, *arguments, **overrides):
        return subprocess.run(
            [str(REPO / 'scripts/integration' / runner), *arguments],
            env={**self.environment, **overrides}, capture_output=True, text=True, timeout=10, check=False)

    def calls(self):
        return [json.loads(line) for line in self.log.read_text().splitlines()] if self.log.exists() else []

    def test_help_requires_neither_dotnet_execution_nor_database_credentials(self):
        for runner in ('run-backend-tests.sh', 'run-postgres-tests.sh'):
            with self.subTest(runner=runner):
                result = self.invoke(runner, '--help', BACKUP_PLATFORM_TEST_CONNECTION_STRING='')
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertIn('Usage:', result.stdout)
        self.assertEqual(self.calls(), [])

    def test_invalid_or_ambiguous_selections_fail_before_running_tests(self):
        options = [
            ('run-backend-tests.sh', '--project'),
            ('run-backend-tests.sh', '--project', 'integration'),
            ('run-backend-tests.sh', '--filter', 'FullyQualifiedName~Retention'),
            ('run-backend-tests.sh', '--project', 'unit', '--filter'),
            ('run-backend-tests.sh', '--project', 'unit', '--filter', ''),
            ('run-backend-tests.sh', '--project', 'agent', '--connectivity'),
            ('run-postgres-tests.sh', '--filter'),
            ('run-postgres-tests.sh', '--filter', ''),
            ('run-postgres-tests.sh', '--filter', '--no-build'),
        ]
        for runner, *arguments in options:
            with self.subTest(arguments=arguments):
                self.assertNotEqual(self.invoke(runner, *arguments).returncode, 0)
        self.assertEqual(self.calls(), [])

    def test_default_is_unit_architecture_and_filtered_agent_without_postgres(self):
        result = self.invoke('run-backend-tests.sh')
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        calls = self.calls()
        self.assertEqual([next(a for a in call if a.startswith('tests/')) for call in calls],
                         ['tests/unit-tests', 'tests/architecture-tests', 'tests/agent-tests'])
        self.assertTrue(all('--no-build' not in call for call in calls))
        self.assertTrue(all('--filter' not in call for call in calls[:2]))
        self.assertEqual(calls[2][calls[2].index('--filter') + 1],
                         'FullyQualifiedName!~ConnectivityServiceTests')

    def test_full_backend_selection_keeps_connectivity(self):
        result = self.invoke('run-backend-tests.sh', '--connectivity')
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(self.calls()), 3)
        self.assertTrue(all('--filter' not in call for call in self.calls()))

    def test_named_filtered_project_routes_one_build_and_reuses_only_explicitly(self):
        expression = 'FullyQualifiedName~Retention|FullyQualifiedName~DeleteReplica'
        for no_build in (False, True):
            with self.subTest(no_build=no_build):
                self.log.unlink(missing_ok=True)
                options = ['--project', 'unit', '--filter', expression]
                if no_build:
                    options.append('--no-build')
                result = self.invoke('run-backend-tests.sh', *options)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                calls = self.calls()
                self.assertEqual(len(calls), 1)
                self.assertIn('tests/unit-tests', calls[0])
                self.assertEqual(calls[0][calls[0].index('--filter') + 1], expression)
                self.assertEqual('--no-build' in calls[0], no_build)

    def test_named_agent_project_does_not_silently_exclude_connectivity(self):
        result = self.invoke('run-backend-tests.sh', '--project', 'agent')
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(len(self.calls()), 1)
        self.assertIn('tests/agent-tests', self.calls()[0])
        self.assertNotIn('--filter', self.calls()[0])

    def test_postgres_filter_narrows_the_existing_acceptance_selection(self):
        expression = 'FullyQualifiedName~RetentionAudit|FullyQualifiedName~AgentReplicaDeletionAudit'
        result = self.invoke('run-postgres-tests.sh', '--filter', expression, '--no-build')
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        calls = self.calls()
        self.assertEqual(len(calls), 1)
        self.assertIn('tests/integration-tests', calls[0])
        self.assertIn('--no-build', calls[0])
        self.assertEqual(calls[0][calls[0].index('--filter') + 1],
                         f'(FullyQualifiedName!~MsSql&FullyQualifiedName!~BackupPipelineSmoke)&({expression})')

    def test_unfiltered_postgres_keeps_the_full_existing_acceptance_selection(self):
        result = self.invoke('run-postgres-tests.sh')
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        calls = self.calls()
        self.assertEqual(len(calls), 1)
        self.assertIn('tests/integration-tests', calls[0])
        self.assertNotIn('--no-build', calls[0])
        self.assertEqual(calls[0][calls[0].index('--filter') + 1],
                         'FullyQualifiedName!~MsSql&FullyQualifiedName!~BackupPipelineSmoke')

    def test_original_failure_stops_the_selection_and_is_preserved(self):
        result = self.invoke('run-backend-tests.sh', BP_CONTRACT_DOTNET_EXIT='7')
        self.assertEqual(result.returncode, 7, result.stdout + result.stderr)
        self.assertEqual(len(self.calls()), 1)

    def test_empty_skipped_and_failed_evidence_remain_failures(self):
        for outcome in ('Empty', 'NotExecuted', 'Failed'):
            with self.subTest(outcome=outcome):
                result = self.invoke('run-backend-tests.sh', '--project', 'unit', BP_CONTRACT_OUTCOME=outcome)
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)


class WindowsTransport(unittest.TestCase):
    def invoke(self, *arguments):
        return subprocess.run([str(REPO / 'scripts/windows/run-powershell.sh'), *arguments], capture_output=True, text=True, timeout=30, check=False)

    def test_remote_command_failures_propagate(self):
        result = self.invoke('--command', "throw 'Expected transport contract failure.'")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Expected transport contract failure.', result.stdout + result.stderr)

    def test_file_payload_completes_without_waiting_for_stdin_eof(self):
        result = self.invoke('--file', str(REPO / 'scripts/windows/Agent-Service.ps1'), '--', '-Action', 'status')
        self.assertEqual(result.returncode, 0)

    def test_file_failures_and_literal_arguments_propagate(self):
        sentinel = 'C:\\ProgramData\\BackupLiteralSmoke-' + uuid.uuid4().hex + '.txt'
        absent = self.invoke('--command', f"if (Test-Path -LiteralPath '{sentinel}') {{ throw 'Sentinel already exists.' }}")
        self.assertEqual(absent.returncode, 0)
        literal = f"C:\\invalid '$([IO.File]::WriteAllText('{sentinel}', 'unexpected'))' ; $null & path"
        try:
            result = self.invoke('--file', str(REPO / 'scripts/windows/Onboarding-Smoke.ps1'), '--', '-Action', 'prepare', '-RootDirectory', literal)
            self.assertNotEqual(result.returncode, 0)
            untouched = self.invoke('--command', f"if (Test-Path -LiteralPath '{sentinel}') {{ throw 'A literal argument executed.' }}")
            self.assertEqual(untouched.returncode, 0)
        finally:
            self.invoke('--command', f"if (Test-Path -LiteralPath '{sentinel}') {{ Remove-Item -LiteralPath '{sentinel}' -Force }}")

    def test_native_binary_transfer_checks_bytes_and_explicit_overwrite(self):
        root = 'C:\\ProgramData\\BackupTransportSmoke-' + uuid.uuid4().hex
        destination = root + '\\payload.bin'
        created = self.invoke('--command', f"New-Item -ItemType Directory -Path '{root}' | Out-Null")
        self.assertEqual(created.returncode, 0)
        try:
            with tempfile.TemporaryDirectory(prefix='bp-transport-contract-') as directory:
                path = Path(directory) / 'payload.bin'
                original = os.urandom(2 * 1024 * 1024) + bytes([0, 255, 13, 10])
                path.write_bytes(original)
                wrapper = str(REPO / 'scripts/windows/copy-to-vm.sh')
                copied = subprocess.run([wrapper, str(path), destination], capture_output=True, text=True, timeout=30, check=False)
                self.assertEqual(copied.returncode, 0, copied.stdout + copied.stderr)
                original_hash = hashlib.sha256(original).hexdigest().upper()
                observed = self.invoke('--command', f"(Get-FileHash -LiteralPath '{destination}' -Algorithm SHA256).Hash")
                self.assertIn(original_hash, observed.stdout)
                replacement = b'explicit replacement only' + bytes([0])
                path.write_bytes(replacement)
                refused = subprocess.run([wrapper, str(path), destination], capture_output=True, text=True, timeout=30, check=False)
                self.assertNotEqual(refused.returncode, 0)
                observed = self.invoke('--command', f"(Get-FileHash -LiteralPath '{destination}' -Algorithm SHA256).Hash")
                self.assertIn(original_hash, observed.stdout)
                replaced = subprocess.run([wrapper, '--force', str(path), destination], capture_output=True, text=True, timeout=30, check=False)
                self.assertEqual(replaced.returncode, 0, replaced.stdout + replaced.stderr)
                observed = self.invoke('--command', f"(Get-FileHash -LiteralPath '{destination}' -Algorithm SHA256).Hash")
                self.assertIn(hashlib.sha256(replacement).hexdigest().upper(), observed.stdout)
        finally:
            removed = self.invoke('--command', f"Remove-Item -LiteralPath '{root}' -Recurse -Force")
            self.assertEqual(removed.returncode, 0)

class SetupContract(unittest.TestCase):
    def test_no_bootstrap_command_service_or_variable_remains(self):
        for relative in ('docker-compose.yml', 'deploy/docker-compose.prod.yml', 'deploy/docker-compose.traefik.yml'):
            text = (REPO / relative).read_text(encoding='utf-8')
            self.assertNotIn('bootstrap:', text, relative)
            self.assertNotIn('--bootstrap-user', text, relative)
            self.assertNotIn('BACKUP_PLATFORM_BOOTSTRAP', text, relative)
            self.assertNotIn('BOOTSTRAP_ADMIN', text, relative)
        start = (REPO / 'scripts/dev/start.sh').read_text(encoding='utf-8')
        self.assertNotIn('--bootstrap-user', start)
        self.assertNotIn('BACKUP_PLATFORM_BOOTSTRAP', start)
        self.assertIn('scripts/dev/accounts.py" setup', start)
        self.assertIn('scripts/dev/accounts.py" seed', start)
        self.assertIn('ASPNETCORE_ENVIRONMENT=Development', start)
        self.assertIn('Secrets__DataProtection__KeysDirectory', start)

    def test_production_compose_files_share_optional_certificate_settings(self):
        for relative in ('deploy/docker-compose.prod.yml', 'deploy/docker-compose.traefik.yml'):
            text = (REPO / relative).read_text(encoding='utf-8')
            self.assertIn('AgentSecurity__Mtls__IssuerDirectory: /app/agent-ca', text, relative)
            self.assertIn('Secrets__DataProtection__KeysDirectory: /app/dp-keys', text, relative)
            self.assertIn('Secrets__DataProtection__CertificatePath: ${DATA_PROTECTION_CERT_FILE:-}', text, relative)
            self.assertIn('Secrets__DataProtection__CertificatePassword: ${DATA_PROTECTION_CERT_PASSWORD:-}', text, relative)
            self.assertIn('AgentSecurity__Mtls__IssuerPfxPath: ${AGENT_MTLS_ISSUER_PFX_PATH:-}', text, relative)
            self.assertIn('AGENT_MTLS_ISSUER_PASSWORD: ${AGENT_MTLS_ISSUER_PASSWORD:-}', text, relative)
            self.assertNotIn('DATA_PROTECTION_CERT_PASSWORD:?', text, relative)
            self.assertNotIn('DATA_PROTECTION_CERT_FILE:?', text, relative)
            self.assertNotIn('AGENT_MTLS_ISSUER_PASSWORD:?', text, relative)
            self.assertNotIn('run/data-protection/certificate.pfx', text, relative)
            self.assertNotIn('run/agent-ca/issuer.pfx', text, relative)

class MetricsContract(unittest.TestCase):
    def test_no_compose_file_publishes_the_api_metrics_port(self):
        for relative in ('deploy/docker-compose.prod.yml', 'deploy/docker-compose.traefik.yml', 'docker-compose.yml'):
            lines = (REPO / relative).read_text(encoding='utf-8').splitlines()
            self.assertNotIn('9464', '\n'.join(lines), relative)
            start = next(i for i, line in enumerate(lines) if line == '  api:')
            block = []
            for line in lines[start + 1:]:
                if line.startswith('  ') and not line.startswith('   ') and line.strip():
                    break
                block.append(line)
            self.assertFalse(any(line.strip().startswith('ports:') for line in block), f'{relative} publishes an api port')

    def test_image_healthcheck_uses_liveness_and_does_not_expose_metrics_port(self):
        text = (REPO / 'backup-backend/Dockerfile').read_text(encoding='utf-8')
        healthcheck = text[text.index('HEALTHCHECK'):]
        self.assertIn('/health/live', healthcheck)
        self.assertNotIn('/health/ready', healthcheck)
        self.assertNotIn('/api/readiness', healthcheck)
        self.assertNotIn('EXPOSE 9464', text)

    def test_proxies_never_route_metrics_publicly(self):
        for relative in ('backup-frontend/nginx.conf', 'backup-frontend/nginx.traefik.conf',
                         'deploy/docker-compose.prod.yml', 'deploy/docker-compose.traefik.yml', 'docker-compose.yml'):
            text = (REPO / relative).read_text(encoding='utf-8')
            self.assertNotIn('/metrics', text, relative)
            self.assertNotIn('9464', text, relative)

class ScriptsReadme(unittest.TestCase):
    def test_every_entry_script_has_a_readme_command(self):
        readme = (REPO / 'scripts/README.md').read_text(encoding='utf-8')
        entries = {str(path.relative_to(REPO)) for path in REPO.glob('scripts/**/run-*.sh')}
        entries.update({
            'scripts/dev/start.sh', 'scripts/dev/status.sh', 'scripts/dev/stop.sh', 'scripts/dev/agent.sh',
            'scripts/integration/enroll-agent.sh',
            'scripts/frontend/browser-smoke-env.sh',
            'scripts/database/check-databases.sh', 'scripts/database/test-mssql.sh',
            'scripts/database/test-postgres.sh', 'scripts/database/with-disposable-databases.sh',
            'scripts/windows/check-vm.sh', 'scripts/windows/copy-to-vm.sh', 'scripts/windows/ssh-vm.sh',
            'scripts/windows/run-powershell.sh', 'scripts/windows/test-agent-service.sh',
            'scripts/windows/dev-windows-agent.sh',
            'scripts/ci/check-no-images.sh',
            'backup-frontend/scripts/nginx-smoke.sh',
        })
        missing = sorted(entry for entry in entries if entry not in readme)
        self.assertEqual(missing, [], 'entry scripts without a scripts/README.md command')


LATEST_TAG = re.compile(r':latest(?![A-Za-z0-9_.-])')
IMAGE_PIN_FOLDERS = ('e2e/compose', '.github', 'backup-backend/tests')


def latest_tag_files(root):
    return [
        str(path.relative_to(root))
        for folder in IMAGE_PIN_FOLDERS
        for path in sorted((root / folder).rglob('*'), key=str)
        if path.is_file() and LATEST_TAG.search(path.read_text(encoding='utf-8', errors='ignore'))
    ]


class ImagePins(unittest.TestCase):
    def test_no_test_image_uses_the_latest_tag(self):
        self.assertEqual(latest_tag_files(REPO), [])

    def test_new_latest_tag_is_refused_in_each_checked_folder(self):
        with tempfile.TemporaryDirectory(prefix='bp-image-pins-') as directory:
            root = Path(directory)
            for folder in IMAGE_PIN_FOLDERS:
                (root / folder).mkdir(parents=True)
                (root / folder / 'new.yml').write_text('image: example/tool:latest\n', encoding='utf-8')
            (root / 'e2e/compose/pinned.yml').write_text('image: mcr.microsoft.com/mssql/server:2022-latest\n', encoding='utf-8')
            self.assertEqual(sorted(latest_tag_files(root)), [
                '.github/new.yml',
                'backup-backend/tests/new.yml',
                'e2e/compose/new.yml',
            ])


class ProxyRoutingContract(unittest.TestCase):
    def test_readiness_reaches_the_api_through_both_proxies(self):
        compose = (REPO / 'deploy/docker-compose.traefik.yml').read_text(encoding='utf-8')
        api = next(line for line in compose.splitlines() if 'traefik.http.routers.backup-api.rule=' in line)
        ui = next(line for line in compose.splitlines() if 'traefik.http.routers.backup-ui.rule=' in line)
        self.assertIn('Path(`/health/ready`)', api)
        self.assertIn('!Path(`/health/ready`)', ui)
        self.assertNotIn('PathPrefix(`/health/ready`)', api)
        self.assertNotIn('PathPrefix(`/health/ready`)', ui)
        for relative in ('backup-frontend/nginx.conf',):
            text = (REPO / relative).read_text(encoding='utf-8')
            self.assertIn('location = /health/ready', text, relative)
            block = text[text.index('location = /health/ready'):]
            block = block[:block.index('}')]
            self.assertIn('proxy_pass http://api:5000', block, relative)
        traefik_nginx = (REPO / 'backup-frontend/nginx.traefik.conf').read_text(encoding='utf-8')
        self.assertNotIn('/health/ready', traefik_nginx)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--windows', action='store_true', help='Also exercise the configured real Windows SSH VM (no installation).')
    options = parser.parse_args()
    suite = unittest.defaultTestLoader.loadTestsFromTestCase(TestEvidence)
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(RuntimeCleanup))
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(DisposableDatabases))
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(BackendRunners))
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(DownloadFixture))
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(SetupContract))
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(MetricsContract))
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(ScriptsReadme))
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(ImagePins))
    suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(ProxyRoutingContract))
    if options.windows:
        suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(WindowsTransport))
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    raise SystemExit(0 if result.wasSuccessful() else 1)
