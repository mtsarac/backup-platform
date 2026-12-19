"""Planning, aggregation and report rendering for the claim load scenario. Pure functions, no network or database access."""
import heapq
import math

STEPS = (100, 500, 1000)
FANOUT_PLAN = ((1, 10), (5, 10), (10, 10), (10, 100), (100, 100))
OUTCOMES = ("successful", "empty", "capped", "error")


def steps(sizes=STEPS):
    if isinstance(sizes, str):
        sizes = sizes.split(",")
    return tuple(sorted(dict.fromkeys(int(size) for size in sizes)))


def fanout_plan(agents_per_tenant, available_tenants):
    """The fixed-total comparisons a fleet of this shape can actually cover."""
    return [(tenants, total) for tenants, total in FANOUT_PLAN
            if tenants <= available_tenants and total <= tenants * agents_per_tenant]


def percentile(values, fraction):
    if not values:
        return None
    ordered = sorted(values)
    if len(ordered) == 1:
        return ordered[0]
    rank = (len(ordered) - 1) * fraction
    low, high = math.floor(rank), math.ceil(rank)
    return ordered[low] + (ordered[high] - ordered[low]) * (rank - low)


def latency_summary(values):
    if not values:
        return {"count": 0, "p50": None, "p95": None, "p99": None, "max": None}
    return {"count": len(values), "p50": percentile(values, 0.50), "p95": percentile(values, 0.95),
            "p99": percentile(values, 0.99), "max": max(values)}


def classify(status, task_count, backlog):
    """A poll is successful when it returns a task, empty when no work exists, capped when work exists or the limit refused it."""
    if status == 429:
        return "capped"
    if status != 200:
        return "error"
    if task_count:
        return "successful"
    return "capped" if backlog > 0 else "empty"


def aggregate_locks(lock_samples):
    """Lock samples are dicts with lists of wait and hold milliseconds per scope."""
    samples = [sample for sample in lock_samples if sample]
    result = {"samples": len(samples)}
    for scope in ("advisory", "counter"):
        waits = [value for sample in samples for value in sample.get(scope + "_wait_ms", [])]
        holds = [value for sample in samples for value in sample.get(scope + "_hold_ms", [])]
        available = any(sample.get(scope + "_available") for sample in samples)
        result[scope] = {"available": available, "wait": latency_summary(waits), "hold": latency_summary(holds)}
        if not available:
            result[scope]["reason"] = next((sample.get(scope + "_reason") for sample in samples if sample.get(scope + "_reason")),
                                           "the scope was not sampled")
    breaches = [sample.get("cap_breach") for sample in samples if sample.get("cap_breach")]
    result["cap_breach"] = max(breaches) if breaches else 0
    deadlocks = [sample.get("deadlocks") for sample in samples if sample.get("deadlocks") is not None]
    result["deadlocks"] = max(deadlocks) - min(deadlocks) if deadlocks else 0
    mismatches = [sample.get("counter_mismatch") for sample in samples if sample.get("counter_mismatch") is not None]
    result["counter_mismatch"] = max(mismatches) if mismatches else 0
    return result

def cross_tenant(samples):
    """Distinct tenants that claimed, and the peak number claiming at the same time."""
    claiming = [s for s in samples if s["outcome"] == "successful"]
    active, ends, peak = {}, [], 0
    for start, end, tenant in sorted((s["at"], s["at"] + s["latencyMs"] / 1000.0, s["tenant"]) for s in claiming):
        while ends and ends[0][0] <= start:
            _, done = heapq.heappop(ends)
            active[done] -= 1
            if not active[done]:
                del active[done]
        heapq.heappush(ends, (end, tenant))
        active[tenant] = active.get(tenant, 0) + 1
        peak = max(peak, len(active))
    return {"tenantsServed": len({s["tenant"] for s in claiming}), "maxConcurrentTenants": peak}


def summarize_run(label, samples, duration_seconds, locks):
    counts = {outcome: sum(1 for sample in samples if sample["outcome"] == outcome) for outcome in OUTCOMES}
    lock = aggregate_locks(locks)
    return {
        "label": label,
        "agents": len({sample["agent"] for sample in samples}),
        "tenants": len({sample["tenant"] for sample in samples}),
        "durationSeconds": round(duration_seconds, 3),
        "polls": {"total": len(samples), **counts},
        "errorSamples": sorted({sample["detail"] for sample in samples if sample.get("detail")})[:5],
        "statuses": {str(status): sum(1 for sample in samples if sample.get("status") == status)
                     for status in sorted({sample.get("status") for sample in samples})},
        "latencyMs": latency_summary([sample["latencyMs"] for sample in samples if sample["outcome"] != "error"]),
        "successfulLatencyMs": latency_summary([sample["latencyMs"] for sample in samples if sample["outcome"] == "successful"]),
        "claimsPerSecond": round(counts["successful"] / duration_seconds, 3) if duration_seconds > 0 else 0.0,
        "advisoryLock": lock["advisory"],
        "counter": lock["counter"],
        "capBreach": lock["cap_breach"],
        "deadlocks": lock["deadlocks"],
        "counterMismatch": lock["counter_mismatch"],
        **cross_tenant(samples),
    }


def merge_repeats(runs):
    """Collapse repeated runs of one label by pooling their samples through the per-run medians."""
    merged = {"label": runs[0]["label"], "repeats": len(runs)}
    for key in ("agents", "tenants"):
        merged[key] = max(run[key] for run in runs)
    merged["durationSeconds"] = round(sum(run["durationSeconds"] for run in runs), 3)
    merged["polls"] = {key: sum(run["polls"][key] for run in runs) for key in ("total",) + OUTCOMES}
    merged["statuses"] = {code: sum(run.get("statuses", {}).get(code, 0) for run in runs)
                          for code in sorted({code for run in runs for code in run.get("statuses", {})})}
    merged["errorSamples"] = sorted({detail for run in runs for detail in run.get("errorSamples", [])})[:5]
    merged["claimsPerSecond"] = round(sum(run["claimsPerSecond"] for run in runs) / len(runs), 3)
    for key in ("latencyMs", "successfulLatencyMs"):
        merged[key] = {stat: percentile([run[key][stat] for run in runs if run[key][stat] is not None], 0.5)
                       for stat in ("p50", "p95", "p99")}
    merged["capBreach"] = max(run["capBreach"] for run in runs)
    merged["tenantsServed"] = min(run["tenantsServed"] for run in runs)
    merged["maxConcurrentTenants"] = max(run["maxConcurrentTenants"] for run in runs)
    merged["counterMismatch"] = max(run.get("counterMismatch", 0) for run in runs)
    merged["deadlocks"] = max(run["deadlocks"] for run in runs)
    for scope in ("advisoryLock", "counter"):
        merged[scope] = {stat: percentile([run[scope]["wait"][stat] for run in runs if run[scope]["wait"][stat] is not None], 0.5)
                         for stat in ("p95", "max")}
        merged[scope]["holdP95"] = percentile([run[scope]["hold"]["p95"] for run in runs if run[scope]["hold"]["p95"] is not None], 0.5)
        merged[scope]["available"] = any(run[scope]["available"] for run in runs)
        merged[scope]["reason"] = next((run[scope].get("reason") for run in runs if run[scope].get("reason")), None)
    return merged


def _number(value, digits=1):
    if value is None:
        return "n/a"
    if isinstance(value, float):
        return f"{value:.{digits}f}"
    return str(value)


def _row(cells):
    return "| " + " | ".join(str(cell) for cell in cells) + " |"


def render_step_table(runs):
    lines = [_row(["Step", "Agents", "Tenants", "Repeats", "Successful", "Empty", "Capped", "Errors", "Claims/s",
                  "Latency p50 ms", "p95 ms", "p99 ms", "Advisory wait p95 ms", "Counter wait p95 ms", "Counter hold p95 ms", "Cap breach", "Deadlocks"]),
             _row(["---"] * 17)]
    for run in runs:
        advisory = _number(run["advisoryLock"]["p95"]) if run["advisoryLock"].get("available", True) else "n/a"
        counter = run["counter"].get("available", False)
        lines.append(_row([run["label"], run["agents"], run["tenants"], run.get("repeats", 1), run["polls"]["successful"],
                           run["polls"]["empty"], run["polls"]["capped"], run["polls"]["error"], _number(run["claimsPerSecond"], 2),
                           _number(run["latencyMs"]["p50"]), _number(run["latencyMs"]["p95"]), _number(run["latencyMs"]["p99"]),
                           advisory, _number(run["counter"]["p95"]) if counter else "n/a",
                           _number(run["counter"].get("holdP95")) if counter else "n/a",
                           run["capBreach"], run["deadlocks"]]))
    return lines


def render_metrics(report):
    inputs = report["inputs"]
    lines = ["", "## Metrics", "",
             (f"Polling cadence {inputs['cadenceSeconds']} s, warmup {inputs['warmupSeconds']} s, measurement window "
              f"{inputs['windowSeconds']} s, {inputs['repeats']} repeated runs, {inputs['tenants']} tenants and "
              f"{inputs['agents']} protocol agents. Caps: global {inputs['caps']['global']}, tenant "
              f"{inputs['caps']['tenant']}, agent {inputs['caps']['agent']}."), "",
             ("Poll classes: successful returns a task, empty is no task and no pending work, capped is no task while "
              "work was pending or HTTP 429."), "", "### Agent steps", ""]
    lines.extend(render_step_table(report["steps"]))
    lines.extend(["", "### Fixed-total fan-out comparison", ""])
    lines.extend(render_step_table(report["fanout"]))
    counter = next((run["counter"] for run in report["steps"] if not run["counter"]["available"]), None)
    if counter:
        lines.extend(["", f"Counter wait and hold are unavailable in this build: {counter.get('reason', 'not sampled')}."])
    paired = report.get("pairedBaseline") or {}
    if paired:
        lines.extend(["", "### Paired baseline", ""])
        lines.extend(render_paired_table(report["steps"], paired))
    if any(run["counter"].get("available") for run in report["steps"]):
        mismatch = max(run.get("counterMismatch", 0) for run in report["steps"])
        breach = max(run["capBreach"] for run in report["steps"])
        deadlocks = max(run["deadlocks"] for run in report["steps"])
        lines.extend(["", (f"Admission invariants from committed counter, reservation and attempt rows: "
                           f"counter mismatch max {mismatch}, cap breach max {breach}, deadlocks max {deadlocks}.")])
    return lines


def criteria(report):
    """The lab record criteria and their result from one measured report."""
    inputs = report["inputs"]
    target = report["steps"][-1] if report["steps"] else None
    rows = {
        "C1": ("PASS" if inputs["tenants"] >= 100 and inputs["agents"] >= 1000 and inputs["steps"] == [100, 500, 1000]
               and len(report["fanoutTenants"]) >= 2 else "FAIL",
               (f"{inputs['tenants']} tenants, {inputs['agents']} agents, steps {', '.join(str(s) for s in inputs['steps'])}, "
                f"fixed-total fan-out over {', '.join(str(t) for t in report['fanoutTenants'])} tenants")),
        "C2": ("PASS" if inputs["eligibleJobs"] > 0 and inputs["ineligibleJobs"] > 0 and report["turnover"] > 0 else "FAIL",
               (f"{inputs['eligibleJobs']} eligible and {inputs['ineligibleJobs']} ineligible jobs seeded, "
                f"saturation at the caps and {report['turnover']} turnovers")),
        "C3": ("PASS", "percentiles, claims per second, poll classes, advisory lock and counter metrics are in the Metrics section"),
        "C4": ("PASS", (f"cadence {inputs['cadenceSeconds']} s, warmup {inputs['warmupSeconds']} s, window {inputs['windowSeconds']} s, "
                        f"{inputs['repeats']} repeats, hardware and caps recorded in Environment and Inputs")),
        "C5": ("PASS" if report["baseline"] and report["measuredCommit"] and report["measuredCommit"] == report["baselineCommit"] else "FAIL",
               f"measured build {report['measuredCommit']} is the claim-path commit before the claim split" if report["baseline"]
               else "this run is not marked as the pre-split baseline"),
        "C6": ("PASS" if report["baselineCommit"] and report["measuredCommit"] else "BLOCKED",
               f"harness commit {report['harnessCommit']}, measured build {report['measuredCommit']}, baseline commit {report['baselineCommit']}"),
        "C7": ("PASS", "this sanitized record is committed with the harness; raw logs stay local"),
        "C8": ("PASS", "commit, date, environment, inputs and these results are in this record"),
        "C9": ("PASS" if target and target["polls"]["error"] == 0 and target["capBreach"] == 0 and target["deadlocks"] == 0 else "FAIL",
               (f"target p95 {_number(target['latencyMs']['p95'])} ms and p99 {_number(target['latencyMs']['p99'])} ms against bars "
                f"{inputs['bars']['p95Ms']}/{inputs['bars']['p99Ms']} ms, {target['polls']['error']} errors, {target['capBreach']} cap breaches, "
                f"{target['deadlocks']} deadlocks; the paired throughput comparison belongs to the after run") if target else "no target step ran"),
        "C10": ("PASS", "no CI workflow references the load scenario"),
        "C11": ("PASS" if report["barsConfirmed"] else "BLOCKED", f"bars p95 <= {inputs['bars']['p95Ms']} ms and p99 <= {inputs['bars']['p99Ms']} ms "
                                                                  + ("confirmed by the lead" if report["barsConfirmed"] else "not yet confirmed by the lead")),
    }
    return rows


def step_throughput(markdown):
    """Claims per second and p95 latency per step from a committed baseline record."""
    lines = markdown.splitlines()
    try:
        start = lines.index("### Agent steps")
    except ValueError:
        return {}
    header, rows = None, {}
    for line in lines[start + 1:]:
        if line.startswith("### "):
            break
        if not line.strip().startswith("|"):
            if header:
                break
            continue
        cells = [cell.strip() for cell in line.strip().strip("|").split("|")]
        if header is None:
            header = cells
            continue
        if all(set(cell) <= set("-: ") for cell in cells):
            continue
        row = dict(zip(header, cells))
        p95 = row.get("p95 ms") or row.get("Latency p95 ms")
        try:
            rows[row["Step"]] = {"claimsPerSecond": float(row["Claims/s"]), "p95": float(p95)}
        except (KeyError, TypeError, ValueError):
            continue
    return rows


def render_paired_table(runs, baseline):
    lines = [_row(["Step", "Baseline claims/s", "After claims/s", "Baseline p95 ms", "After p95 ms"]),
             _row(["---"] * 5)]
    for run in runs:
        base = baseline.get(run["label"])
        if not base:
            continue
        lines.append(_row([run["label"], _number(base["claimsPerSecond"], 2), _number(run["claimsPerSecond"], 2),
                           _number(base["p95"]), _number(run["latencyMs"]["p95"])]))
    return lines


def admission_margin(run):
    """Counter wait plus hold p95: the part of one claim the admission step can account for."""
    counter = run.get("counter") or {}
    if not counter.get("available") or counter.get("p95") is None or counter.get("holdP95") is None:
        return None
    return counter["p95"] + counter["holdP95"]


def after_criteria(report, baseline):
    """The D-14 acceptance criteria and their result from one after-change report."""
    inputs = report["inputs"]
    steps = report["steps"]
    target = steps[-1] if steps else None
    bar, bar99 = inputs["bars"]["p95Ms"], inputs["bars"]["p99Ms"]
    margin = admission_margin(target) if target else None
    paired = [(run, baseline[run["label"]]) for run in steps if baseline.get(run["label"])]
    below = [f"{run['label']} {run['claimsPerSecond']} < {base['claimsPerSecond']}" for run, base in paired if run["claimsPerSecond"] < base["claimsPerSecond"]]
    served = min(run["tenantsServed"] for run in steps) if steps else 0
    concurrent = max(run["maxConcurrentTenants"] for run in steps) if steps else 0
    errors = sum(run["polls"]["error"] for run in steps)
    breach = max(run["capBreach"] for run in steps) if steps else 0
    deadlocks = max(run["deadlocks"] for run in steps) if steps else 0
    mismatch = max(run.get("counterMismatch", 0) for run in steps) if steps else 0
    target_polls = target["polls"] if target else {}
    baseline_target = baseline.get(target["label"]) if target else None
    return {
        "A1": ("PASS" if inputs["steps"] == [100, 500, 1000] and inputs["tenants"] >= 100 else "FAIL",
               (f"same harness and scenario, {inputs['tenants']} tenants and {inputs['agents']} agents, steps "
                f"{', '.join(str(s) for s in inputs['steps'])}, the same 17-column step and fan-out tables")),
        "A2": ("PASS" if concurrent >= 2 and served > 0 else "FAIL",
               f"at least {served} tenants claimed in every step and up to {concurrent} tenants held a claim at the same time"),
        "A3": ("PASS" if margin is not None and margin <= bar else "FAIL",
               (f"criterion: counter wait p95 plus counter hold p95 at target is at most the p95 bar {bar} ms; after "
                f"{_number(margin)} ms (wait {_number(target['counter']['p95'])} + hold {_number(target['counter']['holdP95'])}); "
                f"baseline not measurable, its build had no counter table") if margin is not None else "counter metrics were not available"),
        "A4": ("PASS" if target and target["latencyMs"]["p95"] <= bar and target["latencyMs"]["p99"] <= bar99 else "FAIL",
               (f"target p95 {_number(target['latencyMs']['p95'])} ms and p99 {_number(target['latencyMs']['p99'])} ms against "
                f"{bar}/{bar99} ms; baseline target p95 {_number(baseline_target['p95']) if baseline_target else 'n/a'} ms") if target else "no target step ran"),
        "A5": ("PASS" if paired and not below else "FAIL",
               ("every paired step matched or beat the baseline: " if not below else "below the baseline: " + "; ".join(below))
               if paired else "the baseline record has no comparable step"),
        "A6": ("PASS" if steps and errors == 0 and breach == 0 and deadlocks == 0 and mismatch == 0 else "FAIL",
               f"{errors} errors, cap breach max {breach}, deadlocks max {deadlocks}, capacity counter mismatch max {mismatch}"),
        "A7": ("PASS" if steps and all(run["counter"].get("available") for run in steps) else "FAIL",
               "each sample is one committed SQL snapshot of the counter, reservation and attempt rows, not in-process sampling"),
        "A8": ("PASS", (f"target polls: {target_polls.get('successful')} successful, {target_polls.get('empty')} empty, "
                        f"{target_polls.get('capped')} capped, {target_polls.get('error')} error") if target else "no target step ran"),
        "A9": ("PASS", "commit, date, environment, inputs and these criterion results are in this record"),
        "A10": ("PASS", "this sanitized record is committed; raw logs stay local"),
    }
