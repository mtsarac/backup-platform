#!/usr/bin/env python3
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
NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def listed_classes(listing):
    lines = listing.read_text(encoding="utf-8-sig").splitlines()
    return Counter(line.strip().split("(")[0].rsplit(".", 1)[0] for line in lines if line.startswith("    "))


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
    classes = listed_classes(listing)
    if not classes:
        raise SystemExit("Error: test discovery listed no tests; check the test filter and build output.")
    parts = split(classes, classes_using_shared_containers(tests_dir))
    for number, part in enumerate(parts, 1):
        expression = "|".join(f"FullyQualifiedName~{name}." for name in part)
        if base_filter:
            expression = f"({expression})&{base_filter}"
        (out_dir / f"part-{number}.filter").write_text(expression, encoding="utf-8")
    (out_dir / "plan.json").write_text(json.dumps({"listed": sum(classes.values()), "parts": [sum(classes[name] for name in part) for part in parts]}), encoding="utf-8")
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
    process = subprocess.Popen(command)
    peak = 0
    while True:
        peak = max(peak, descendants_rss(process.pid))
        try:
            status = process.wait(timeout=SAMPLE_SECONDS)
            break
        except subprocess.TimeoutExpired:
            continue
    if peak:
        rss_file.write_text(str(peak), encoding="utf-8")
    return status


def read_results(trx):
    try:
        return ET.parse(trx).getroot().findall("t:Results/t:UnitTestResult", NS)
    except (OSError, ET.ParseError) as error:
        print(f"Error: unreadable results {trx.parent.name}: {error}", file=sys.stderr)
        return []


def summary(out_dir, command, duration, run_status):
    plan_data = json.loads((out_dir / "plan.json").read_text(encoding="utf-8"))
    planned = plan_data["parts"]
    totals = Counter()
    lines = []
    errors = []
    for number, expected in enumerate(planned, 1):
        trx = out_dir / f"part-{number}" / "result.trx"
        results = read_results(trx)
        outcomes = Counter(result.attrib.get("outcome") for result in results)
        passed, skipped = outcomes["Passed"], outcomes["NotExecuted"]
        failed = len(results) - passed - skipped
        totals.update(passed=passed, failed=failed, skipped=skipped, not_run=max(expected - len(results), 0))
        if len(results) != expected:
            errors.append(f"Error: part {number} listed {expected}, ran {len(results)}.")
        rss = out_dir / f"part-{number}.rss"
        peak = f"{int(rss.read_text()) / 1024 ** 3:.1f}GiB" if rss.is_file() else "unknown"
        seconds = out_dir / f"part-{number}.seconds"
        elapsed = f" duration={seconds.read_text().strip()}s" if seconds.is_file() else ""
        lines.append(f"  part {number}/{len(planned)}: tests={len(results)} passed={passed} failed={failed} skipped={skipped} peak_rss={peak}{elapsed}")
    ran = totals["passed"] + totals["failed"] + totals["skipped"]
    if ran != plan_data["listed"]:
        errors.append(f"Error: listed {plan_data['listed']} tests, the parts ran {ran}.")
    head = f"Local integration: command=`{command}` passed={totals['passed']} failed={totals['failed']}"
    head += "".join(f" {name}={totals[name]}" for name in ("skipped", "not_run") if totals[name])
    print("\n".join([f"{head} duration={duration:.1f}s", *lines]))
    for error in errors:
        print(error, file=sys.stderr)
    return run_status or int(bool(errors or totals["failed"]))


def main(argv):
    action, *args = argv
    if action == "plan":
        plan(Path(args[0]), Path(args[1]), args[2], Path(args[3]))
        return 0
    if action == "measure":
        return measure(Path(args[0]), args[1:])
    if action == "summary":
        return summary(Path(args[0]), args[1], float(args[2]), int(args[3]))
    raise SystemExit(f"Error: unknown action {action}")


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
