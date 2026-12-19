import unittest

import claim_load_report as report


class Planning(unittest.TestCase):
    def test_steps_are_sorted_and_unique(self):
        self.assertEqual(report.steps("1000,100,500,100"), (100, 500, 1000))
    def test_fanout_plan_keeps_each_total_fixed(self):
        self.assertEqual(report.fanout_plan(agents_per_tenant=10, available_tenants=10),
                         [(1, 10), (5, 10), (10, 10), (10, 100)])

    def test_fanout_plan_skips_a_comparison_the_fleet_cannot_cover(self):
        self.assertEqual(report.fanout_plan(agents_per_tenant=10, available_tenants=5), [(1, 10), (5, 10)])
        self.assertEqual(report.fanout_plan(agents_per_tenant=2, available_tenants=100), [(5, 10), (10, 10), (100, 100)])


class Latency(unittest.TestCase):
    def test_known_percentiles(self):
        values = list(range(1, 101))
        self.assertAlmostEqual(report.percentile(values, 0.50), 50.5)
        self.assertAlmostEqual(report.percentile(values, 0.95), 95.05)
        self.assertAlmostEqual(report.percentile(values, 0.99), 99.01)

    def test_single_value_and_empty(self):
        self.assertEqual(report.percentile([7], 0.95), 7)
        self.assertIsNone(report.percentile([], 0.95))
        self.assertEqual(report.latency_summary([])["count"], 0)

    def test_summary_carries_max(self):
        summary = report.latency_summary([5, 1, 9])
        self.assertEqual((summary["p50"], summary["max"]), (5, 9))


class Classification(unittest.TestCase):
    def test_task_is_successful(self):
        self.assertEqual(report.classify(200, 1, 0), "successful")

    def test_no_task_and_no_backlog_is_empty(self):
        self.assertEqual(report.classify(200, 0, 0), "empty")

    def test_no_task_with_backlog_is_capped(self):
        self.assertEqual(report.classify(200, 0, 3), "capped")

    def test_rate_limit_is_capped(self):
        self.assertEqual(report.classify(429, 0, 0), "capped")

    def test_server_error_is_an_error(self):
        self.assertEqual(report.classify(500, 0, 0), "error")
        self.assertEqual(report.classify(0, 0, 0), "error")


def sample(agent, outcome, latency, tenant="t1"):
    return {"agent": agent, "tenant": tenant, "at": 0, "latencyMs": latency, "outcome": outcome, "status": 200}


class Summarizing(unittest.TestCase):
    def test_counts_and_throughput_are_separate(self):
        samples = [sample("a", "successful", 10), sample("a", "empty", 20), sample("b", "capped", 30), sample("b", "error", 40)]
        run = report.summarize_run("100", samples, 2.0, [])
        self.assertEqual(run["polls"], {"total": 4, "successful": 1, "empty": 1, "capped": 1, "error": 1})
        self.assertEqual(run["statuses"], {"200": 4})
        self.assertEqual(run["claimsPerSecond"], 0.5)
        self.assertEqual(run["latencyMs"]["max"], 30)
        self.assertEqual(run["successfulLatencyMs"]["p50"], 10)

    def test_lock_scopes_are_reported_or_explained(self):
        locks = [{"advisory_available": True, "advisory_wait_ms": [5, 15], "advisory_hold_ms": [2],
                  "counter_available": False, "counter_reason": "the capacity counter table is not present in this build",
                  "cap_breach": 2, "deadlocks": 4},
                 {"advisory_available": True, "advisory_wait_ms": [25], "advisory_hold_ms": [4],
                  "counter_available": False, "cap_breach": 0, "deadlocks": 6}]
        run = report.summarize_run("100", [sample("a", "successful", 1)], 1.0, locks)
        self.assertEqual(run["advisoryLock"]["wait"]["max"], 25)
        self.assertEqual(run["advisoryLock"]["hold"]["count"], 2)
        self.assertFalse(run["counter"]["available"])
        self.assertIn("not present", run["counter"]["reason"])
        self.assertEqual(run["capBreach"], 2)
        self.assertEqual(run["deadlocks"], 2)

    def test_merge_repeats_is_the_median_of_runs(self):
        runs = []
        for repeat, latency in ((1, 10), (2, 30), (3, 20)):
            run = report.summarize_run("100", [sample("a", "successful", latency)], 1.0, [])
            run["repeat"] = repeat
            runs.append(run)
        merged = report.merge_repeats(runs)
        self.assertEqual(merged["repeats"], 3)
        self.assertAlmostEqual(merged["latencyMs"]["p95"], 20)
        self.assertEqual(merged["polls"]["successful"], 3)


def run(label, p95=100.0, errors=0, breach=0, deadlocks=0):
    return {"label": label, "agents": 10, "tenants": 10, "repeats": 1,
            "polls": {"total": 10, "successful": 5, "empty": 3, "capped": 2, "error": errors},
            "latencyMs": {"p50": 5.0, "p95": p95, "p99": p95 * 2},
            "successfulLatencyMs": {"p50": 5.0, "p95": p95, "p99": p95 * 2}, "claimsPerSecond": 5.0,
            "advisoryLock": {"available": True, "p95": 1.0, "max": 2.0, "holdP95": 0.5},
            "counter": {"available": False, "p95": None, "max": None, "holdP95": None},
            "capBreach": breach, "deadlocks": deadlocks}


def payload(**over):
    value = {"commit": "abc1234", "harnessCommit": "abc1234", "measuredCommit": "def5678", "baselineCommit": "def5678",
             "baseline": True, "barsConfirmed": True, "turnover": 12, "fanoutTenants": [1, 5, 10],
             "steps": [run("100"), run("500"), run("1000")], "fanout": [run("fanout-1")],
             "inputs": {"tenants": 100, "agents": 1000, "steps": [100, 500, 1000], "cadenceSeconds": 4.0, "warmupSeconds": 15.0,
                        "windowSeconds": 30.0, "repeats": 3, "eligibleJobs": 1000, "ineligibleJobs": 100,
                        "bars": {"p95Ms": 250.0, "p99Ms": 500.0}, "caps": {"global": 200, "tenant": 5, "agent": 1}}}
    value.update(over)
    return value


class Rendering(unittest.TestCase):
    def test_metrics_render_every_step_and_the_counter_gap(self):
        lines = report.render_metrics(payload())
        text = "\n".join(lines)
        self.assertIn("### Agent steps", text)
        self.assertIn("| 1000 |", text)
        self.assertIn("Counter wait and hold are unavailable", text)

    def test_step_table_has_one_row_per_run(self):
        rows = report.render_step_table([run("100"), run("500")])
        self.assertEqual(len(rows), 4)

    def test_criteria_report_baseline_identity(self):
        rows = report.criteria(payload())
        self.assertEqual(rows["C5"][0], "PASS")
        self.assertEqual(rows["C6"][0], "PASS")
        self.assertEqual(rows["C11"][0], "PASS")

    def test_criteria_fail_when_the_run_is_not_the_baseline(self):
        rows = report.criteria(payload(baseline=False, measuredCommit="aaa1111"))
        self.assertEqual(rows["C5"][0], "FAIL")

    def test_criteria_fail_on_cap_breach(self):
        rows = report.criteria(payload(steps=[run("100"), run("500"), run("1000", breach=1)]))
        self.assertEqual(rows["C9"][0], "FAIL")

    def test_unconfirmed_bars_block(self):
        self.assertEqual(report.criteria(payload(barsConfirmed=False))["C11"][0], "BLOCKED")


if __name__ == "__main__":
    unittest.main()
