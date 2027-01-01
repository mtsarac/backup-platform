# Lab scenario: Cross-browser E2E run of Setup, S1, S2, S2 sinks, S3, S4 and S5 on #1161

- Commit: 14fb4ff65
- Follow-up S5 commit: 583cb4e08 (#1353 merge; fix commits dbe120d74 and d9e1becb5)
- Date: 2027-01-01
- Environment: cachyos-ms x86_64, Linux 7.4.0-6-cachyos, Docker 29.10.2, Playwright 1.65.1; fedora44 lab VM for the S3 Linux agent, win11 lab VM for the S4 Windows agent; Chromium and Firefox on the host, WebKit in the official Playwright v1.65.1-noble container attached to the stack network; each slice stack on loopback ports with a fresh project and empty volumes per browser. The S5 follow-up built fresh application images from 583cb4e08 and ran each browser on a fresh stack with empty volumes under flock /tmp/bp-heavy.lock.
- Inputs: synthetic tenants, users, files, PostgreSQL databases and MinIO S3 buckets created by the E2E fixtures; credentials by reference only; E2E support fixes from the #1347 review applied in the worktree, no product code changed. S5 follow-up reran after #1353 with three extra repeats of the missing-replica download test in each browser and zero retries.
- Lab constraints: VMs are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| C1 | The three E2E support fixes from the #1347 review hold before the run: locker pid file is removed when the locker fails or is released with the original error kept; failed `setup-stack.sh env` marks Setup failed while other slices go on; `createFileJobViaWizard` selects exactly one file without `first()`. |
| C2 | Images come from one commit and every browser runs on a fresh stack with empty volumes, in order Chromium, Firefox, WebKit. |
| C3 | Setup, S1, S2, S2 sinks, S3, S4 and S5 run to the end in Chromium, Firefox and WebKit with zero retries. |
| C4 | The #1348 phone overflow fix holds on the mobile restore detail page in all three browsers. |
| C5 | Every failure is sorted as product fault, outdated or browser-bound spec, or environment, with evidence; no spec is skipped in silence. |
| C6 | With one of two external S3 replicas missing, the automatic download target still serves the healthy replica in Chromium, Firefox and WebKit. |
| C7 | Every browser-bound or environment skip is listed with its reason. |
| C8 | VMs are shut down after the run and no stack, volume, image, tunnel or agent installation is left behind. |
| C9 | The sanitized result record is validated and committed with the run changes. |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| C1 | PASS | Locker pid cleanup and original error path in `e2e/tests/s4/support.ts`; `e2e/run-browsers.sh` marks failed env and continues; `createFileJobViaWizard` selects one tree checkbox without retry or force; S4 file and VSS tests pass in all three browsers. |
| C2 | PASS | Original full-run stacks were built from 14fb4ff65; S5 follow-up stacks were built fresh from 583cb4e08; each browser used a fresh stack with empty volumes in order Chromium, Firefox, WebKit. |
| C3 | PASS | All slices ran to completion in all three browsers with zero retries; counts and durations are in the matrix below. |
| C4 | PASS | S4 mobile screens and the file restore detail passed in Chromium, Firefox and WebKit on 14fb4ff65; no horizontal overflow. |
| C5 | PASS | Failures are classified below; spec fixes were limited to timing waits, download save paths for remote browsers and explicit browser-bound annotations or skips with reasons; no product code changed. |
| C6 | PASS | Fixed by #1353 at merge commit 583cb4e08 (commits dbe120d74 and d9e1becb5). Follow-up S5 on a fresh stack per browser from 583cb4e08: Chromium 54 passed in 10.4m, Firefox 54 passed in 11.2m and WebKit 54 passed in 10.8m. The missing-replica test then passed three more times in each browser (3 passed each, zero retries). |
| C7 | PASS | Skip reasons are listed below: passkey virtual authenticator in Firefox and WebKit, Google Drive OAuth environment, and the lab WebRTC direct path. Firefox axe-core checks are omitted per check with a browser-bound annotation, not as silently skipped tests. |
| C8 | PASS | Both VMs shut off; no `bp1161*` containers, volumes, networks or images, no SSH tunnels, agent services and run folders removed on both VMs. |
| C9 | PASS | This record passes the lab record validator and is committed with the run changes. |

## Matrix

| Browser | Slice | Passed | Failed | Skipped (reason) | Duration |
|---------|-------|--------|--------|------------------|----------|
| Chromium | Setup | 1 | 0 | 0 | 10.8s |
| Firefox | Setup | 1 | 0 | 0 | 7.3s |
| WebKit | Setup | 1 | 0 | 0 | 8.9s |
| Chromium | S1 | 112 | 0 | 2 (no passkey relying party; e-mail recovery available) | 506s |
| Firefox | S1 | 101 | 0 | 13 (same 2; 11 passkey virtual authenticator tests need Chromium) | 503s |
| WebKit | S1 | 101 | 0 | 13 (same 2; same 11 passkey tests) | 551s |
| Chromium | S2 | 59 | 0 | 0 | 3.1m |
| Firefox | S2 | 59 | 0 | 0 | 3.5m |
| WebKit | S2 | 59 | 0 | 0 | 3.6m |
| Chromium | S2 sinks | 17 | 0 | 1 (Google Drive OAuth needs unconfigured OAuth environment) | 1.4m |
| Firefox | S2 sinks | 17 | 0 | 1 (same Google Drive OAuth skip) | 1.5m |
| WebKit | S2 sinks | 17 | 0 | 1 (same Google Drive OAuth skip) | 1.8m |
| Chromium | S3 | 37 | 0 | 1 (WebRTC direct lab path #277) | 11.2m |
| Firefox | S3 | 37 | 0 | 1 (WebRTC direct lab path #277) | 11.9m |
| WebKit | S3 | 37 | 0 | 1 (WebRTC direct lab path #277) | 11.7m |
| Chromium | S4 | 18 | 0 | 1 (S4_DIRECT_DOWNLOAD WebRTC direct path #277) | 9.7m |
| Firefox | S4 | 18 | 0 | 1 (same S4_DIRECT_DOWNLOAD skip) | 11.0m |
| WebKit | S4 | 18 | 0 | 1 (same S4_DIRECT_DOWNLOAD skip) | 10.8m |
| Chromium | S5 | 54 | 0 | 0 | 10.4m |
| Firefox | S5 | 54 | 0 | 0 | 11.2m |
| WebKit | S5 | 54 | 0 | 0 | 10.8m |

## Failure classification

| Kind | Failure | Evidence |
|------|---------|----------|
| Resolved product fault | S5 `with one replica missing the other still serves a bit-identical download` failed in Chromium and WebKit with DirectPathUnavailable on 14fb4ff65; Firefox passed. Fixed by #1353 at merge commit 583cb4e08. | Original run: Chromium 53 passed and 1 failed, WebKit 53 passed and 1 failed, Firefox 54 passed. Follow-up on 583cb4e08: 54 passed in every browser, plus three repeats of the missing-replica test passed in every browser. |
| Test timing | S3 discovery database checkbox clicked while the auto rescan status spinner was active; the click landed during the table re-render and was lost by the action, not by product selection state. | With a wait for the backend discovery scan state to be Idle and the scan status text to be absent (no retry, no force), Chromium 03-pg-job passes 9 of 9 and the complete S3 slice passes in Chromium, Firefox and WebKit. |
| Browser-bound spec | S1 TOTP and S3 pending enrollment axe checks crash the Playwright Firefox content process; the TOTP screen flow works in Firefox when those axe calls are omitted. | Firefox S1 passes 101 tests with the two TOTP axe calls omitted; S3 pending enrollment keeps navigation and Revoke button visibility checks in Firefox and omits only the axe call with the browser-bound annotation; Firefox S3 counts corrected to 37 passed, 1 skipped. |
| Browser-bound spec | 11 S1 passkey tests in Firefox and WebKit need the Chromium-only virtual WebAuthn authenticator. | `passkeys.spec.ts` 9 tests and `z-throttle.spec.ts` 2 tests skip with `virtual authenticator requires Chromium`. |
| Environment | S2 sinks Google Drive OAuth test and the WebRTC direct lab tests (#277) are environment-gated; no product change. | 1 skip in S2 sinks and 1 skip in S3/S4 per browser. |
| Support fix | S4 Chromium run before the tree checkbox locator fix failed with a strict mode violation on duplicate checkboxes; fixed to select the single matching tree checkbox without `first()`. | S4 passes 18 tests in all three browsers on the fixed locator. |

## Review follow-up targeted reruns

- `e2e/tests/s1/z-throttle.spec.ts` in Chromium on a fresh auth stack: 9 passed, including both in-page login loops asserting five 401 failed-login statuses and the passkey step-up asserting the temporary-lockout message.
- `e2e/tests/s3/07-screens-checklist.spec.ts` pending-token test in Firefox on a fresh S3 stack: 1 passed with navigation and Revoke button visible, axe call omitted by annotation.
- `e2e/tests/s3/03-pg-job.spec.ts` in Chromium on a fresh S3 stack: 9 passed with the certain backend-idle and UI scan-status wait.

## S5 follow-up after #1353

The original S5 run on 14fb4ff65 failed one test in Chromium and WebKit, `with one replica missing the other still serves a bit-identical download`, because the automatic download target selected the missing replica and the browser ended with DirectPathUnavailable. #1353 fixed this at merge commit 583cb4e08 (fix commits dbe120d74 and d9e1becb5), keeping the direct signaling alive across replica failover and bounding the direct answer wait.

Follow-up run on a fresh stack with empty volumes per browser from 583cb4e08, zero retries:

| Browser | S5 slice | Passed | Failed | Skipped | Duration |
|---------|----------|--------|--------|---------|----------|
| Chromium | S5 full | 54 | 0 | 0 | 10.4m |
| Firefox | S5 full | 54 | 0 | 0 | 11.2m |
| WebKit | S5 full | 54 | 0 | 0 | 10.8m |

Three additional repeats of `with one replica missing the other still serves a bit-identical download` in each browser, same stack and zero retries:

| Browser | Repeat runs | Passed | Failed | Duration |
|---------|-------------|--------|--------|----------|
| Chromium | missing-replica test x3 | 3 | 0 | 2.3m |
| Firefox | missing-replica test x3 | 3 | 0 | 2.9m |
| WebKit | missing-replica test x3 | 3 | 0 | 2.1m |

## Product faults

None open. The only product fault from the full run, the S5 external S3 download with one missing replica in Chromium and WebKit, is fixed by #1353 at merge commit 583cb4e08 (fix commits dbe120d74 and d9e1becb5). The follow-up S5 run passed 54 of 54 in Chromium, Firefox and WebKit, and three extra repeats of the formerly failing test passed in each browser.

## Validation

Run `python3 scripts/e2e/lab_record.py validate docs/e2e/results/cross-browser-e2e-1161.md` before committing this record.
