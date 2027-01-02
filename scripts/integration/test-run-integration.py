#!/usr/bin/env python3
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import sys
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
            "import json, os, re, sys\n"
            "from pathlib import Path\n"
            "from xml.sax.saxutils import quoteattr\n"
            "args = sys.argv[1:]\n"
            "with open(os.environ['BP_TEST_DOTNET_CALLS'], 'a', encoding='utf-8') as f:\n"
            "    f.write(json.dumps(args) + '\\n')\n"
            "if args[0] == 'build':\n"
            "    sys.exit(0)\n"
            "default_tests = 'App.ATests.One,App.BTests.Two'\n"
            "listed = os.environ.get('BP_TEST_LIST', default_tests)\n"
            "tests = [t for t in listed.split(',') if t]\n"
            "if '--list-tests' in args:\n"
            "    print(os.environ.get('BP_TEST_LIST_PREAMBLE', ''))\n"
            "    print('The following Tests are available:')\n"
            "    print(''.join(f'    {t}\\n' for t in tests), end='')\n"
            "    print(os.environ.get('BP_TEST_LIST_STDERR', ''), file=sys.stderr)\n"
            "    sys.exit(0)\n"
            "selected = args[args.index('--filter') + 1] if '--filter' in args else ''\n"
            "terms = re.findall(r'FullyQualifiedName~([\\w.+`]+)\\.((?:&FullyQualifiedName!~[\\w.+`]+\\.)*)(?=[|)]|$)', selected)\n"
            "def fqn(name):\n"
            "    return re.sub(r'(<.*)?(\\(.*)?$', '', name)\n"
            "def matches(name):\n"
            "    return any(f'{c}.' in fqn(name) and not any(f'{x}.' in fqn(name) for x in re.findall(r'!~([\\w.+`]+)\\.', banned)) for c, banned in terms)\n"
            "if terms:\n"
            "    tests = [t for t in tests if matches(t)]\n"
            "ran = tests + [t for t in os.environ.get('BP_TEST_EXTRA', '').split(',') if t and matches(t)]\n"
            "expanded = os.environ.get('BP_TEST_EXPANDED')\n"
            "if expanded in ran:\n"
            "    ran.remove(expanded)\n"
            "    ran += [f'{expanded}(value: 1)', f'{expanded}(value: 2)']\n"
            "failing = os.environ.get('BP_TEST_FAILING')\n"
            "dropped = os.environ.get('BP_TEST_DROPPED')\n"
            "rows = [(t, 'Failed' if t == failing else 'Passed') for t in ran if t != dropped]\n"
            "if 'BP_TEST_TRX_OUTCOMES' in os.environ:\n"
            "    by_name = dict(zip(listed.split(','), os.environ['BP_TEST_TRX_OUTCOMES'].split(',')))\n"
            "    rows = [(t, by_name[t]) for t in tests if by_name.get(t)]\n"
            "exit_code = int(os.environ.get('BP_TEST_DOTNET_EXIT', '0')) or int(any(o == 'Failed' for _, o in rows))\n"
            "crashing = os.environ.get('BP_TEST_CRASH_CLASS')\n"
            "if crashing and any(fqn(t).rsplit('.', 1)[0] == crashing for t in tests):\n"
            "    exit_code = 137\n"
            "results_dir = Path(args[args.index('--results-directory') + 1])\n"
            "if os.environ.get('BP_TEST_NO_TRX'):\n"
            "    sys.exit(0)\n"
            "results_dir.mkdir(parents=True, exist_ok=True)\n"
            "xml = ''.join(f'<UnitTestResult testId=\"{i}\" testName={quoteattr(t)} outcome={quoteattr(o)} />' for i, (t, o) in enumerate(rows))\n"
            "definitions = ''.join(f'<UnitTest id=\"{i}\"><TestMethod className={quoteattr(fqn(t).rsplit(\".\", 1)[0])} /></UnitTest>' for i, (t, _) in enumerate(rows))\n"
            "passed = sum(1 for _, o in rows if o == 'Passed')\n"
            "executed = sum(1 for _, o in rows if o != 'NotExecuted')\n"
            "trx = (\n"
            "    '<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\">'\n"
            "    f'<Results>{xml}</Results><TestDefinitions>{definitions}</TestDefinitions>'\n"
            "    f'<ResultSummary><Counters total=\"{len(rows)}\" executed=\"{executed}\" passed=\"{passed}\" /></ResultSummary>'\n"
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

    def part_runs(self):
        return [call for call in self.recorded_calls() if call[0] == "test" and "--list-tests" not in call]

    def classes_in(self, call):
        return set(re.findall(r"FullyQualifiedName~([\w.+`]+)\.", self.filter_argument(call)))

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

    def times(self, entries):
        path = self.root / "class-times.txt"
        path.write_text("".join(f"{name} {value}\n" for name, value in entries.items()), encoding="utf-8")
        return {"BP_TEST_CLASS_TIMES_FILE": str(path)}

    def assert_runs_full_suite(self):
        listing = [call for call in self.recorded_calls() if "--list-tests" in call]
        self.assertEqual(len(listing), 1)
        if os.uname().sysname == "Linux":
            self.assertEqual(self.filter_argument(listing[0]), "FullyQualifiedName!~MsSqlWindowsAuthenticationIntegrationTests")
        else:
            self.assertIsNone(self.filter_argument(listing[0]))
        self.assertEqual(
            sorted(name for call in self.part_runs() for name in self.classes_in(call)),
            ["App.ATests", "App.BTests"],
        )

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

    def test_full_run_builds_once_and_runs_every_listed_class_in_exactly_one_part(self):
        tests = [f"App.{group}.Case{i}Tests.Works" for group in ("Quota", "Storage") for i in range(6)]
        tests.append('App.ATests.Theory(value: "a.b(c)")')
        times = self.times({t.split("(")[0].rsplit(".", 1)[0]: 500 for t in tests})
        result = self.invoke("--full", env_overrides={**times, "BP_TEST_LIST": ",".join(tests)})
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual([call[0] for call in self.recorded_calls()].count("build"), 1)
        parts = self.part_runs()
        self.assertGreater(len(parts), 1)
        for call in parts:
            self.assertIn("--no-build", call)
            if os.uname().sysname == "Linux":
                self.assertTrue(self.filter_argument(call).endswith(")&(FullyQualifiedName!~MsSqlWindowsAuthenticationIntegrationTests)"))
        assigned = [name for call in parts for name in self.classes_in(call)]
        self.assertEqual(sorted(assigned), sorted({t.split("(")[0].rsplit(".", 1)[0] for t in tests}))
        self.assertIn("scripts/integration/run-integration.sh --full", result.stdout)
        self.assertIn("passed=13 failed=0", result.stdout)
        self.assertRegex(result.stdout, r"duration=\d+(\.\d+)?s")
        self.assertEqual(len(re.findall(r"part \d+/\d+: tests=\d+ passed=\d+ failed=0 skipped=0 peak_rss=\d+\.\d+GiB", result.stdout)), len(parts))

    def test_part_peak_memory_is_the_largest_descendant_even_when_nobody_reaps_it(self):
        rss = self.root / "peak"
        orphaning = "import subprocess, sys; subprocess.Popen([sys.executable, '-c', 'import time; a = bytearray(200_000_000); time.sleep(3)']); import time; time.sleep(3)"
        tool = REPO / "scripts/integration/integration-parts.py"
        subprocess.run([sys.executable, str(tool), "measure", str(rss), sys.executable, "-c", orphaning], check=True, timeout=15)
        self.assertGreater(int(rss.read_text()), 150_000_000)

    def test_one_part_of_a_full_run_keeps_its_results_and_the_parts_add_up(self):
        tests = [f"App.C{i}Tests.Works" for i in range(9)]
        times = self.times({f"App.C{i}Tests": 400 for i in range(9)})
        ran = []
        for number in range(1, 4):
            self.calls_file.unlink(missing_ok=True)
            results = self.root / f"results-{number}"
            result = self.invoke("--full", "--part", f"{number}/3", "--results", str(results), env_overrides={**times, "BP_TEST_LIST": ",".join(tests)})
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertEqual(len(self.part_runs()), 1)
            self.assertIn(f"part {number}/3: tests=", result.stdout)
            self.assertTrue((results / f"part-{number}" / "result.trx").is_file())
            ran += self.classes_in(self.part_runs()[0])
        self.assertEqual(sorted(ran), sorted(t.rsplit(".", 1)[0] for t in tests))

    def test_a_part_request_that_does_not_match_the_plan_fails_before_testing(self):
        tests = [f"App.C{i}Tests.Works" for i in range(9)]
        times = self.times({f"App.C{i}Tests": 400 for i in range(9)})
        for requested in ("1/2", "5/4", "0/4", "x"):
            with self.subTest(requested=requested):
                self.calls_file.unlink(missing_ok=True)
                result = self.invoke("--full", "--part", requested, env_overrides={**times, "BP_TEST_LIST": ",".join(tests)})
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual(self.part_runs(), [])

    def test_a_retried_part_that_writes_no_results_is_not_covered_by_the_earlier_ones(self):
        results = self.root / "kept"
        times = self.times({"App.ATests": 900, "App.BTests": 900})
        first = self.invoke("--full", "--part", "1/2", "--results", str(results), env_overrides=times)
        self.assertEqual(first.returncode, 0, first.stdout + first.stderr)
        retried = self.invoke("--full", "--part", "1/2", "--results", str(results), env_overrides={**times, "BP_TEST_NO_TRX": "1"})
        self.assertNotEqual(retried.returncode, 0, retried.stdout + retried.stderr)
        self.assertIn("not_run=1", retried.stdout)

    def plan_of(self, number, tests, expected_parts=3):
        results = self.root / "plans" / f"part-{number}"
        times = self.times({t.rsplit(".", 1)[0]: 400 for t in tests})
        result = self.invoke("--full", "--part", f"{number}/{expected_parts}", "--results", str(results), env_overrides={**times, "BP_TEST_LIST": ",".join(tests)})
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        digest = (results / "plan.sha256").read_text(encoding="utf-8")
        self.assertIn(f"plan sha256={digest}", result.stdout)
        return digest

    def compare_plans(self, expected=3):
        tool = REPO / "scripts/integration/integration-parts.py"
        return subprocess.run([sys.executable, str(tool), "compare-plans", str(self.root / "plans"), str(expected)], capture_output=True, text=True, timeout=15, check=False)

    def test_parts_prove_they_computed_the_same_complete_plan(self):
        tests = [f"App.C{i}Tests.Works" for i in range(9)]
        self.assertEqual(len({self.plan_of(number, tests if number % 2 else tests[::-1]) for number in range(1, 4)}), 1)
        same = self.compare_plans()
        self.assertEqual(same.returncode, 0, same.stdout + same.stderr)

        self.plan_of(3, [*tests, "App.C0Tests.Extra"])
        different = self.compare_plans()
        self.assertNotEqual(different.returncode, 0)
        self.assertIn("different plans", different.stderr)

    def test_a_cancelled_part_leaves_no_plan_and_fails_the_comparison(self):
        tests = [f"App.C{i}Tests.Works" for i in range(9)]
        for number in (1, 3):
            self.plan_of(number, tests)
        result = self.compare_plans()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("expected 3 plan hashes, found 2", result.stderr)

    def test_nightly_fails_a_hung_part_by_itself_and_judges_every_run(self):
        workflow = (REPO / ".github/workflows/nightly.yml").read_text(encoding="utf-8")
        integration = workflow[workflow.index("\n  integration:") : workflow.index("\n  report-failure:")]
        job_limit, step_limit = [int(value) for value in re.findall(r"timeout-minutes: (\d+)", integration)]
        self.assertLess(step_limit, job_limit)
        self.assertIn("--full", integration)
        self.assertIn("--no-build", integration)
        self.assertIn("-c Release --no-restore", integration)
        report = workflow[workflow.index("\n  report-failure:") :]
        self.assertIn("if: ${{ always() }}", report)
        self.assertIn("compare-plans plans 6", report)
        self.assertIn("uses: ./.github/workflows/windows.yml", workflow)
        self.assertIn("Windows=$WINDOWS_RESULT", report)
        for result in ("needs.ci.result", "needs.integration.result", "needs.windows.result", "steps.plans.outcome"):
            self.assertIn(result, report)

    def test_nightly_runs_every_part_of_the_full_suite(self):
        workflow = (REPO / ".github/workflows/nightly.yml").read_text(encoding="utf-8")
        parts = int(re.search(r"^MAX_PARTS = (\d+)$", (REPO / "scripts/integration/integration-parts.py").read_text(encoding="utf-8"), re.M)[1])
        matrix = re.search(r"part: \[([\d, ]+)\]", workflow)[1]
        self.assertEqual([int(number) for number in matrix.split(",")], list(range(1, parts + 1)))
        self.assertIn(f"--part ${{{{ matrix.part }}}}/{parts} ", workflow)

    def test_full_run_keeps_one_container_together_and_spreads_the_containers(self):
        repo = self.init_repo([])
        root = repo / "backup-backend/tests/integration-tests"
        sources = {
            "SqlKit.cs": "internal static class SqlKit { static object Server => TestContainers.MsSqlServer; }\n",
            "MsSqlOneTests.cs": "public sealed class MsSqlOneTests { object s = SqlKit.Server; }\n",
            "MsSqlTwoTests.cs": "public sealed class MsSqlTwoTests { object s = TestContainers.MsSqlServer; }\n",
            "SftpTests.cs": "public sealed class SftpTests { object s = SftpServer.Current; }\n",
            "S3Tests.cs": "public sealed class S3Tests { object s = TestContainers.S3TargetServer; }\n",
        }
        for name, text in sources.items():
            (root / name).write_text(text, encoding="utf-8")
        tests = [f"App.{name}.Works" for name in ("MsSqlOneTests", "MsSqlTwoTests", "SftpTests", "S3Tests")]
        tests += [f"App.Plain{i}Tests.Works" for i in range(30)]
        times = self.times({"App.MsSqlOneTests": 500, "App.MsSqlTwoTests": 500, "App.SftpTests": 800, "App.S3Tests": 600, **{f"App.Plain{i}Tests": 10 for i in range(30)}})
        result = self.invoke("--full", cwd=repo, env_overrides={**times, "BP_TEST_LIST": ",".join(tests)})
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        owner = {name: index for index, part in enumerate(self.classes_in(call) for call in self.part_runs()) for name in part}
        self.assertEqual(owner["App.MsSqlOneTests"], owner["App.MsSqlTwoTests"])
        self.assertNotEqual(owner["App.MsSqlOneTests"], owner["App.SftpTests"])

    def test_full_run_with_a_failing_part_still_runs_the_later_parts_and_fails(self):
        tests = [f"App.C{i}Tests.Works" for i in range(9)]
        result = self.invoke("--full", env_overrides={"BP_TEST_LIST": ",".join(tests), "BP_TEST_FAILING": tests[0]})
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(sum(len(self.classes_in(call)) for call in self.part_runs()), 9)
        self.assertIn("passed=8 failed=1", result.stdout)

    def test_full_run_fails_when_a_listed_test_does_not_run(self):
        result = self.invoke("--full", env_overrides={"BP_TEST_DROPPED": "App.BTests.Two", "BP_TEST_LIST": "App.ATests.One,App.BTests.Two,App.BTests.Three"})
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("did not run 1 listed tests, first: App.BTests.Two", result.stderr + result.stdout)
        self.assertIn("not_run=1", result.stdout)

    def test_full_run_compares_identities_and_not_only_counts(self):
        listed = "App.ATests.One,App.BTests.Two,App.BTests.Three"
        result = self.invoke("--full", env_overrides={"BP_TEST_LIST": listed, "BP_TEST_DROPPED": "App.BTests.Two", "BP_TEST_EXTRA": "App.BTests.Three"})
        output = result.stdout + result.stderr
        self.assertNotEqual(result.returncode, 0, output)
        self.assertIn("did not run 1 listed tests, first: App.BTests.Two", output)
        self.assertIn("ran unlisted or repeated tests, first: App.BTests.Three", output)

    def test_full_run_allows_more_results_than_listed_only_for_a_listed_theory(self):
        listed = "App.ATests.One,App.BTests.Theory"
        result = self.invoke("--full", env_overrides={"BP_TEST_LIST": listed, "BP_TEST_EXPANDED": "App.BTests.Theory"})
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("passed=3 failed=0", result.stdout)
        repeated = self.invoke("--full", env_overrides={"BP_TEST_LIST": listed, "BP_TEST_EXTRA": "App.ATests.One"})
        self.assertNotEqual(repeated.returncode, 0, repeated.stdout + repeated.stderr)

    def test_full_run_does_not_let_a_class_filter_match_a_longer_class_name(self):
        tests = ["App.ATests.One"] + [f"App.C{i}Tests.Works" for i in range(8)] + ["Zed.App.ATests.Two"]
        result = self.invoke("--full", env_overrides={"BP_TEST_LIST": ",".join(tests)})
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("passed=10 failed=0", result.stdout)

    def test_full_run_reads_only_the_listed_entries_and_handles_generic_names(self):
        tests = "App.ATests.One,App.BTests.Generic<Int32>(value: 1),App.BTests.Plain<String>"
        noise = {"BP_TEST_LIST": tests, "BP_TEST_LIST_PREAMBLE": "    indented build noise", "BP_TEST_LIST_STDERR": "    warn: on stderr"}
        result = self.invoke("--full", env_overrides=noise)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("passed=3 failed=0", result.stdout)

    def test_full_run_fails_on_an_entry_that_is_not_a_test_name(self):
        result = self.invoke("--full", env_overrides={"BP_TEST_LIST": "App.ATests.One,warn: something happened"})
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("not a test name: warn: something happened", result.stdout + result.stderr)
        self.assertEqual(self.part_runs(), [])

    def test_filters_with_alternatives_stay_grouped(self):
        result = self.invoke("--full", "--exclude", "FullyQualifiedName!~X|FullyQualifiedName!~Y", "--exclude", "FullyQualifiedName!~Z")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        for call in self.part_runs():
            self.assertIn("(FullyQualifiedName!~X|FullyQualifiedName!~Y)", self.filter_argument(call))
            self.assertIn("&(FullyQualifiedName!~Z)", self.filter_argument(call))
            self.assertRegex(self.filter_argument(call), r"^\([^()]*\)&\(")

    def test_full_run_names_a_crashed_part_with_its_exit_code_after_its_results_were_written(self):
        tests = [f"App.C{i}Tests.Works" for i in range(9)]
        result = self.invoke("--full", env_overrides={"BP_TEST_LIST": ",".join(tests), "BP_TEST_CRASH_CLASS": "App.C0Tests"})
        self.assertEqual(result.returncode, 137, result.stdout + result.stderr)
        self.assertRegex(result.stdout, r"part 1/\d+: .* exit=137")
        self.assertIn("part 1 exited with code 137", result.stderr + result.stdout)
        self.assertEqual(sum(len(self.classes_in(call)) for call in self.part_runs()), 9)

    def test_a_failed_memory_sample_does_not_end_the_wait_for_the_test_process(self):
        marker = self.root / "finished"
        child = f"import time, pathlib; time.sleep(2); pathlib.Path({str(marker)!r}).write_text('done'); raise SystemExit(7)"
        script = (
            "import importlib.util, pathlib, sys\n"
            f"spec = importlib.util.spec_from_file_location('parts', {str(REPO / 'scripts/integration/integration-parts.py')!r})\n"
            "parts = importlib.util.module_from_spec(spec); spec.loader.exec_module(parts)\n"
            "def broken(pid): raise KeyError('PPid')\n"
            "parts.descendants_rss = broken\n"
            f"sys.exit(parts.measure(pathlib.Path({str(self.root / 'rss')!r}), [sys.executable, '-c', {child!r}]))\n"
        )
        result = subprocess.run([sys.executable, "-c", script], capture_output=True, text=True, timeout=15, check=False)
        self.assertEqual(result.returncode, 7, result.stderr)
        self.assertTrue(marker.is_file())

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
                filter_arg = self.filter_argument(self.part_runs()[0])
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
        self.assert_runs_full_suite()
        self.assertEqual([call for call in self.recorded_calls() if "--no-build" not in call], [])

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
        self.assertEqual([call for call in self.recorded_calls() if "--no-build" not in call], [])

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
                self.assert_runs_full_suite()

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

    def test_a_small_selection_runs_one_part_and_the_other_matrix_parts_do_nothing(self):
        tests = "App.ATests.One,App.BTests.Two"
        times = self.times({"App.ATests": 100, "App.BTests": 100})
        results = self.root / "small-results"
        first = self.invoke("--full", "--part", "1/6", "--results", str(results), env_overrides={**times, "BP_TEST_LIST": tests})
        self.assertEqual(first.returncode, 0, first.stdout + first.stderr)
        self.assertEqual(len(self.part_runs()), 1)
        self.calls_file.unlink(missing_ok=True)
        other = self.invoke("--full", "--part", "4/6", "--results", str(results), env_overrides={**times, "BP_TEST_LIST": tests})
        self.assertEqual(other.returncode, 0, other.stdout + other.stderr)
        self.assertIn("no tests, the plan has 1 parts", other.stdout)
        self.assertEqual(self.part_runs(), [])
        self.assertTrue((results / "plan.sha256").is_file())
        self.assertTrue((results / "no-tests").is_file())
        self.assertFalse((results / "part-4").exists())

    def test_the_longest_class_gets_its_own_part(self):
        names = ["App.SlowTests", *[f"App.Fast{i}Tests" for i in range(10)]]
        times = self.times({"App.SlowTests": 5000, **{f"App.Fast{i}Tests": 100 for i in range(10)}})
        result = self.invoke("--full", env_overrides={**times, "BP_TEST_LIST": ",".join(f"{name}.Works" for name in names)})
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        owning = [self.classes_in(call) for call in self.part_runs() if "App.SlowTests" in self.classes_in(call)]
        self.assertEqual(owning, [{"App.SlowTests"}])

    def test_the_guarded_gate_is_a_matrix_with_one_named_gate(self):
        workflow = (REPO / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        parts = workflow[workflow.index("\n  guarded-integration-parts:") : workflow.index("\n  guarded-integration:")]
        gate = workflow[workflow.index("\n  guarded-integration:") :]
        self.assertIn("fail-fast: false", parts)
        self.assertIn("part: [1, 2, 3, 4, 5, 6]", parts)
        self.assertIn("--part ${{ matrix.part }}/6", parts)
        self.assertIn("Publish the Agent.Host for the smoke tests", parts)
        self.assertIn("BACKUP_PLATFORM_TEST_AGENT_HOST_PATH", parts)
        self.assertIn("    name: Guarded integration\n", gate)
        self.assertIn("if: ${{ always() }}", gate)
        self.assertIn("needs: [guarded-integration-select, guarded-integration-parts]", gate)
        self.assertIn("compare-plans plans 6", gate)
        self.assertIn("needs.guarded-integration-parts.result", gate)
        self.assertIn("SELECT_RESULT: ${{ needs.guarded-integration-select.result }}", gate)
        self.assertIn("run: scripts/integration/guarded-gate.sh", gate)

    def test_a_new_push_cancels_the_running_ci_of_a_pull_request_only(self):
        workflow = (REPO / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        self.assertIn("group: fast-ci-${{ github.ref }}", workflow)
        self.assertIn("cancel-in-progress: ${{ github.ref != 'refs/heads/main' }}", workflow)


if __name__ == "__main__":
    unittest.main(verbosity=2)
