#!/usr/bin/env python3
import os
import subprocess
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SCRIPT = REPO / 'scripts/integration/run-upgrade-from-release.sh'


class Detect(unittest.TestCase):
    def detect(self, paths=None, force=False, **environment):
        arguments = [str(SCRIPT), '--detect']
        if force:
            arguments.append('--force')
        path = None
        if paths is not None:
            with tempfile.NamedTemporaryFile('w', prefix='bp-upgrade-paths-', delete=False) as handle:
                handle.write('\n'.join(paths) + '\n')
                path = handle.name
            arguments += ['--changed-paths', path]
        try:
            return subprocess.run(
                arguments,
                env={**os.environ, 'GITHUB_OUTPUT': '', **environment},
                capture_output=True, text=True, timeout=30, check=False)
        finally:
            if path:
                os.unlink(path)

    def assert_run(self, expected, paths, force=False, **environment):
        result = self.detect(paths, force=force, **environment)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip(), f'run={str(expected).lower()}', result.stderr)

    def test_unrelated_changes_skip(self):
        self.assert_run(False, ['backup-frontend/src/routes/index.tsx', 'README.md', 'e2e/run-browsers.sh'])

    def test_persistence_changes_run(self):
        for path in (
            'backup-backend/src/core/infrastructure/Persistence/PlatformDbContext.cs',
            'backup-backend/src/core/infrastructure/Persistence/Migrations/20261226062204_Baseline.cs',
            'backup-backend/src/core/infrastructure/Scheduling/Schema/quartz-4.7.sql',
            'backup-backend/src/core/infrastructure/Persistence/Schema/baseline-objects.sql',
            'backup-backend/src/core/domain/Backups/BackupRun.cs',
            'backup-backend/src/hosts/api/Program.cs',
            'backup-backend/src/modules/agents/Agents.csproj',
            'backup-backend/Directory.Packages.props',
            'backup-backend/src/core/infrastructure/packages.lock.json',
            'backup-backend/docker-entrypoint.sh',
            'scripts/integration/previous-release.env',
            'scripts/integration/upgrade-fixture.sql',
            'scripts/integration/run-upgrade-from-release.sh',
            '.github/workflows/ci.yml',
        ):
            with self.subTest(path=path):
                self.assert_run(True, [path])

    def test_scheduled_run_always_runs(self):
        self.assert_run(True, None, EVENT_NAME='schedule')

    def test_manual_run_only_on_main(self):
        self.assert_run(True, None, EVENT_NAME='workflow_dispatch', REF='refs/heads/main')
        self.assert_run(False, None, EVENT_NAME='workflow_dispatch', REF='refs/tags/v0.4.2')

    def test_push_and_unknown_events_skip(self):
        self.assert_run(False, None, EVENT_NAME='push')
        self.assert_run(False, None, EVENT_NAME='workflow_call')

    def test_forced_run_ignores_the_ref(self):
        self.assert_run(True, None, force=True, EVENT_NAME='workflow_dispatch', REF='refs/heads/release-nightly/v0.5.0')
        self.assert_run(True, None, force=True, EVENT_NAME='push')

    def test_pull_request_without_base_fails(self):
        result = self.detect(None, EVENT_NAME='pull_request')
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('base and head', result.stderr)

    def test_unknown_option_fails(self):
        result = subprocess.run([str(SCRIPT), '--nope'], capture_output=True, text=True, timeout=30, check=False)
        self.assertEqual(result.returncode, 2)


class Pin(unittest.TestCase):
    def test_pin_names_a_release_and_its_commit(self):
        values = {}
        for line in (REPO / 'scripts/integration/previous-release.env').read_text(encoding='utf-8').splitlines():
            if line and not line.startswith('#'):
                key, _, value = line.partition('=')
                values[key] = value
        self.assertRegex(values['PREVIOUS_RELEASE_VERSION'], r'^\d+\.\d+\.\d+$')
        self.assertRegex(values['PREVIOUS_RELEASE_COMMIT'], r'^[0-9a-f]{40}$')

    def test_one_pin_file_is_referenced_by_the_workflow_and_the_script(self):
        workflow = (REPO / '.github/workflows/ci.yml').read_text(encoding='utf-8')
        self.assertIn('run-upgrade-from-release.sh', workflow)
        self.assertIn('previous-release.env', SCRIPT.read_text(encoding='utf-8'))


if __name__ == '__main__':
    unittest.main()
