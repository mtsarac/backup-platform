#!/usr/bin/env python3
import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile

ISSUE_TITLE = "Nightly CI failure on main"


def run_gh(args):
    result = subprocess.run(["gh", *args], capture_output=True, text=True, check=False)
    if result.returncode != 0:
        sys.stderr.write(result.stderr or result.stdout)
        sys.exit(result.returncode)
    return result.stdout


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", required=True)
    parser.add_argument("--run-url", required=True)
    parser.add_argument("--sha", required=True)
    parser.add_argument("--job-result", dest="job_results", action="append", required=True, metavar="NAME=RESULT")
    args = parser.parse_args()
    results = [value.rsplit("=", 1) for value in args.job_results]
    failed_jobs = [name if result == "failure" else f"{name} ({result})" for name, result in results if result != "success"]
    if not failed_jobs:
        return

    raw = run_gh([
        "issue", "list",
        "--repo", args.repo,
        "--state", "open",
        "--label", "bug",
        "--json", "number,title",
        "--limit", "100",
    ])
    issues = json.loads(raw or "[]")
    existing = next((item for item in issues if item.get("title") == ISSUE_TITLE), None)
    failed_display = ", ".join(failed_jobs)
    body = (
        f"Nightly full CI failed on `main`.\n\n"
        f"- **Run:** {args.run_url}\n"
        f"- **Commit:** `{args.sha}`\n"
        f"- **Failed jobs:** {failed_display}\n"
    )

    with tempfile.TemporaryDirectory(prefix="bp-nightly-issue-") as temp_dir:
        body_file = Path(temp_dir) / "body.md"
        body_file.write_text(body, encoding="utf-8")
        if existing is not None:
            out = run_gh([
                "issue", "comment",
                str(existing["number"]),
                "--repo", args.repo,
                "--body-file", str(body_file),
            ])
        else:
            out = run_gh([
                "issue", "create",
                "--repo", args.repo,
                "--label", "bug",
                "--title", ISSUE_TITLE,
                "--body-file", str(body_file),
            ])
        sys.stdout.write(out)


if __name__ == "__main__":
    main()
