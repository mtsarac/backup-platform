#!/usr/bin/env python3
import os
import subprocess
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
GATE = REPO / "scripts/integration/guarded-gate.sh"


class GuardedGateTests(unittest.TestCase):
    def invoke(self, **values):
        env = {
            **os.environ,
            "EVENT_NAME": "pull_request",
            "IS_DRAFT": "false",
            "SELECT_RESULT": "success",
            "GUARDED": "true",
            "PARTS_RESULT": "success",
            **values,
        }
        return subprocess.run([str(GATE)], env=env, capture_output=True, text=True, timeout=10, check=False)

    def test_an_event_without_a_pull_request_passes(self):
        for event in ("push", "workflow_call", "schedule", ""):
            with self.subTest(event=event):
                self.assertEqual(self.invoke(EVENT_NAME=event, SELECT_RESULT="skipped", GUARDED="", PARTS_RESULT="skipped").returncode, 0)

    def test_a_draft_is_not_green(self):
        self.assertNotEqual(self.invoke(IS_DRAFT="true", SELECT_RESULT="skipped", GUARDED="", PARTS_RESULT="skipped").returncode, 0)

    def test_the_selection_must_have_succeeded(self):
        for result in ("failure", "cancelled", "skipped", ""):
            with self.subTest(result=result):
                self.assertNotEqual(self.invoke(SELECT_RESULT=result, GUARDED="", PARTS_RESULT="skipped").returncode, 0)

    def test_the_selection_must_report_a_guarded_result(self):
        self.assertNotEqual(self.invoke(GUARDED="").returncode, 0)

    def test_no_guarded_slices_pass_whatever_the_parts_say(self):
        for result in ("success", "skipped", "failure", "cancelled", ""):
            with self.subTest(result=result):
                self.assertEqual(self.invoke(GUARDED="false", PARTS_RESULT=result).returncode, 0)

    def test_guarded_slices_pass_only_when_every_part_succeeded(self):
        self.assertEqual(self.invoke(PARTS_RESULT="success").returncode, 0)
        for result in ("failure", "cancelled", "skipped", ""):
            with self.subTest(result=result):
                self.assertNotEqual(self.invoke(PARTS_RESULT=result).returncode, 0)


if __name__ == "__main__":
    unittest.main(verbosity=2)
