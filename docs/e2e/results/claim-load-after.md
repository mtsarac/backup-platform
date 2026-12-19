# Lab scenario: Claim path load: after

- Commit: f2eded22
- Date: 2026-12-19
- Environment: https://127.0.0.1:7180; host cachyos-ms x86_64, kernel 7.3.9-1-cachyos; database probe docker exec -i bp-postgres psql -U postgres -d backup_platform_dev -At
- Inputs: {"admissionCriterion": "counter wait p95 plus counter hold p95 at target is at most the p95 bar", "agents": 1000, "bars": {"p95Ms": 250.0, "p99Ms": 500.0}, "baselineCommit": "41ad15e6", "cadenceSeconds": 4.0, "caps": {"agent": 1, "global": 200, "tenant": 5}, "eligibleJobs": 1000, "enrollSourcePrefix": "127.0.2.", "harnessCommit": "f2eded22", "ineligibleJobs": 100, "measuredCommit": "f2eded22", "pairedBaseline": "docs/e2e/results/claim-load-baseline.md", "repeats": 3, "runsPerAgent": 3, "steps": [100, 500, 1000], "tenants": 100, "warmupSeconds": 15.0, "windowSeconds": 30.0}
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
| A2 | PASS | at least 10 tenants claimed in every step and up to 42 tenants held a claim at the same time |
| A3 | PASS | criterion: counter wait p95 plus counter hold p95 at target is at most the p95 bar 250.0 ms; after 0.0 ms (wait 0.0 + hold 0.0); baseline not measurable, its build had no counter table |
| A4 | FAIL | target p95 28593.0 ms and p99 34469.8 ms against 250.0/500.0 ms; baseline target p95 11626.6 ms |
| A5 | FAIL | below the baseline: 100 7.078 < 19.91; 500 8.653 < 19.52; 1000 0.349 < 11.14 |
| A6 | FAIL | 1 errors, cap breach max 0, deadlocks max 0.0, capacity counter mismatch max 0.0 |
| A7 | PASS | each sample is one committed SQL snapshot of the counter, reservation and attempt rows, not in-process sampling |
| A8 | PASS | target polls: 37 successful, 0 empty, 5564 capped, 1 error |
| A9 | PASS | commit, date, environment, inputs and these criterion results are in this record |
| A10 | PASS | this sanitized record is committed; raw logs stay local |

## Metrics

Polling cadence 4.0 s, warmup 15.0 s, measurement window 30.0 s, 3 repeated runs, 100 tenants and 1000 protocol agents. Caps: global 200, tenant 5, agent 1.

Poll classes: successful returns a task, empty is no task and no pending work, capped is no task while work was pending or HTTP 429.

### Agent steps

| Step | Agents | Tenants | Repeats | Successful | Empty | Capped | Errors | Claims/s | Latency p50 ms | p95 ms | p99 ms | Advisory wait p95 ms | Counter wait p95 ms | Counter hold p95 ms | Cap breach | Deadlocks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 100 | 100 | 100 | 3 | 637 | 0 | 1739 | 0 | 7.08 | 767.5 | 1535.6 | 1860.3 | 0.0 | 612.8 | 613.7 | 0 | 0.0 |
| 500 | 500 | 100 | 3 | 779 | 0 | 10813 | 0 | 8.65 | 1423.4 | 2062.4 | 2355.1 | 1593.7 | 1006.0 | 1017.5 | 0 | 0.0 |
| 1000 | 962 | 100 | 3 | 37 | 0 | 5564 | 1 | 0.35 | 12216.6 | 28593.0 | 34469.8 | 292.6 | 0.0 | 0.0 | 0 | 0.0 |

### Fixed-total fan-out comparison

| Step | Agents | Tenants | Repeats | Successful | Empty | Capped | Errors | Claims/s | Latency p50 ms | p95 ms | p99 ms | Advisory wait p95 ms | Counter wait p95 ms | Counter hold p95 ms | Cap breach | Deadlocks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| fanout-1x10 | 10 | 1 | 3 | 120 | 0 | 120 | 0 | 1.33 | 300.5 | 434.3 | 485.1 | 143.7 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-5x10 | 10 | 5 | 3 | 240 | 0 | 0 | 0 | 2.67 | 139.7 | 203.4 | 213.4 | 0.0 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-10x10 | 10 | 10 | 3 | 240 | 0 | 0 | 0 | 2.67 | 187.7 | 284.7 | 303.3 | 0.0 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-10x100 | 100 | 10 | 3 | 690 | 0 | 1647 | 0 | 7.67 | 476.6 | 934.8 | 989.4 | 443.0 | 150.2 | 157.7 | 0 | 0.0 |
| fanout-100x100 | 100 | 100 | 3 | 599 | 0 | 1767 | 0 | 6.66 | 537.6 | 951.1 | 999.1 | 0.0 | 552.9 | 557.1 | 0 | 0.0 |

### Paired baseline

| Step | Baseline claims/s | After claims/s | Baseline p95 ms | After p95 ms |
| --- | --- | --- | --- | --- |
| 100 | 19.91 | 7.08 | 3360.6 | 1535.6 |
| 500 | 19.52 | 8.65 | 7462.9 | 2062.4 |
| 1000 | 11.14 | 0.35 | 11626.6 | 28593.0 |

Admission invariants from committed counter, reservation and attempt rows: counter mismatch max 0.0, cap breach max 0, deadlocks max 0.0.

### Run history

| Run | Harness | Measured build | Target claims/s | Target p95 ms | Target p99 ms |
| --- | --- | --- | --- | --- | --- |
| Baseline | aef12213 | 41ad15e6 | 11.14 | 11626.6 | 12459.2 |
| Tenant lock cutover | 0c0985bb | a24c42a2 | 1.32 | 8679.3 | 9554.1 |
| Early admission deny | 4b2a7e3d | 4b2a7e3d | 3.24 | 5910.2 | 7818.5 |
| Candidate preview before the lock | f2eded22 | f2eded22 | 0.35 | 28593.0 | 34469.8 |
