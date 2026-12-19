"""Shared convention for manual lab scenario records.

A scenario publishes its criteria with begin(), prints one PASS, FAIL or
BLOCKED line per criterion with result(), and writes a sanitized Markdown
record under docs/e2e/results/ with write(). validate() is the gate for a
committed record.
"""
import argparse
import os
import re
import subprocess
import sys
from datetime import date
from pathlib import Path

RESULTS = ("PASS", "FAIL", "BLOCKED")
REQUIRED_FIELDS = ("Commit", "Date", "Environment", "Inputs", "Lab constraints")
CONSTRAINT_PHRASES = ("shut down", "never snapshotted")
COMMIT_PATTERN = re.compile(r"[0-9a-f]{7,40}")
DATE_PATTERN = re.compile(r"\d{4}-\d{2}-\d{2}")
ID_PATTERN = re.compile(r"[A-Za-z][A-Za-z0-9_-]*")
ROOT = Path(__file__).resolve().parents[2]
FORBIDDEN = (
    (re.compile(r"\b[0-9a-fA-F]{32,}\b"), "a hash-like value"),
    (re.compile(r"\beyJ[A-Za-z0-9_-]{10,}"), "a JWT"),
    (re.compile(r"\b(?:gh[pousr]|github_pat)_[A-Za-z0-9_]{20,}"), "a GitHub token"),
    (re.compile(r"\bAKIA[0-9A-Z]{16}\b"), "an AWS access key"),
    (re.compile(r"-----BEGIN [A-Z ]*PRIVATE KEY-----"), "a private key"),
    (re.compile(r"(?:/home/|/Users/|[A-Za-z]:\\Users\\)\S+"), "a personal path"),
    (re.compile(r"(?i)\b(?:password|passwd|secret|api[_-]?key|access[_-]?key|token)\s*[:=]\s*\S+"), "a secret assignment"),
)


class RecordError(ValueError):
    pass


def default_commit():
    try:
        done = subprocess.run(["git", "-C", str(ROOT), "rev-parse", "--short", "HEAD"],
                              capture_output=True, text=True, check=True)
    except (OSError, subprocess.CalledProcessError):
        return os.environ.get("BP_LAB_COMMIT", "")
    return done.stdout.strip()


def _table_rows(lines):
    rows = []
    for line in lines:
        stripped = line.strip()
        if not stripped.startswith("|"):
            continue
        cells = [cell.strip() for cell in stripped.strip("|").split("|")]
        if cells and cells[0].lower() == "id":
            continue
        if all(set(cell) <= set("-: ") for cell in cells):
            continue
        rows.append(cells)
    return rows


def _sections(lines):
    sections = {}
    current = None
    for line in lines:
        if line.startswith("## "):
            current = line[3:].strip()
            sections[current] = []
        elif current is not None:
            sections[current].append(line)
    return sections


def _forbidden_findings(text):
    findings = []
    for number, line in enumerate(text.splitlines(), 1):
        if line.startswith("- Commit:"):
            continue
        for pattern, label in FORBIDDEN:
            if pattern.search(line):
                findings.append(f"line {number} contains {label}")
    return findings


def validate_text(text):
    errors = []
    lines = text.splitlines()
    title = next((line for line in lines if line.startswith("# ")), "")
    if not title.startswith("# Lab scenario: ") or not title[len("# Lab scenario: "):].strip():
        errors.append("title must be '# Lab scenario: <name>'")
    fields = {}
    for line in lines:
        matched = re.match(r"^- ([^:]+):\s*(.*)$", line)
        if not matched:
            continue
        key, value = matched.group(1).strip(), matched.group(2).strip()
        if key in fields:
            errors.append(f"field {key} appears more than once")
        fields[key] = value
    for key in REQUIRED_FIELDS:
        if not fields.get(key):
            errors.append(f"missing required field: {key}")
    commit = fields.get("Commit", "")
    if commit and not COMMIT_PATTERN.fullmatch(commit):
        errors.append("Commit must be 7 to 40 lowercase hex characters")
    day = fields.get("Date", "")
    if day:
        if not DATE_PATTERN.fullmatch(day):
            errors.append("Date must be YYYY-MM-DD")
        else:
            try:
                date.fromisoformat(day)
            except ValueError:
                errors.append(f"Date is not a real date: {day}")
    constraints = fields.get("Lab constraints", "").lower()
    if constraints:
        for phrase in CONSTRAINT_PHRASES:
            if phrase not in constraints:
                errors.append(f"Lab constraints must state that VMs are {phrase}")
    sections = _sections(lines)
    criteria_rows = _table_rows(sections.get("Criteria", []))
    result_rows = _table_rows(sections.get("Results", []))
    if "Criteria" not in sections:
        errors.append("missing Criteria section")
    if "Results" not in sections:
        errors.append("missing Results section")
    if not criteria_rows:
        errors.append("Criteria must list at least one criterion")
    criteria = {}
    for index, cells in enumerate(criteria_rows, 1):
        if len(cells) != 2 or not cells[0] or not cells[1]:
            errors.append(f"criteria row {index} must have an ID and a criterion")
            continue
        criterion_id, criterion = cells
        if not ID_PATTERN.fullmatch(criterion_id):
            errors.append(f"invalid criterion ID: {criterion_id}")
        if criterion_id in criteria:
            errors.append(f"duplicate criterion ID: {criterion_id}")
        criteria[criterion_id] = criterion
    counts = {}
    for index, cells in enumerate(result_rows, 1):
        if len(cells) != 3:
            errors.append(f"results row {index} must have an ID, a result and an evidence cell")
            continue
        criterion_id, result, evidence = cells
        if criterion_id not in criteria:
            errors.append(f"result for unknown criterion: {criterion_id}")
        if result not in RESULTS:
            errors.append(f"result for {criterion_id} must be one of {', '.join(RESULTS)}")
        if result in ("FAIL", "BLOCKED") and not evidence:
            errors.append(f"{result} for {criterion_id} needs a reason")
        counts[criterion_id] = counts.get(criterion_id, 0) + 1
    for criterion_id in criteria:
        count = counts.get(criterion_id, 0)
        if count == 0:
            errors.append(f"criterion {criterion_id} has no result")
        elif count > 1:
            errors.append(f"criterion {criterion_id} has {count} results")
    errors.extend(_forbidden_findings(text))
    return errors


def validate(path):
    record = Path(path)
    if record.suffix != ".md":
        return [f"{record} is not a Markdown record"]
    if not record.is_file():
        return [f"{record} does not exist"]
    return validate_text(record.read_text(encoding="utf-8"))


class LabRecord:
    def __init__(self, title, criteria, environment, inputs, commit=None, day=None,
                 constraints="VMs are shut down after the run and never snapshotted."):
        if not title.strip():
            raise RecordError("a record needs a title")
        self.criteria = dict(criteria)
        if not self.criteria:
            raise RecordError("a record needs at least one criterion")
        if len(self.criteria) != len(criteria):
            raise RecordError("criterion IDs must be unique")
        for criterion_id, criterion in self.criteria.items():
            if not ID_PATTERN.fullmatch(criterion_id):
                raise RecordError(f"invalid criterion ID: {criterion_id}")
            if not criterion.strip():
                raise RecordError(f"criterion {criterion_id} is empty")
            if "|" in criterion:
                raise RecordError(f"criterion {criterion_id} must not contain a pipe")
        self.title = title.strip()
        self.environment = environment.strip()
        self.inputs = inputs.strip()
        self.constraints = constraints.strip()
        self.commit = commit or default_commit()
        if not COMMIT_PATTERN.fullmatch(self.commit):
            raise RecordError("commit must be 7 to 40 lowercase hex characters; pass commit explicitly")
        self.day = day or date.today().isoformat()
        if not DATE_PATTERN.fullmatch(self.day):
            raise RecordError("day must be YYYY-MM-DD")
        self.results = {}
        self.started = False

    def start(self):
        print(f"LAB SCENARIO: {self.title}")
        print(f"- Commit: {self.commit}")
        print(f"- Date: {self.day}")
        print(f"- Environment: {self.environment}")
        print(f"- Inputs: {self.inputs}")
        print(f"- Lab constraints: {self.constraints}")
        print("Criteria:")
        for criterion_id, criterion in self.criteria.items():
            print(f"  {criterion_id} {criterion}")
        self.started = True
        return self

    def result(self, criterion_id, result, evidence=""):
        if not self.started:
            raise RecordError("start the record before reporting results")
        if criterion_id not in self.criteria:
            raise RecordError(f"unknown criterion: {criterion_id}")
        if criterion_id in self.results:
            raise RecordError(f"criterion {criterion_id} already has a result")
        if result not in RESULTS:
            raise RecordError(f"result must be one of {', '.join(RESULTS)}")
        evidence = evidence.strip()
        if result in ("FAIL", "BLOCKED") and not evidence:
            raise RecordError(f"{result} for {criterion_id} needs a reason")
        if "|" in evidence:
            raise RecordError(f"evidence for {criterion_id} must not contain a pipe")
        self.results[criterion_id] = (result, evidence)
        line = f"{result} {criterion_id}: {self.criteria[criterion_id]}"
        if evidence:
            line += f" - {evidence}"
        print(line, flush=True)
        return result

    def blocked(self, criterion_id, reason):
        return self.result(criterion_id, "BLOCKED", reason)

    def block_all(self, reason):
        for criterion_id in self.criteria:
            if criterion_id not in self.results:
                self.blocked(criterion_id, reason)

    def _render(self):
        lines = [
            f"# Lab scenario: {self.title}",
            "",
            f"- Commit: {self.commit}",
            f"- Date: {self.day}",
            f"- Environment: {self.environment}",
            f"- Inputs: {self.inputs}",
            f"- Lab constraints: {self.constraints}",
            "",
            "## Criteria",
            "",
            "| ID | Criterion |",
            "|----|-----------|",
        ]
        for criterion_id, criterion in self.criteria.items():
            lines.append(f"| {criterion_id} | {criterion} |")
        lines.extend(["", "## Results", "", "| ID | Result | Evidence |", "|----|--------|----------|"])
        for criterion_id in self.criteria:
            result, evidence = self.results[criterion_id]
            lines.append(f"| {criterion_id} | {result} | {evidence} |")
        return "\n".join(lines)

    def finish(self):
        missing = [criterion_id for criterion_id in self.criteria if criterion_id not in self.results]
        if missing:
            raise RecordError("criteria without a result: " + ", ".join(missing))
        text = self._render()
        errors = validate_text(text)
        if errors:
            raise RecordError("; ".join(errors))
        return text

    def write(self, path):
        target = Path(path)
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(self.finish() + "\n", encoding="utf-8")
        return target


def begin(title, criteria, environment, inputs, commit=None, day=None,
          constraints="VMs are shut down after the run and never snapshotted."):
    return LabRecord(title, criteria, environment, inputs, commit=commit, day=day,
                     constraints=constraints).start()


def main(argv=None):
    parser = argparse.ArgumentParser(description="Validate committed lab scenario records.")
    commands = parser.add_subparsers(dest="command", required=True)
    check = commands.add_parser("validate", help="check one or more Markdown records")
    check.add_argument("records", nargs="+")
    args = parser.parse_args(argv)
    failed = False
    for name in args.records:
        errors = validate(name)
        if errors:
            failed = True
            print(f"FAIL {name}")
            for error in errors:
                print(f"  {error}")
        else:
            print(f"PASS {name}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
