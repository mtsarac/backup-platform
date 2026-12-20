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


def sample(agent, outcome, latency, tenant="t1", at=0):
    return {"agent": agent, "tenant": tenant, "at": at, "latencyMs": latency, "outcome": outcome, "status": 200}


class CrossTenant(unittest.TestCase):
    def test_overlapping_tenants_are_counted(self):
        samples = [sample("a", "successful", 300, "t1", at=0.0), sample("b", "successful", 300, "t2", at=0.1),
                   sample("c", "successful", 100, "t1", at=0.2), sample("d", "successful", 10, "t3", at=5.0),
                   sample("e", "capped", 10, "t4", at=0.2)]
        run = report.summarize_run("x", samples, 6.0, [])
        self.assertEqual(run["tenantsServed"], 3)
        self.assertEqual(run["maxConcurrentTenants"], 2)

    def test_no_claims_report_nothing_served(self):
        run = report.summarize_run("x", [sample("a", "empty", 10)], 1.0, [])
        self.assertEqual((run["tenantsServed"], run["maxConcurrentTenants"]), (0, 0))


class PairedBaseline(unittest.TestCase):
    RECORD = """# Lab scenario

### Agent steps

| Step | Agents | Claims/s | p95 ms |
| --- | --- | --- | --- |
| 100 | 100 | 19.91 | 3360.6 |
| 1000 | 1000 | 11.14 | 11626.6 |

### Fixed-total fan-out comparison
"""

    def test_reads_the_step_rows(self):
        rows = report.step_throughput(self.RECORD)
        self.assertEqual(rows["1000"], {"claimsPerSecond": 11.14, "p95": 11626.6})
        self.assertNotIn("fanout", rows)

    def test_missing_section_is_empty(self):
        self.assertEqual(report.step_throughput("# nothing here"), {})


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


def run(label, p95=100.0, errors=0, breach=0, deadlocks=0, counter=None, served=10, concurrent=10, mismatch=0):
    return {"label": label, "agents": 10, "tenants": 10, "repeats": 1,
            "polls": {"total": 10, "successful": 5, "empty": 3, "capped": 2, "error": errors},
            "latencyMs": {"p50": 5.0, "p95": p95, "p99": p95 * 2},
            "successfulLatencyMs": {"p50": 5.0, "p95": p95, "p99": p95 * 2}, "claimsPerSecond": 5.0,
            "advisoryLock": {"available": True, "p95": 1.0, "max": 2.0, "holdP95": 0.5},
            "counter": counter or {"available": False, "p95": None, "max": None, "holdP95": None},
            "capBreach": breach, "deadlocks": deadlocks, "tenantsServed": served,
            "maxConcurrentTenants": concurrent, "counterMismatch": mismatch}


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


class AfterCriteria(unittest.TestCase):
    COUNTER = {"available": True, "p95": 30.0, "max": 40.0, "holdP95": 20.0}
    PAIRED = {"100": {"claimsPerSecond": 1.0, "p95": 200.0}, "500": {"claimsPerSecond": 1.0, "p95": 200.0},
              "1000": {"claimsPerSecond": 1.0, "p95": 200.0}}

    def measured(self, **over):
        steps = [run("100", counter=self.COUNTER), run("500", counter=self.COUNTER), run("1000", counter=self.COUNTER)]
        return payload(baseline=False, measuredCommit="aaa1111", steps=steps, **over)

    def test_all_pass_on_a_measured_run(self):
        rows = report.after_criteria(self.measured(), self.PAIRED)
        for key in ("A1", "A2", "A3", "A4", "A5", "A6", "A7", "A8", "A9", "A10"):
            self.assertEqual(rows[key][0], "PASS", key)

    def test_throughput_below_the_baseline_fails(self):
        rows = report.after_criteria(self.measured(), {"1000": {"claimsPerSecond": 99.0, "p95": 1.0}})
        self.assertEqual(rows["A5"][0], "FAIL")

    def test_throughput_bar_is_the_target_step(self):
        paired = {"100": {"claimsPerSecond": 99.0, "p95": 1.0}, "1000": {"claimsPerSecond": 1.0, "p95": 200.0}}
        self.assertEqual(report.after_criteria(self.measured(), paired)["A5"][0], "PASS")

    def test_latency_above_the_bar_fails(self):
        steps = [run("100"), run("500"), run("1000", p95=300.0, counter=self.COUNTER)]
        self.assertEqual(report.after_criteria(payload(baseline=False, steps=steps), self.PAIRED)["A4"][0], "FAIL")

    def test_counter_mismatch_fails_the_invariant(self):
        steps = [run("100"), run("500"), run("1000", counter=self.COUNTER, mismatch=1)]
        self.assertEqual(report.after_criteria(payload(baseline=False, steps=steps), self.PAIRED)["A6"][0], "FAIL")

    def test_admission_margin_needs_counter_metrics(self):
        self.assertIsNone(report.admission_margin(run("100")))
        self.assertEqual(report.admission_margin(run("100", counter=self.COUNTER)), 50.0)


if __name__ == "__main__":
    unittest.main()
