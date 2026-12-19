# Lab scenario: Claim path load: after

- Commit: 4b2a7e3d
- Date: 2026-12-19
- Environment: https://127.0.0.1:7180; host cachyos-ms x86_64, kernel 7.3.9-1-cachyos; database probe docker exec -i bp-postgres psql -U postgres -d backup_platform_dev -At
- Inputs: {"admissionCriterion": "counter wait p95 plus counter hold p95 at target is at most the p95 bar", "agents": 1000, "bars": {"p95Ms": 250.0, "p99Ms": 500.0}, "baselineCommit": "41ad15e6", "cadenceSeconds": 4.0, "caps": {"agent": 1, "global": 200, "tenant": 5}, "eligibleJobs": 1000, "enrollSourcePrefix": "127.0.2.", "harnessCommit": "4b2a7e3d", "ineligibleJobs": 100, "measuredCommit": "4b2a7e3d", "pairedBaseline": "docs/e2e/results/claim-load-baseline.md", "repeats": 3, "runsPerAgent": 3, "steps": [100, 500, 1000], "tenants": 100, "warmupSeconds": 15.0, "windowSeconds": 30.0}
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
| A2 | PASS | at least 47 tenants claimed in every step and up to 46 tenants held a claim at the same time |
| A3 | FAIL | criterion: counter wait p95 plus counter hold p95 at target is at most the p95 bar 250.0 ms; after 2869.7 ms (wait 1431.3 + hold 1438.4); baseline not measurable, its build had no counter table |
| A4 | FAIL | target p95 5910.2 ms and p99 7818.5 ms against 250.0/500.0 ms; baseline target p95 11626.6 ms |
| A5 | FAIL | below the baseline: 100 5.655 < 19.91; 500 9.445 < 19.52; 1000 3.242 < 11.14 |
| A6 | PASS | 0 errors, cap breach max 0, deadlocks max 0.0, capacity counter mismatch max 0.0 |
| A7 | PASS | each sample is one committed SQL snapshot of the counter, reservation and attempt rows, not in-process sampling |
| A8 | PASS | target polls: 296 successful, 0 empty, 18273 capped, 0 error |
| A9 | PASS | commit, date, environment, inputs and these criterion results are in this record |
| A10 | PASS | this sanitized record is committed; raw logs stay local |

## Metrics

Polling cadence 4.0 s, warmup 15.0 s, measurement window 30.0 s, 3 repeated runs, 100 tenants and 1000 protocol agents. Caps: global 200, tenant 5, agent 1.

Poll classes: successful returns a task, empty is no task and no pending work, capped is no task while work was pending or HTTP 429.

### Agent steps

| Step | Agents | Tenants | Repeats | Successful | Empty | Capped | Errors | Claims/s | Latency p50 ms | p95 ms | p99 ms | Advisory wait p95 ms | Counter wait p95 ms | Counter hold p95 ms | Cap breach | Deadlocks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 100 | 100 | 100 | 3 | 509 | 0 | 1891 | 0 | 5.66 | 491.7 | 819.4 | 943.3 | 0.0 | 462.7 | 471.3 | 0 | 0.0 |
| 500 | 500 | 100 | 3 | 850 | 0 | 10586 | 0 | 9.45 | 1205.9 | 1805.6 | 2180.7 | 1083.8 | 612.3 | 619.5 | 0 | 0.0 |
| 1000 | 1000 | 100 | 3 | 296 | 0 | 18273 | 0 | 3.24 | 2778.6 | 5910.2 | 7818.5 | 2366.4 | 1431.3 | 1438.4 | 0 | 0.0 |

### Fixed-total fan-out comparison

| Step | Agents | Tenants | Repeats | Successful | Empty | Capped | Errors | Claims/s | Latency p50 ms | p95 ms | p99 ms | Advisory wait p95 ms | Counter wait p95 ms | Counter hold p95 ms | Cap breach | Deadlocks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| fanout-1x10 | 10 | 1 | 3 | 120 | 0 | 120 | 0 | 1.33 | 204.9 | 380.9 | 506.7 | 74.3 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-5x10 | 10 | 5 | 3 | 240 | 0 | 0 | 0 | 2.67 | 106.7 | 153.0 | 165.5 | 0.0 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-10x10 | 10 | 10 | 3 | 240 | 0 | 0 | 0 | 2.67 | 139.8 | 486.2 | 544.8 | 0.0 | 0.0 | 0.0 | 0 | 0.0 |
| fanout-10x100 | 100 | 10 | 3 | 684 | 0 | 1663 | 0 | 7.60 | 293.4 | 343.7 | 358.5 | 210.4 | 71.6 | 74.4 | 0 | 0.0 |
| fanout-100x100 | 100 | 100 | 3 | 480 | 0 | 1920 | 0 | 5.33 | 302.7 | 684.8 | 790.6 | 0.0 | 372.8 | 378.8 | 0 | 0.0 |

### Paired baseline

| Step | Baseline claims/s | After claims/s | Baseline p95 ms | After p95 ms |
| --- | --- | --- | --- | --- |
| 100 | 19.91 | 5.66 | 3360.6 | 819.4 |
| 500 | 19.52 | 9.45 | 7462.9 | 1805.6 |
| 1000 | 11.14 | 3.24 | 11626.6 | 5910.2 |

Admission invariants from committed counter, reservation and attempt rows: counter mismatch max 0.0, cap breach max 0, deadlocks max 0.0.
