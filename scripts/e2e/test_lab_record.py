import contextlib
import io
import unittest
from pathlib import Path

import lab_record

ROOT = Path(__file__).resolve().parents[2]
EXAMPLE = ROOT / "docs/e2e/results/example-smb-backup.md"
VALID = """# Lab scenario: Example

- Commit: 24424cb
- Date: 2026-12-19
- Environment: Fedora lab VM
- Inputs: source database e2e_src
- Lab constraints: VMs are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| C1 | Backup succeeds |
| C2 | Restore matches |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| C1 | PASS | stored |
| C2 | BLOCKED | VM unreachable |
"""

CRITERIA = {"C1": "Backup succeeds", "C2": "Restore matches"}


def capture(fn):
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        value = fn()
    return value, out.getvalue()


def runtime_record():
    return lab_record.begin("SMB backup", CRITERIA, "Fedora lab VM", "source database e2e_src",
                            commit="24424cb", day="2026-12-19")


class ValidatorTests(unittest.TestCase):
    def test_valid_record_has_no_errors(self):
        self.assertEqual(lab_record.validate_text(VALID), [])

    def test_committed_example_validates(self):
        self.assertEqual(lab_record.validate(EXAMPLE), [])

    def test_missing_field_is_reported(self):
        errors = lab_record.validate_text(VALID.replace("- Inputs: source database e2e_src\n", ""))
        self.assertIn("missing required field: Inputs", errors)

    def test_invalid_commit_is_reported(self):
        errors = lab_record.validate_text(VALID.replace("- Commit: 24424cb", "- Commit: main"))
        self.assertTrue(any("Commit must be" in error for error in errors))

    def test_impossible_date_is_reported(self):
        errors = lab_record.validate_text(VALID.replace("- Date: 2026-12-19", "- Date: 2026-02-30"))
        self.assertTrue(any("not a real date" in error for error in errors))

    def test_constraint_phrases_are_required(self):
        errors = lab_record.validate_text(VALID.replace(
            "VMs are shut down after the run and never snapshotted.", "Clean up afterwards."))
        self.assertTrue(any("Lab constraints must state" in error for error in errors))

    def test_missing_result_is_reported(self):
        errors = lab_record.validate_text(VALID.replace("| C2 | BLOCKED | VM unreachable |\n", ""))
        self.assertIn("criterion C2 has no result", errors)

    def test_duplicate_result_is_reported(self):
        errors = lab_record.validate_text(VALID + "| C1 | PASS | again |\n")
        self.assertIn("criterion C1 has 2 results", errors)

    def test_unknown_criterion_is_reported(self):
        errors = lab_record.validate_text(VALID.replace("| C2 | BLOCKED |", "| C9 | BLOCKED |"))
        self.assertIn("result for unknown criterion: C9", errors)

    def test_blocked_without_reason_is_reported(self):
        errors = lab_record.validate_text(VALID.replace("| C2 | BLOCKED | VM unreachable |", "| C2 | BLOCKED |  |"))
        self.assertIn("BLOCKED for C2 needs a reason", errors)

    def test_invalid_result_is_reported(self):
        errors = lab_record.validate_text(VALID.replace("| C1 | PASS |", "| C1 | OK |"))
        self.assertTrue(any("must be one of PASS, FAIL, BLOCKED" in error for error in errors))

    def test_hash_is_rejected(self):
        errors = lab_record.validate_text(VALID.replace("stored", "sha256 " + "b" * 64))
        self.assertTrue(any("hash-like" in error for error in errors))

    def test_personal_path_is_rejected(self):
        errors = lab_record.validate_text(VALID.replace("Fedora lab VM", "Fedora VM at /home/msarac/lab"))
        self.assertTrue(any("personal path" in error for error in errors))

    def test_secret_assignment_is_rejected(self):
        errors = lab_record.validate_text(VALID.replace("source database e2e_src",
                                                       "source database e2e_src token=abc123"))
        self.assertTrue(any("secret assignment" in error for error in errors))

    def test_non_markdown_record_is_rejected(self):
        self.assertTrue(any("not a Markdown record" in error for error in lab_record.validate("results.jsonl")))


class RuntimeTests(unittest.TestCase):
    def test_prints_criteria_before_one_result_per_criterion(self):
        def run():
            record = runtime_record()
            record.result("C1", "PASS", "stored on the share")
            record.result("C2", "BLOCKED", "VM unreachable")
            return record.finish()

        text, output = capture(run)
        self.assertLess(output.index("Criteria:"), output.index("PASS C1"))
        self.assertLess(output.index("Criteria:"), output.index("BLOCKED C2"))
        self.assertEqual(output.count("C1:"), 1)
        self.assertEqual(output.count("C2:"), 1)
        self.assertEqual(lab_record.validate_text(text), [])

    def test_unfinished_record_is_refused(self):
        def run():
            record = runtime_record()
            record.result("C1", "PASS")
            record.finish()

        with self.assertRaisesRegex(lab_record.RecordError, "without a result"):
            capture(run)

    def test_duplicate_result_is_refused(self):
        def run():
            record = runtime_record()
            record.result("C1", "PASS")
            record.result("C1", "PASS")

        with self.assertRaisesRegex(lab_record.RecordError, "already has a result"):
            capture(run)

    def test_fail_needs_a_reason(self):
        def run():
            record = runtime_record()
            record.result("C1", "FAIL")

        with self.assertRaisesRegex(lab_record.RecordError, "needs a reason"):
            capture(run)

    def test_block_all_marks_every_criterion(self):
        def run():
            record = runtime_record()
            record.block_all("Windows VM unreachable")
            return record.finish()

        text, _ = capture(run)
        self.assertEqual(text.count("| BLOCKED |"), 2)

    def test_hash_in_evidence_is_refused_at_finish(self):
        def run():
            record = runtime_record()
            record.result("C1", "PASS", "sha256 " + "a" * 64)
            record.result("C2", "PASS")
            return record.finish()

        with self.assertRaisesRegex(lab_record.RecordError, "hash-like"):
            capture(run)


if __name__ == "__main__":
    unittest.main()
