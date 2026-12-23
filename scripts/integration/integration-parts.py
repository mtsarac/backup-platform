#!/usr/bin/env python3
import hashlib
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path

PARTS = 4
SAMPLE_SECONDS = 1
CONTAINER_USE = re.compile(
    r"TestContainers\.(MsSql|AgentHost|Sftp|S3)\w*|SftpServer\.Current|MsSqlServer\.(ForAgentHost|FromEnvironment)"
    r"|\bMsSqlFixture\b|MsSqlCollection\.Name"
)
TYPE_DECLARATION = re.compile(
    r"^(?:public|internal)\s+(?:(?:sealed|static|abstract|partial|readonly)\s+)*(?:class|record|struct)\s+(\w+)", re.M
)
IDENTIFIER = r"[^\W\d]\w*(?:`\d+)?"
TEST_NAME = re.compile(rf"(?P<class>{IDENTIFIER}(?:[.+]{IDENTIFIER})*)\.(?P<method>[^\W\d]\w*)(?:<.*>)?(?:\(.*\))?")
LIST_HEADER = "The following Tests are available:"
NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def listed_tests(listing):
    lines = listing.read_text(encoding="utf-8-sig").splitlines()
    if LIST_HEADER not in lines:
        raise SystemExit("Error: test discovery printed no test list.")
    tests = {}
    for line in lines[lines.index(LIST_HEADER) + 1 :]:
        if not line.startswith("    "):
            continue
        name = line[4:]
        match = TEST_NAME.fullmatch(name)
        if not match:
            raise SystemExit(f"Error: test discovery listed an entry that is not a test name: {name}")
        tests.setdefault(match["class"], []).append(name)
    return tests


def class_filter(name, classes):
    terms = [f"FullyQualifiedName~{name}."]
    terms += [f"FullyQualifiedName!~{other}." for other in sorted(classes) if other != name and f"{name}." in f"{other}."]
    return terms[0] if len(terms) == 1 else f"({'&'.join(terms)})"


def classes_using_shared_containers(tests_dir):
    sources = {
        path: path.read_text(encoding="utf-8-sig")
        for path in tests_dir.rglob("*.cs")
        if path.name != "TestContainers.cs" and not {"bin", "obj"} & set(path.relative_to(tests_dir).parts)
    }
    selected = {path for path, text in sources.items() if CONTAINER_USE.search(text)}
    while True:
        helpers = {name for path in selected for name in TYPE_DECLARATION.findall(sources[path]) if not name.endswith("Tests")}
        if not helpers:
            break
        mentions = re.compile(r"\b(?:%s)\b" % "|".join(sorted(helpers)))
        more = {path for path, text in sources.items() if path not in selected and mentions.search(text)}
        if not more:
            break
        selected |= more
    return {name for path in selected for name in TYPE_DECLARATION.findall(sources[path])}


def split(classes, container_names):
    shared = sorted(name for name in classes if name.rsplit(".", 1)[-1].split("+")[0] in container_names)
    total = sum(classes.values())
    parts = [list(shared), *([] for _ in range(PARTS - 1))]
    before = sum(classes[name] for name in shared)
    for name in sorted(set(classes) - set(shared)):
        parts[min(PARTS - 1, int((before + classes[name] / 2) * PARTS / total))].append(name)
        before += classes[name]
    return [part for part in parts if part]


def plan(listing, tests_dir, base_filter, out_dir):
    tests = listed_tests(listing)
    if not tests:
        raise SystemExit("Error: test discovery listed no tests; check the test filter and build output.")
    sizes = {name: len(names) for name, names in tests.items()}
    parts = split(sizes, classes_using_shared_containers(tests_dir))
    planned, filters = [], []
    for number, part in enumerate(parts, 1):
        expression = "|".join(class_filter(name, sizes) for name in part)
        if base_filter:
            expression = f"({expression})&({base_filter})"
        (out_dir / f"part-{number}.filter").write_text(expression, encoding="utf-8")
        filters.append(expression)
        planned.append({"classes": part, "tests": sorted(test for name in part for test in tests[name])})
    (out_dir / "plan.json").write_text(json.dumps(planned), encoding="utf-8")
    complete = json.dumps([filters, planned]).encode()
    (out_dir / "plan.sha256").write_text(hashlib.sha256(complete).hexdigest(), encoding="utf-8")
    print(len(parts))


def descendants_rss(root):
    children, resident = {}, {}
    for status in Path("/proc").glob("[0-9]*/status"):
        try:
            fields = dict(line.split(":", 1) for line in status.read_text().splitlines() if ":" in line)
        except OSError:
            continue
        pid = int(status.parent.name)
        children.setdefault(int(fields["PPid"]), []).append(pid)
        resident[pid] = int(fields.get("VmRSS", "0").split()[0]) * 1024
    pending, sizes = [root], []
    while pending:
        pid = pending.pop()
        sizes.append(resident.get(pid, 0))
        pending.extend(children.get(pid, []))
    return max(sizes)


def measure(rss_file, command):
    peak = 0
    with subprocess.Popen(command) as process:
        while process.poll() is None:
            try:
                peak = max(peak, descendants_rss(process.pid))
            except (OSError, KeyError, ValueError, IndexError) as error:
                print(f"Warning: memory sample failed: {error!r}", file=sys.stderr)
            try:
                process.wait(timeout=SAMPLE_SECONDS)
            except subprocess.TimeoutExpired:
                pass
    if peak:
        rss_file.write_text(str(peak), encoding="utf-8")
    return process.returncode if process.returncode >= 0 else 128 - process.returncode


def read_results(trx):
    try:
        root = ET.parse(trx).getroot()
    except (OSError, ET.ParseError) as error:
        print(f"Error: unreadable results {trx.parent.name}: {error}", file=sys.stderr)
        return []
    classes = {
        test.attrib["id"]: test.find("t:TestMethod", NS).attrib["className"].split(",")[0]
        for test in root.findall("t:TestDefinitions/t:UnitTest", NS)
    }
    return [
        (classes.get(result.attrib.get("testId"), "unknown class"), result.attrib["testName"], result.attrib.get("outcome"))
        for result in root.findall("t:Results/t:UnitTestResult", NS)
    ]


def method_name(test):
    match = TEST_NAME.fullmatch(test)
    return f"{match['class']}.{match['method']}" if match else test


def compare(part, results):
    listed = Counter(part["tests"])
    ran = Counter(name for _, name, _ in results)
    expanded = {name for name in ran if name not in listed and method_name(name) != name and method_name(name) in listed}
    theories = {method_name(name) for name in expanded}
    return (
        [name for name in (listed - ran).elements() if name not in theories],
        [name for name in (ran - listed).elements() if name not in expanded],
        sorted({name for name, _, _ in results} - set(part["classes"])),
    )


def summary(out_dir, command, duration, run_status, only_part=None):
    planned = json.loads((out_dir / "plan.json").read_text(encoding="utf-8"))
    totals = Counter()
    lines = []
    errors = []
    for number, part in enumerate(planned, 1):
        if only_part and number != only_part:
            continue
        results = read_results(out_dir / f"part-{number}" / "result.trx")
        outcomes = Counter(outcome for _, _, outcome in results)
        passed, skipped = outcomes["Passed"], outcomes["NotExecuted"]
        failed = len(results) - passed - skipped
        missing, extra, foreign = compare(part, results)
        totals.update(passed=passed, failed=failed, skipped=skipped, not_run=len(missing))
        if missing:
            errors.append(f"Error: part {number} did not run {len(missing)} listed tests, first: {missing[0]}")
        if extra:
            errors.append(f"Error: part {number} ran unlisted or repeated tests, first: {extra[0]}")
        if foreign:
            errors.append(f"Error: part {number} ran classes of another part: {', '.join(foreign)}")
        rss = out_dir / f"part-{number}.rss"
        peak = f"{int(rss.read_text()) / 1024 ** 3:.1f}GiB" if rss.is_file() else "unknown"
        seconds = out_dir / f"part-{number}.seconds"
        elapsed = f" duration={seconds.read_text().strip()}s" if seconds.is_file() else ""
        status = int((out_dir / f"part-{number}.status").read_text())
        exited = f" exit={status}" if status else ""
        if status:
            errors.append(f"Error: part {number} exited with code {status}.")
        lines.append(f"  part {number}/{len(planned)}: tests={len(results)} passed={passed} failed={failed} skipped={skipped} peak_rss={peak}{elapsed}{exited}")
    head = f"Local integration: command=`{command}` passed={totals['passed']} failed={totals['failed']}"
    head += "".join(f" {name}={totals[name]}" for name in ("skipped", "not_run") if totals[name])
    digest = (out_dir / "plan.sha256").read_text(encoding="utf-8")
    print("\n".join([f"{head} duration={duration:.1f}s", *lines, f"  plan sha256={digest}"]))
    for error in errors:
        print(error, file=sys.stderr)
    return run_status or int(bool(errors or totals["failed"]))


def compare_plans(directory, expected):
    hashes = [path.read_text(encoding="utf-8").strip() for path in sorted(directory.rglob("plan.sha256"))]
    if len(hashes) != expected:
        print(f"Error: expected {expected} plan hashes, found {len(hashes)}.", file=sys.stderr)
        return 1
    if len(set(hashes)) != 1:
        print(f"Error: the parts computed different plans: {', '.join(hashes)}", file=sys.stderr)
        return 1
    print(f"All {expected} parts computed the plan {hashes[0]}.")
    return 0


def main(argv):
    action, *args = argv
    if action == "plan":
        plan(Path(args[0]), Path(args[1]), args[2], Path(args[3]))
        return 0
    if action == "measure":
        return measure(Path(args[0]), args[1:])
    if action == "summary":
        return summary(Path(args[0]), args[1], float(args[2]), int(args[3]), *map(int, args[4:]))
    if action == "compare-plans":
        return compare_plans(Path(args[0]), int(args[1]))
    raise SystemExit(f"Error: unknown action {action}")


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
