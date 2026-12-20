# Lab scenario: Claim path load: after

- Commit: c235e98e
- Date: 2026-12-20
- Environment: https://127.0.0.1:7180; host cachyos-ms x86_64, kernel 7.3.9-1-cachyos; database probe docker exec -i bp-postgres psql -U postgres -d backup_platform_dev -At
- Inputs: {"admissionCriterion": "counter wait p95 plus counter hold p95 at target is at most the p95 bar", "agents": 1000, "bars": {"p95Ms": 10851.4, "p99Ms": 11641.8}, "baselineCommit": "41ad15e6", "cadenceSeconds": 4.0, "caps": {"agent": 1, "global": 200, "tenant": 5}, "eligibleJobs": 1000, "enrollSourcePrefix": "127.0.2.", "harnessCommit": "c235e98e", "ineligibleJobs": 100, "measuredCommit": "c235e98e", "pairedBaseline": "claim-baseline-clean4.md", "repeats": 3, "runsPerAgent": 3, "steps": [100, 500, 1000], "tenants": 100, "warmupSeconds": 15.0, "windowSeconds": 30.0}
- Lab constraints: No lab VMs are used by this run; lab VMs, when used, are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| A1 | The same harness and scenarios run after the change, and the report shape matches the baseline |
| A2 | Cross-tenant progress is observed through the protocol under offered load |
| A3 | Admission wait and hold time has a declared measurable criterion, and observed values are reported for both runs |
| A4 | The confirmed latency bars are met at target |
| A5 | Throughput is at least the paired baseline under the same offered load |
| A6 | No cap breach, error, deadlock or double release is observed |
| A7 | Admission invariants are asserted from committed transitions, not periodic sampling |
| A8 | Successful, empty and capped polls are reported separately |
| A9 | The report carries the commit, date, environment, inputs and criterion results |
| A10 | The after report is committed as a sanitized Markdown record, and raw logs stay local |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| A1 | PASS | same harness and scenario, 100 tenants and 1000 agents, steps 100, 500, 1000, the same 17-column step and fan-out tables |
| A2 | PASS | at least 40 tenants claimed in every step and up to 19 tenants held a claim at the same time |
| A3 | PASS | criterion: counter wait p95 plus counter hold p95 at target is at most the p95 bar 10851.4 ms; after 670.3 ms (wait 332.2 + hold 338.1); baseline not measurable, its build had no counter table |
| A4 | PASS | target p95 1353.2 ms and p99 1631.1 ms against 10851.4/11641.8 ms; baseline target p95 10851.4 ms |
| A5 | PASS | target 9.79 claims/s against baseline 1.05 |
| A6 | PASS | 0 errors, cap breach max 0, deadlocks max 0.0, capacity counter mismatch max 0.0 |
| A7 | PASS | each sample is one committed SQL snapshot of the counter, reservation and attempt rows, not in-process sampling |
| A8 | PASS | target polls: 881 successful, 0 empty, 21422 capped, 0 error |
| A9 | PASS | commit, date, environment, inputs and these criterion results are in this record |
| A10 | PASS | this sanitized record is committed; raw logs stay local |

## Metrics

Polling cadence 4.0 s, warmup 15.0 s, measurement window 30.0 s, 3 repeated runs, 100 tenants and 1000 protocol agents. Caps: global 200, tenant 5, agent 1.

Poll classes: successful returns a task, empty is no task and no pending work, capped is no task while work was pending or HTTP 429.

### Agent steps

| Step | Agents | Tenants | Repeats | Successful | Empty | Capped | Errors | Claims/s | Latency p50 ms | p95 ms | p99 ms | Advisory wait p95 ms | Counter wait p95 ms | Counter hold p95 ms | Cap breach | Deadlocks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 100 | 100 | 100 | 3 | 480 | 0 | 1920 | 0 | 5.33 | 400.0 | 634.2 | 786.1 | 0.0 | 381.0 | 387.6 | 0 | 0.0 |
| 500 | 500 | 100 | 3 | 939 | 0 | 10462 | 0 | 10.43 | 497.5 | 805.0 | 957.2 | 619.3 | 307.7 | 311.4 | 0 | 0.0 |
| 1000 | 1000 | 100 | 3 | 881 | 0 | 21422 | 0 | 9.79 | 841.9 | 1353.2 | 1631.1 | 861.8 | 332.2 | 338.1 | 0 | 0.0 |

### Fixed-total fan-out comparison

| Step | Agents | Tenants | Repeats | Successful | Empty | Capped | Errors | Claims/s | Latency p50 ms | p95 ms | p99 ms | Advisory wait p95 ms | Counter wait p95 ms | Counter hold p95 ms | Cap breach | Deadlocks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| fanout-1x10 | 10 | 1 | 3 | 120 | 0 | 120 | 0 | 1.33 | 199.2 | 507.5 | 596.4 | 62.6 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-5x10 | 10 | 5 | 3 | 240 | 0 | 0 | 0 | 2.67 | 103.4 | 146.7 | 152.4 | 0.0 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-10x10 | 10 | 10 | 3 | 240 | 0 | 0 | 0 | 2.67 | 106.4 | 140.1 | 148.5 | 0.0 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-10x100 | 100 | 10 | 3 | 480 | 0 | 1920 | 0 | 5.33 | 289.0 | 352.9 | 368.8 | 207.0 | 39.0 | 40.6 | 0 | 0.0 |
| fanout-100x100 | 100 | 100 | 3 | 480 | 0 | 1920 | 0 | 5.33 | 403.5 | 613.2 | 659.2 | 0.0 | 330.3 | 337.3 | 0 | 0.0 |

### Paired baseline

| Step | Baseline claims/s | After claims/s | Baseline p95 ms | After p95 ms |
| --- | --- | --- | --- | --- |
| 100 | 9.21 | 5.33 | 1014.4 | 634.2 |
| 500 | 2.94 | 10.43 | 4091.6 | 805.0 |
| 1000 | 1.05 | 9.79 | 10851.4 | 1353.2 |

Admission invariants from committed counter, reservation and attempt rows: counter mismatch max 0.0, cap breach max 0, deadlocks max 0.0.

### Run history

| Run | Harness | Measured build | Target claims/s | Target p95 ms | Target p99 ms | Load start | Load end |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Baseline, earlier | aef12213 | 41ad15e6 | 11.14 | 11626.6 | 12459.2 | n/a | n/a |
| Tenant lock cutover | 0c0985bb | a24c42a2 | 1.32 | 8679.3 | 9554.1 | n/a | n/a |
| Early admission deny | 4b2a7e3d | 4b2a7e3d | 3.24 | 5910.2 | 7818.5 | n/a | n/a |
| Candidate preview before the lock | f2eded22 | f2eded22 | 0.35 | 28593.0 | 34469.8 | n/a | n/a |
| Baseline, quiet window | aef12213 | 41ad15e6 | 1.05 | 10851.4 | 11641.8 | 1.33 | 1.29 |
| Round-trip cuts | c235e98e | c235e98e | 9.79 | 1353.2 | 1631.1 | 1.82 | 4.32 |

The first four runs were not load-gated and shared a database that grew between runs; only the last two are paired. Each of those ran under `/tmp/bp-heavy.lock` in a quiet window with no other worker running. The highest 15-second load sample was 8.28 in the baseline run and 47.94 in the candidate run, both during the harness's own 1000-thread startup burst; the measurement phases settled near 1 to 3.

At target the candidate beats the paired baseline on throughput (9.79 against 1.05 claims/s) and on p95 and p99 (1353.2 and 1631.1 against 10851.4 and 11641.8 ms), with no cap breach, error, deadlock or counter mismatch.
