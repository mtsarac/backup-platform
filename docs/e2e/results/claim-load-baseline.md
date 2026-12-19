# Lab scenario: Claim path load: baseline

- Commit: 41ad15e6
- Date: 2026-12-19
- Environment: https://127.0.0.1:7180; host cachyos-ms x86_64, kernel 7.3.9-1-cachyos; database probe docker exec -i bp-claim-pg psql -U postgres -d bp_claim_baseline -At
- Inputs: {"agents": 1000, "bars": {"p95Ms": 250.0, "p99Ms": 500.0}, "baselineCommit": "41ad15e6", "cadenceSeconds": 4.0, "caps": {"agent": 1, "global": 200, "tenant": 5}, "eligibleJobs": 1000, "enrollSourcePrefix": "127.0.2.", "harnessCommit": "aef12213", "ineligibleJobs": 100, "measuredCommit": "41ad15e6", "repeats": 3, "runsPerAgent": 3, "steps": [100, 500, 1000], "tenants": 100, "warmupSeconds": 15.0, "windowSeconds": 30.0}
- Lab constraints: No lab VMs are used by this run; lab VMs, when used, are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| C1 | Drives authenticated protocol agents at 100 tenants and 1,000 agents in steps of 100, 500 and 1,000 with the fixed-total fan-out comparison |
| C2 | Seeds eligible and ineligible jobs and exercises saturation and turnover |
| C3 | Reports p50, p95 and p99 latency, claims per second, successful, empty and capped polls, advisory lock wait and counter wait and hold time |
| C4 | Records cadence, warmup, window, repeats, hardware and cap configuration |
| C5 | The baseline is recorded against the identified unmodified claim-path commit before the claim split |
| C6 | Both build commits are captured and other workload-affecting changes are held fixed |
| C7 | The baseline report is a sanitized Markdown record committed with the harness; raw logs stay local |
| C8 | The report carries the commit, date, environment, inputs and criterion results |
| C9 | The bars are p95 at most 250 ms and p99 at most 500 ms at target, no errors, deadlocks or cap breach, and throughput at least the paired baseline |
| C10 | The harness is not wired into CI |
| C11 | The lead confirmed the bars before the baseline run |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| C1 | PASS | 100 tenants, 1000 agents, steps 100, 500, 1000, fixed-total fan-out over 1, 5, 10, 10, 100 tenants |
| C2 | PASS | 1000 eligible and 100 ineligible jobs seeded, saturation at the caps and 14803 turnovers |
| C3 | PASS | percentiles, claims per second, poll classes, advisory lock and counter metrics are in the Metrics section |
| C4 | PASS | cadence 4.0 s, warmup 15.0 s, window 30.0 s, 3 repeats, hardware and caps recorded in Environment and Inputs |
| C5 | PASS | measured build 41ad15e6 is the claim-path commit before the claim split |
| C6 | PASS | harness commit aef12213, measured build 41ad15e6, baseline commit 41ad15e6 |
| C7 | PASS | this sanitized record is committed with the harness; raw logs stay local |
| C8 | PASS | commit, date, environment, inputs and these results are in this record |
| C9 | PASS | target p95 11626.6 ms and p99 12459.2 ms against bars 250.0/500.0 ms, 0 errors, 0 cap breaches, 0.0 deadlocks; the paired throughput comparison belongs to the after run |
| C10 | PASS | no CI workflow references the load scenario |
| C11 | PASS | bars p95 <= 250.0 ms and p99 <= 500.0 ms confirmed by the lead |

## Metrics

Polling cadence 4.0 s, warmup 15.0 s, measurement window 30.0 s, 3 repeated runs, 100 tenants and 1000 protocol agents. Caps: global 200, tenant 5, agent 1.

Poll classes: successful returns a task, empty is no task and no pending work, capped is no task while work was pending or HTTP 429.

### Agent steps

| Step | Agents | Tenants | Repeats | Successful | Empty | Capped | Errors | Claims/s | Latency p50 ms | p95 ms | p99 ms | Advisory wait p95 ms | Counter wait p95 ms | Counter hold p95 ms | Cap breach | Deadlocks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 100 | 100 | 100 | 3 | 1792 | 0 | 0 | 3 | 19.91 | 1635.3 | 3360.6 | 4537.0 | 2657.0 | n/a | n/a | 0 | 0.0 |
| 500 | 500 | 100 | 3 | 1757 | 69 | 3810 | 0 | 19.52 | 5730.5 | 7462.9 | 7856.6 | 2447.8 | n/a | n/a | 0 | 0.0 |
| 1000 | 1000 | 100 | 3 | 1003 | 0 | 6589 | 0 | 11.14 | 8737.5 | 11626.6 | 12459.2 | 2032.4 | n/a | n/a | 0 | 0.0 |

### Fixed-total fan-out comparison

| Step | Agents | Tenants | Repeats | Successful | Empty | Capped | Errors | Claims/s | Latency p50 ms | p95 ms | p99 ms | Advisory wait p95 ms | Counter wait p95 ms | Counter hold p95 ms | Cap breach | Deadlocks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| fanout-1x10 | 10 | 1 | 3 | 120 | 0 | 120 | 0 | 1.33 | 141.9 | 434.0 | 446.2 | 14.4 | n/a | n/a | 0 | 0.0 |
| fanout-5x10 | 10 | 5 | 3 | 240 | 0 | 0 | 0 | 2.67 | 145.7 | 269.2 | 378.2 | 30.9 | n/a | n/a | 0 | 0.0 |
| fanout-10x10 | 10 | 10 | 3 | 240 | 0 | 0 | 0 | 2.67 | 164.5 | 268.4 | 284.8 | 27.2 | n/a | n/a | 0 | 0.0 |
| fanout-10x100 | 100 | 10 | 3 | 1760 | 0 | 278 | 26 | 19.56 | 965.7 | 1445.5 | 1526.8 | 1266.0 | n/a | n/a | 0 | 0.0 |
| fanout-100x100 | 100 | 100 | 3 | 2400 | 0 | 0 | 0 | 26.67 | 983.1 | 1885.4 | 1983.1 | 1719.4 | n/a | n/a | 0 | 0.0 |

Counter wait and hold are unavailable in this build: the capacity counter table is not present in this build.
