#!/usr/bin/env python3
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import unittest

REPO = Path(__file__).resolve().parents[2]
RUNNER = REPO / "scripts/integration/run-integration.sh"


class RunIntegrationTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="bp-run-integration-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.bin = self.root / "bin"
        self.bin.mkdir()
        self.calls_file = self.root / "dotnet-calls.jsonl"
        fake_dotnet = self.bin / "dotnet"
        fake_dotnet.write_text(
            "#!/usr/bin/env python3\n"
            "import json, os, sys\n"
            "from pathlib import Path\n"
            "args = sys.argv[1:]\n"
            "with open(os.environ['BP_TEST_DOTNET_CALLS'], 'a', encoding='utf-8') as f:\n"
            "    f.write(json.dumps(args) + '\\n')\n"
            "exit_code = int(os.environ.get('BP_TEST_DOTNET_EXIT', '0'))\n"
            "results_dir = Path(args[args.index('--results-directory') + 1])\n"
            "outcomes = os.environ.get('BP_TEST_TRX_OUTCOMES', 'Passed,Passed').split(',')\n"
            "outcomes = [o for o in outcomes if o]\n"
            "rows = ''.join(f'<UnitTestResult testName=\"Test{i}\" outcome=\"{o}\" />' for i, o in enumerate(outcomes))\n"
            "passed = sum(1 for o in outcomes if o == 'Passed')\n"
            "executed = sum(1 for o in outcomes if o != 'NotExecuted')\n"
            "trx = (\n"
            "    '<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\">'\n"
            "    f'<Results>{rows}</Results>'\n"
            "    f'<ResultSummary><Counters total=\"{len(outcomes)}\" executed=\"{executed}\" passed=\"{passed}\" /></ResultSummary>'\n"
            "    '</TestRun>'\n"
            ")\n"
            "(results_dir / 'result.trx').write_text(trx, encoding='utf-8')\n"
            "sys.exit(exit_code)\n",
            encoding="utf-8",
        )
        fake_dotnet.chmod(0o700)
        self.tools = self.root / "pgtools"
        self.tools.mkdir()
        self.write_pg_tool("pg_dump", 18)
        self.write_pg_tool("pg_restore", 18)

    def write_pg_tool(self, name, major):
        tool = self.tools / name
        tool.write_text(f"#!/usr/bin/env bash\necho '{name} (PostgreSQL) {major}.1'\n", encoding="utf-8")
        tool.chmod(0o700)

    def invoke(self, *args, cwd=None, env_overrides=None):
        env = {
            **os.environ,
            "PATH": str(self.bin) + os.pathsep + os.environ["PATH"],
            "BP_CREDENTIAL_FILE": str(self.root / "absent-cred.yaml"),
            "BP_TEST_DOTNET_CALLS": str(self.calls_file),
            "BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY": str(self.tools),
            "TMPDIR": str(self.root),
        }
        env.pop("BP_COMMON_LOADED", None)
        if env_overrides:
            env.update(env_overrides)
        return subprocess.run(
            [str(RUNNER), *args],
            cwd=str(cwd or REPO),
            env=env,
            capture_output=True,
            text=True,
            timeout=15,
            check=False,
        )

    def recorded_calls(self):
        if not self.calls_file.exists():
            return []
        return [json.loads(line) for line in self.calls_file.read_text(encoding="utf-8").splitlines()]

    def init_repo(self, changed_files, uncommitted_files=()):
        repo = self.root / "repo"
        shutil.rmtree(repo, ignore_errors=True)
        (repo / "backup-backend/tests/integration-tests").mkdir(parents=True)
        subprocess.run(["git", "init", "-b", "main"], cwd=repo, check=True, capture_output=True)
        subprocess.run(["git", "config", "user.name", "mtsarac"], cwd=repo, check=True, capture_output=True)
        subprocess.run(["git", "config", "user.email", "mtsarac03@gmail.com"], cwd=repo, check=True, capture_output=True)
        (repo / "README.md").write_text("init\n", encoding="utf-8")
        subprocess.run(["git", "add", "."], cwd=repo, check=True, capture_output=True)
        subprocess.run(["git", "commit", "-m", "init"], cwd=repo, check=True, capture_output=True)
        subprocess.run(["git", "checkout", "-b", "feature"], cwd=repo, check=True, capture_output=True)
        if changed_files:
            for rel in changed_files:
                target = repo / rel
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_text("changed\n", encoding="utf-8")
            subprocess.run(["git", "add", "."], cwd=repo, check=True, capture_output=True)
            subprocess.run(["git", "commit", "-m", "change"], cwd=repo, check=True, capture_output=True)
        for rel in uncommitted_files:
            target = repo / rel
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text("dirty\n", encoding="utf-8")
        return repo

    def filter_argument(self, call):
        return call[call.index("--filter") + 1] if "--filter" in call else None

    def assert_runs_full_suite(self, call):
        filter_arg = self.filter_argument(call)
        if os.uname().sysname == "Linux":
            self.assertEqual(filter_arg, "FullyQualifiedName!~MsSqlWindowsAuthenticationIntegrationTests")
        else:
            self.assertIsNone(filter_arg)

    def write_git_wrapper(self, body):
        real_git = shutil.which("git")
        wrapper = self.bin / "git"
        wrapper.write_text(
            "#!/usr/bin/env bash\n"
            'for arg in "$@"; do\n'
            "    if [[ $arg == diff ]]; then\n"
            f"{body}"
            "    fi\n"
            "done\n"
            f'exec "{real_git}" "$@"\n',
            encoding="utf-8",
        )
        wrapper.chmod(0o700)

    def test_full_flag_runs_entire_integration_project_and_prints_summary(self):
        result = self.invoke("--full")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        calls = self.recorded_calls()
        self.assertEqual(len(calls), 1)
        self.assertIn("tests/integration-tests", calls[0])
        if os.uname().sysname == "Linux":
            self.assertIn("--filter", calls[0])
            self.assertEqual(calls[0][calls[0].index("--filter") + 1], "FullyQualifiedName!~MsSqlWindowsAuthenticationIntegrationTests")
        self.assertIn("scripts/integration/run-integration.sh --full", result.stdout)
        self.assertIn("passed=2", result.stdout)
        self.assertIn("failed=0", result.stdout)
        self.assertRegex(result.stdout, r"duration=\d+(\.\d+)?s")

    def test_missing_pg_tools_fail_fast_before_dotnet(self):
        empty = self.root / "no-tools"
        empty.mkdir()
        result = self.invoke("--full", env_overrides={"BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY": str(empty)})
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        output = result.stdout + result.stderr
        self.assertIn("pg_dump", output)
        self.assertIn("pg_restore", output)
        self.assertEqual(self.recorded_calls(), [])

    def test_old_pg_tools_fail_fast_before_dotnet(self):
        self.write_pg_tool("pg_dump", 16)
        self.write_pg_tool("pg_restore", 16)
        result = self.invoke("--full")
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("too old", result.stdout + result.stderr)
        self.assertEqual(self.recorded_calls(), [])

    def test_missing_pg_restore_is_named(self):
        (self.tools / "pg_restore").unlink()
        result = self.invoke("--full")
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("pg_restore", result.stdout + result.stderr)
        self.assertEqual(self.recorded_calls(), [])

    def test_select_only_reports_the_selection_without_running_dotnet(self):
        cases = [
            (["backup-frontend/src/App.tsx"], "Integration selection: none"),
            (
                ["backup-backend/src/providers/backup/postgresql/PostgreSqlBackupProvider.cs"],
                "Integration selection: filter=FullyQualifiedName~PostgreSql",
            ),
            (
                ["backup-backend/src/core/infrastructure/Persistence/PlatformDbContext.cs"],
                "Integration selection: full",
            ),
        ]
        for changed, expected in cases:
            with self.subTest(changed=changed):
                self.calls_file.unlink(missing_ok=True)
                repo = self.init_repo(changed)
                result = self.invoke("--base", "main", "--select-only", cwd=repo)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual(result.stdout.strip(), expected)
                self.assertEqual(self.recorded_calls(), [])

        repo = self.init_repo(["backup-backend/src/providers/backup/postgresql/PostgreSqlBackupProvider.cs"])
        no_tools = self.root / "select-only-no-tools"
        no_tools.mkdir()
        result = self.invoke(
            "--base",
            "main",
            "--select-only",
            cwd=repo,
            env_overrides={"BACKUP_PLATFORM_TEST_POSTGRES_TOOLS_DIRECTORY": str(no_tools)},
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("FullyQualifiedName~PostgreSql", result.stdout)

    def test_non_backend_changes_skip_dotnet_and_report_none_affected(self):
        repo = self.init_repo(
            ["backup-frontend/src/App.tsx", "docs/adr/0006-short-pr-ci.md", ".github/workflows/ci.yml"],
            uncommitted_files=["AGENTS.md"],
        )
        result = self.invoke("--base", "main", cwd=repo)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.recorded_calls(), [])
        self.assertIn("passed=0 failed=0", result.stdout)
        self.assertIn("no integration tests affected", result.stdout)

    def test_module_and_provider_changes_select_matching_integration_filters(self):
        cases = [
            (
                ["backup-backend/src/providers/backup/postgresql/PostgreSqlBackupProvider.cs"],
                "FullyQualifiedName~PostgreSql",
                None,
            ),
            (
                ["backup-backend/src/providers/backup/file-system/FileSystemBackupProvider.cs"],
                "FullyQualifiedName~BackupOrchestrationApiTests",
                "FileSystemProvider",
            ),
            (
                ["backup-backend/src/agent/core/Identity/AgentCredentialStore.cs"],
                "FullyQualifiedName~Agent",
                "AuthIntegrationTests",
            ),
            (
                ["backup-backend/src/core/domain/Identity/UserAccount.cs"],
                "FullyQualifiedName~AuthIntegrationTests",
                None,
            ),
            (
                ["backup-backend/src/modules/notifications/NotificationDispatcher.cs"],
                "FullyQualifiedName~Notification",
                None,
            ),
            (
                ["backup-backend/tests/integration-tests/Retention/RetentionApiTests.cs"],
                "FullyQualifiedName~RetentionApiTests",
                None,
            ),
            (
                [
                    "backup-backend/src/providers/storage/sftp/SftpStorageProvider.cs",
                    "backup-backend/src/modules/managed-service/Plans/PlanService.cs",
                ],
                "FullyQualifiedName~Sftp",
                None,
            ),
        ]
        for changed, expected_token, forbidden_token in cases:
            with self.subTest(changed=changed):
                self.calls_file.unlink(missing_ok=True)
                repo = self.init_repo(changed)
                result = self.invoke("--base", "main", cwd=repo)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                calls = self.recorded_calls()
                self.assertEqual(len(calls), 1)
                self.assertIn("--filter", calls[0])
                filter_arg = calls[0][calls[0].index("--filter") + 1]
                self.assertIn(expected_token, filter_arg)
                if forbidden_token is not None:
                    self.assertNotIn(forbidden_token, filter_arg)

        self.calls_file.unlink(missing_ok=True)
        unit_only_repo = self.init_repo(["backup-backend/tests/unit-tests/SampleTests.cs"])
        unit_result = self.invoke("--base", "main", cwd=unit_only_repo)
        self.assertEqual(unit_result.returncode, 0, unit_result.stdout + unit_result.stderr)
        self.assertEqual(self.recorded_calls(), [])

    def test_partial_and_abstract_integration_test_files_resolve_concrete_classes(self):
        repo = self.init_repo([])
        partial_file = repo / "backup-backend/tests/integration-tests/Backup/ManualReplicaRepairLocalTargetIntegrationTests.cs"
        partial_file.parent.mkdir(parents=True, exist_ok=True)
        partial_file.write_text("public sealed partial class ManualReplicaRepairIntegrationTests {}\n", encoding="utf-8")
        result = self.invoke("--base", "main", cwd=repo)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        filter_arg = self.recorded_calls()[0][self.recorded_calls()[0].index("--filter") + 1]
        self.assertIn("FullyQualifiedName~ManualReplicaRepairIntegrationTests", filter_arg)
        self.assertNotIn("ManualReplicaRepairLocalTargetIntegrationTests", filter_arg)

        self.calls_file.unlink(missing_ok=True)
        repo2 = self.init_repo([])
        subprocess.run(["git", "checkout", "main"], cwd=repo2, check=True, capture_output=True)
        storage_dir = repo2 / "backup-backend/tests/integration-tests/Storage"
        storage_dir.mkdir(parents=True, exist_ok=True)
        (storage_dir / "LocalStorageProviderTests.cs").write_text(
            "public sealed class LocalStorageProviderTests : FileSystemProviderContractTests {}\n", encoding="utf-8"
        )
        subprocess.run(["git", "add", "backup-backend/tests/integration-tests/Storage/LocalStorageProviderTests.cs"], cwd=repo2, check=True, capture_output=True)
        subprocess.run(["git", "commit", "-m", "base-storage"], cwd=repo2, check=True, capture_output=True)
        subprocess.run(["git", "checkout", "-B", "feature"], cwd=repo2, check=True, capture_output=True)
        (storage_dir / "FileSystemProviderContractTests.cs").write_text(
            "public abstract partial class FileSystemProviderContractTests {}\n", encoding="utf-8"
        )
        result2 = self.invoke("--base", "main", cwd=repo2)
        self.assertEqual(result2.returncode, 0, result2.stdout + result2.stderr)
        filter_arg2 = self.recorded_calls()[0][self.recorded_calls()[0].index("--filter") + 1]
        self.assertIn("FullyQualifiedName~LocalStorageProviderTests", filter_arg2)
        self.assertNotIn("FullyQualifiedName~FileSystemProviderContractTests", filter_arg2)

    def test_exclude_filters_narrow_selected_and_full_runs(self):
        exclusion = "FullyQualifiedName!~RealBrowserDirectDownloadSmokeTests"
        cases = [
            ("backup-backend/src/providers/backup/postgresql/PostgreSqlBackupProvider.cs", "FullyQualifiedName~PostgreSql"),
            ("backup-backend/src/core/infrastructure/Persistence/PlatformDbContext.cs", None),
        ]
        for changed, expected_token in cases:
            with self.subTest(changed=changed):
                self.calls_file.unlink(missing_ok=True)
                repo = self.init_repo([changed])
                result = self.invoke("--base", "main", "--exclude", exclusion, cwd=repo)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                filter_arg = self.filter_argument(self.recorded_calls()[0])
                self.assertIn("RealBrowserDirectDownloadSmokeTests", filter_arg)
                if expected_token is not None:
                    self.assertIn(expected_token, filter_arg)

    def test_shared_backend_change_escalates_to_full_suite_and_supports_no_build_and_help(self):
        help_result = self.invoke("--help")
        self.assertEqual(help_result.returncode, 0, help_result.stderr)
        self.assertIn("Usage:", help_result.stdout)
        self.assertIn("--select-only", help_result.stdout)
        self.assertIn("--exclude", help_result.stdout)
        self.assertEqual(self.recorded_calls(), [])

        repo = self.init_repo([
            "backup-backend/src/modules/notifications/NotificationDispatcher.cs",
            "backup-backend/src/core/infrastructure/Persistence/PlatformDbContext.cs",
        ])
        self.integration_assembly(repo)
        result = self.invoke("--base", "main", "--no-build", cwd=repo)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        calls = self.recorded_calls()
        self.assertEqual(len(calls), 1)
        if os.uname().sysname == "Linux":
            self.assertEqual(calls[0][calls[0].index("--filter") + 1], "FullyQualifiedName!~MsSqlWindowsAuthenticationIntegrationTests")
        self.assertIn("--no-build", calls[0])

    def integration_assembly(self, repo, age_seconds=0):
        assembly = repo / "backup-backend/tests/integration-tests/bin/Release/net10.0/BackupPlatform.IntegrationTests.dll"
        assembly.parent.mkdir(parents=True, exist_ok=True)
        assembly.write_bytes(b"")
        stamp = time.time() - age_seconds
        os.utime(assembly, (stamp, stamp))
        return assembly

    def test_no_build_refuses_a_stale_integration_assembly(self):
        repo = self.init_repo(["backup-backend/tests/integration-tests/Backup/SampleTests.cs"])
        self.integration_assembly(repo, age_seconds=10_000)
        result = self.invoke("--full", "--no-build", cwd=repo)
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("stale", (result.stdout + result.stderr).lower())
        self.assertEqual(self.recorded_calls(), [])

    def test_no_build_runs_a_fresh_integration_assembly(self):
        repo = self.init_repo(["backup-backend/tests/integration-tests/Backup/SampleTests.cs"])
        self.integration_assembly(repo)
        result = self.invoke("--full", "--no-build", cwd=repo)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("--no-build", self.recorded_calls()[0])

    def test_failed_partial_skip_or_empty_trx_and_bad_arguments_fail_closed(self):
        for bad_args in (("--unknown",), ("--base",), ("--base", "--full"), ("--exclude",)):
            with self.subTest(bad_args=bad_args):
                self.assertNotEqual(self.invoke(*bad_args).returncode, 0)
        self.assertEqual(self.recorded_calls(), [])

        for outcomes, exit_code in (("Passed,Failed", "1"), ("Passed,NotExecuted", "0"), ("", "0"), ("NotExecuted", "0")):
            with self.subTest(outcomes=outcomes):
                res = self.invoke("--full", env_overrides={"BP_TEST_TRX_OUTCOMES": outcomes, "BP_TEST_DOTNET_EXIT": exit_code})
                self.assertNotEqual(res.returncode, 0, res.stdout + res.stderr)

    def test_path_map_covers_each_guarded_family_and_selector_changes(self):
        full_cases = [
            "backup-backend/src/core/infrastructure/Persistence/PlatformDbContext.cs",
            "backup-backend/src/core/contracts/Backups/IBackupContract.cs",
            "backup-backend/src/hosts/api/Security/AuthorizationPolicies.cs",
            "scripts/integration/run-integration.sh",
        ]
        for changed in full_cases:
            with self.subTest(changed=changed):
                self.calls_file.unlink(missing_ok=True)
                repo = self.init_repo([changed])
                result = self.invoke("--base", "main", cwd=repo)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assert_runs_full_suite(self.recorded_calls()[0])

        filter_cases = [
            ("backup-backend/src/agent/core/Backup/DatabaseBackupExecution.cs", "FullyQualifiedName~Agent"),
            ("backup-backend/src/providers/backup/postgresql/PostgreSqlBackupProvider.cs", "FullyQualifiedName~PostgreSql"),
        ]
        for changed, expected in filter_cases:
            with self.subTest(changed=changed):
                self.calls_file.unlink(missing_ok=True)
                repo = self.init_repo([changed])
                result = self.invoke("--base", "main", cwd=repo)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertIn(expected, self.filter_argument(self.recorded_calls()[0]))

        self.calls_file.unlink(missing_ok=True)
        unrelated = self.init_repo(["backup-frontend/src/App.tsx"])
        result = self.invoke("--base", "main", cwd=unrelated)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.recorded_calls(), [])
        self.assertIn("no integration tests affected", result.stdout)

    def test_unmapped_guarded_path_fails_visibly(self):
        repo = self.init_repo(["backup-backend/src/unmapped-area/NewService.cs"])
        result = self.invoke("--base", "main", cwd=repo)
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("Guarded path has no integration slice", result.stdout + result.stderr)
        self.assertEqual(self.recorded_calls(), [])

    def test_missing_history_fails_visibly(self):
        repo = self.init_repo([])
        subprocess.run(["git", "checkout", "--orphan", "unrelated"], cwd=repo, check=True, capture_output=True)
        (repo / "unrelated.txt").write_text("unrelated\n", encoding="utf-8")
        subprocess.run(["git", "add", "unrelated.txt"], cwd=repo, check=True, capture_output=True)
        subprocess.run(["git", "commit", "-m", "unrelated"], cwd=repo, check=True, capture_output=True)
        subprocess.run(["git", "checkout", "feature"], cwd=repo, check=True, capture_output=True)
        result = self.invoke("--base", "unrelated", cwd=repo)
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("merge base", result.stdout + result.stderr)
        self.assertEqual(self.recorded_calls(), [])

    def test_failed_diff_with_valid_base_fails_visibly(self):
        repo = self.init_repo(["backup-backend/src/modules/notifications/NotificationDispatcher.cs"])
        self.write_git_wrapper("        echo 'fatal: simulated diff failure' >&2\n        exit 128\n")
        result = self.invoke("--base", "main", cwd=repo)
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("changed paths", result.stdout + result.stderr)
        self.assertEqual(self.recorded_calls(), [])

    def test_unexpected_empty_selection_fails_visibly(self):
        repo = self.init_repo(["backup-backend/src/modules/notifications/NotificationDispatcher.cs"])
        self.write_git_wrapper("        exit 0\n")
        result = self.invoke("--base", "main", cwd=repo)
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("no changed paths", result.stdout + result.stderr)
        self.assertEqual(self.recorded_calls(), [])

    def test_merge_base_not_base_tip_drives_selection(self):
        repo = self.init_repo(["backup-backend/src/modules/notifications/NotificationDispatcher.cs"])
        subprocess.run(["git", "checkout", "main"], cwd=repo, check=True, capture_output=True)
        provider = repo / "backup-backend/src/providers/backup/postgresql/PostgreSqlBackupProvider.cs"
        provider.parent.mkdir(parents=True, exist_ok=True)
        provider.write_text("main only\n", encoding="utf-8")
        subprocess.run(["git", "add", "."], cwd=repo, check=True, capture_output=True)
        subprocess.run(["git", "commit", "-m", "main provider change"], cwd=repo, check=True, capture_output=True)
        subprocess.run(["git", "checkout", "feature"], cwd=repo, check=True, capture_output=True)
        result = self.invoke("--base", "main", cwd=repo)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        filter_arg = self.filter_argument(self.recorded_calls()[0])
        self.assertIn("FullyQualifiedName~Notification", filter_arg)
        self.assertNotIn("PostgreSql", filter_arg)


if __name__ == "__main__":
    unittest.main(verbosity=2)
