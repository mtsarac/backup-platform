#!/usr/bin/env python3
import hashlib
import json
import math
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path

MAX_PARTS = 6
TARGET_SECONDS = 1680
DEFAULT_CLASS_SECONDS = 1.0
CLASS_TIMES = Path(__file__).with_name("integration-class-times.txt")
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


def container_kind(match):
    if match[1]:
        return match[1].lower()
    return "sftp" if match[0].startswith("Sftp") else "mssql"


def container_classes(tests_dir):
    sources = {
        path: path.read_text(encoding="utf-8-sig")
        for path in tests_dir.rglob("*.cs")
        if path.name != "TestContainers.cs" and not {"bin", "obj"} & set(path.relative_to(tests_dir).parts)
    }
    keys = {
        path: {container_kind(match) for match in CONTAINER_USE.finditer(text)}
        for path, text in sources.items()
    }
    keys = {path: found for path, found in keys.items() if found}
    while keys:
        helpers = {}
        for path, found in keys.items():
            for name in TYPE_DECLARATION.findall(sources[path]):
                if not name.endswith("Tests"):
                    helpers.setdefault(name, set()).update(found)
        if not helpers:
            break
        more = {}
        for path, text in sources.items():
            if path in keys:
                continue
            for name, found in helpers.items():
                if re.search(rf"\b{re.escape(name)}\b", text):
                    more[path] = found
                    break
        if not more:
            break
        keys.update(more)
    owners = {}
    for path, found in keys.items():
        for name in TYPE_DECLARATION.findall(sources[path]):
            owners.setdefault(name, set()).update(found)
    return {name: "+".join(sorted(found)) for name, found in owners.items()}


def split(weights, container_keys, count):
    items = []
    groups = {}
    for name, seconds in weights.items():
        key = container_keys.get(name.rsplit(".", 1)[-1].split("+")[0])
        if key:
            groups.setdefault(key, []).append(name)
        else:
            items.append((seconds, name, [name]))
    for key, names in groups.items():
        items.append((sum(weights[name] for name in names), key, sorted(names)))
    items.sort(key=lambda item: (-item[0], item[1]))
    target = sum(weights.values()) / count
    parts = [[] for _ in range(count)]
    loads = [0.0] * count
    while items:
        seconds, _label, members = items.pop(0)
        if len(members) > 1 and seconds > target:
            items = sorted(
                [(weights[name], name, [name]) for name in members] + items,
                key=lambda item: (-item[0], item[1]),
            )
            continue
        index = min(range(count), key=lambda candidate: (loads[candidate], candidate))
        parts[index].extend(members)
        loads[index] += seconds
    return [sorted(part) for part in parts if part]


def class_times():
    path = Path(os.environ.get("BP_TEST_CLASS_TIMES_FILE", CLASS_TIMES))
    times = {}
    if path.is_file():
        for line in path.read_text(encoding="utf-8").splitlines():
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            name, seconds = line.rsplit(None, 1)
            times[name] = float(seconds)
    average = sum(times.values()) / len(times) if times else DEFAULT_CLASS_SECONDS
    return times, average


def part_count(total_seconds):
    return max(1, min(MAX_PARTS, math.ceil(total_seconds / TARGET_SECONDS)))


def plan(listing, tests_dir, base_filter, out_dir):
    tests = listed_tests(listing)
    if not tests:
        raise SystemExit("Error: test discovery listed no tests; check the test filter and build output.")
    times, average = class_times()
    weights = {name: times.get(name, average) for name in tests}
    parts = split(weights, container_classes(tests_dir), part_count(sum(weights.values())))
    planned, filters = [], []
    for number, part in enumerate(parts, 1):
        expression = "|".join(class_filter(name, tests) for name in part)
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
