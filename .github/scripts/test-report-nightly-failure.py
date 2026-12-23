#!/usr/bin/env python3
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

REPO = Path(__file__).resolve().parents[2]
REPORTER = REPO / ".github/scripts/report-nightly-failure.py"


class ReportNightlyFailureTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="bp-nightly-report-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.bin = self.root / "bin"
        self.bin.mkdir()
        self.calls_file = self.root / "gh-calls.jsonl"
        self.issues_file = self.root / "open-issues.json"
        self.issues_file.write_text("[]", encoding="utf-8")
        fake_gh = self.bin / "gh"
        fake_gh.write_text(
            "#!/usr/bin/env python3\n"
            "import json, os, sys\n"
            "from pathlib import Path\n"
            "args = sys.argv[1:]\n"
            "body = None\n"
            "if '--body-file' in args:\n"
            "    idx = args.index('--body-file')\n"
            "    body = Path(args[idx + 1]).read_text(encoding='utf-8')\n"
            "with open(os.environ['BP_TEST_GH_CALLS'], 'a', encoding='utf-8') as f:\n"
            "    f.write(json.dumps({'args': args, 'body': body}) + '\\n')\n"
            "exit_code = int(os.environ.get('BP_TEST_GH_EXIT', '0'))\n"
            "if exit_code:\n"
            "    sys.exit(exit_code)\n"
            "if args[:2] == ['issue', 'list']:\n"
            "    print(Path(os.environ['BP_TEST_OPEN_ISSUES']).read_text(encoding='utf-8'))\n"
            "elif args[:2] == ['issue', 'create']:\n"
            "    print('https://github.com/mtsarac/backup-platform/issues/701')\n"
            "elif args[:2] == ['issue', 'comment']:\n"
            "    print('https://github.com/mtsarac/backup-platform/issues/612#issuecomment-1')\n",
            encoding="utf-8",
        )
        fake_gh.chmod(0o700)

    def invoke(self, *args, env_overrides=None):
        env = {
            **os.environ,
            "PATH": str(self.bin) + os.pathsep + os.environ["PATH"],
            "BP_TEST_GH_CALLS": str(self.calls_file),
            "BP_TEST_OPEN_ISSUES": str(self.issues_file),
            "TMPDIR": str(self.root),
        }
        if env_overrides:
            env.update(env_overrides)
        return subprocess.run(
            ["python3", str(REPORTER), *args],
            env=env,
            capture_output=True,
            text=True,
            timeout=10,
            check=False,
        )

    def recorded_calls(self):
        if not self.calls_file.exists():
            return []
        return [json.loads(line) for line in self.calls_file.read_text(encoding="utf-8").splitlines()]

    def test_opens_bug_issue_when_none_exists(self):
        result = self.invoke(
            "--repo", "mtsarac/backup-platform",
            "--run-url", "https://github.com/mtsarac/backup-platform/actions/runs/999",
            "--sha", "abcdef1234567890",
            "--job-result", "Integration=failure",
            "--job-result", "Plan=success",
            "--job-result", "NuGet advisories=failure",
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        calls = self.recorded_calls()
        self.assertEqual(len(calls), 2)
        self.assertEqual(calls[0]["args"][:2], ["issue", "list"])
        create_args = calls[1]["args"]
        self.assertEqual(create_args[:2], ["issue", "create"])
        self.assertIn("--label", create_args)
        self.assertEqual(create_args[create_args.index("--label") + 1], "bug")
        self.assertIn("--title", create_args)
        self.assertEqual(create_args[create_args.index("--title") + 1], "Nightly CI failure on main")
        self.assertIn("https://github.com/mtsarac/backup-platform/actions/runs/999", calls[1]["body"])
        self.assertIn("abcdef1234567890", calls[1]["body"])
        self.assertIn("Integration, NuGet advisories", calls[1]["body"])

    def test_updates_existing_open_bug_issue_instead_of_creating_duplicate(self):
        self.issues_file.write_text(
            json.dumps([
                {"number": 401, "title": "Unrelated bug"},
                {"number": 612, "title": "Nightly CI failure on main"},
            ]),
            encoding="utf-8",
        )
        result = self.invoke(
            "--repo", "mtsarac/backup-platform",
            "--run-url", "https://github.com/mtsarac/backup-platform/actions/runs/1002",
            "--sha", "9876543210fedcba",
            "--job-result", "Integration=failure",
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        calls = self.recorded_calls()
        self.assertEqual(len(calls), 2)
        self.assertEqual(calls[0]["args"][:2], ["issue", "list"])
        comment_args = calls[1]["args"]
        self.assertEqual(comment_args[:3], ["issue", "comment", "612"])
        self.assertIn("https://github.com/mtsarac/backup-platform/actions/runs/1002", calls[1]["body"])
        self.assertIn("9876543210fedcba", calls[1]["body"])
        self.assertIn("Integration", calls[1]["body"])

    def test_a_cancelled_or_skipped_job_counts_as_a_failure_and_success_stays_quiet(self):
        base = ["--repo", "mtsarac/backup-platform", "--run-url", "https://github.com/mtsarac/backup-platform/actions/runs/1004", "--sha", "cafe"]
        quiet = self.invoke(*base, "--job-result", "Fast CI=success", "--job-result", "Integration=success")
        self.assertEqual(quiet.returncode, 0, quiet.stdout + quiet.stderr)
        self.assertEqual(self.recorded_calls(), [])
        result = self.invoke(*base, "--job-result", "Fast CI=success", "--job-result", "Integration=cancelled", "--job-result", "Plan=skipped")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("**Failed jobs:** Integration (cancelled), Plan (skipped)", self.recorded_calls()[1]["body"])

    def test_propagates_gh_failure_and_missing_arguments(self):
        self.assertNotEqual(self.invoke().returncode, 0)
        failed = self.invoke(
            "--repo", "mtsarac/backup-platform",
            "--run-url", "https://github.com/mtsarac/backup-platform/actions/runs/1003",
            "--sha", "deadbeef",
            "--job-result", "Backend=failure",
            env_overrides={"BP_TEST_GH_EXIT": "4"},
        )
        self.assertEqual(failed.returncode, 4)


if __name__ == "__main__":
    unittest.main(verbosity=2)
