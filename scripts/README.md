# Local Development and Test Scripts

> 🔗 **Subsystem Hub**: [Root README](../README.md) · [Backend Guide](../backup-backend/README.md) · [Frontend Guide](../backup-frontend/README.md) · [Domain Glossary](../GLOSSARY.md) · [Architecture Decisions](../docs/adr/)

Reusable local and test automation lives under `scripts/`. Lab and test environment details are in [`e2e/README.md`](../e2e/README.md); product and deployment details are in [`backup-backend/README.md`](../backup-backend/README.md) and [`DISASTER_RECOVERY.md`](../DISASTER_RECOVERY.md).

| Directory | Contents |
|---|---|
| `scripts/dev/` | Persistent local development stack |
| `scripts/integration/` | Integration and smoke runners |
| `scripts/frontend/` | Frontend smoke environments and fixtures |
| `scripts/e2e/` | Python API/CLI lab harness |
| `scripts/windows/` | Windows VM helpers |
| `scripts/bpe-reference/` | BPE reference implementation and test vectors |

## Common commands

```bash
# Persistent dev stack
scripts/dev/start.sh [--no-build] [--no-agent]
scripts/dev/status.sh
scripts/dev/stop.sh

# Integration tests (affected slices by changed paths; --full for everything)
scripts/integration/run-integration.sh
scripts/integration/run-integration.sh --full
# A full run splits the tests by measured class time into parts and reports the peak memory of each; --part N/TOTAL runs one matrix part, and CI and Nightly use six parts on separate runners

# Upgrade a disposable database from the pinned previous release
scripts/integration/run-upgrade-from-release.sh

# Playwright browser tests on all browsers, or a selection
bash e2e/run-browsers.sh
bash e2e/run-browsers.sh chromium firefox

# Playwright UI stack and suite
bash e2e/up.sh
cd e2e && bun run test

# Frontend browser smoke environment
scripts/frontend/browser-smoke-env.sh [--no-build]

# Windows VM helpers
scripts/windows/ssh-vm.sh -- echo hello
scripts/windows/run-powershell.sh --command '$PSVersionTable.PSVersion'
scripts/windows/check-vm.sh
scripts/windows/copy-to-vm.sh local-file 'C:\Temp\remote-file'

# Script contract self-check (no builds or database tests)
python3 scripts/integration/test-script-contracts.py
```

## Entry scripts

One proven command per entry script. Status comes from the #602 audit, which ran each script or flow for real and recorded the result on that issue: Proven means the command completed successfully against a disposable stack, Partial means it ran but did not complete, Not proven means only syntax or contract checks ran. A contract test in `scripts/integration/test-script-contracts.py` fails when an entry script is missing from this table.

| Script | Command | Status |
|---|---|---|
| `scripts/dev/start.sh` | `scripts/dev/start.sh` | Proven: the #709 bandwidth run used this dev stack end to end |
| `scripts/dev/status.sh` | `scripts/dev/status.sh` | Proven |
| `scripts/dev/stop.sh` | `scripts/dev/stop.sh` | Proven |
| `scripts/dev/agent.sh` | `scripts/dev/agent.sh <tenant-agent>` | Not proven end to end |
| `scripts/integration/run-integration.sh` | `scripts/integration/run-integration.sh [--full]` | Proven; fails fast when `pg_dump` or `pg_restore` is missing or older than PostgreSQL 18 |
| `scripts/integration/run-upgrade-from-release.sh` | `scripts/integration/run-upgrade-from-release.sh` | Proven: upgrades a disposable database from the pinned previous release |
| `scripts/integration/run-backend-tests.sh` | `scripts/integration/run-backend-tests.sh --help` | Contract tested |
| `scripts/integration/run-download-tests.sh` | `scripts/integration/run-download-tests.sh` | Not proven end to end |
| `scripts/integration/run-frozen-tests.sh` | `scripts/integration/run-frozen-tests.sh` | Not proven end to end |
| `scripts/integration/run-full-acceptance.sh` | `scripts/integration/run-full-acceptance.sh` | Not proven end to end |
| `scripts/integration/run-mssql-tests.sh` | `scripts/integration/run-mssql-tests.sh` | Not proven end to end |
| `scripts/integration/run-postgres-tests.sh` | `scripts/integration/run-postgres-tests.sh` | Not proven end to end |
| `scripts/integration/run-sftp-smoke.sh` | `bash scripts/integration/run-sftp-smoke.sh --provider-only` | Partial: provider-only proven; the full run timed out in the download verify step |
| `scripts/integration/run-storage-connections-smoke.sh` | `bash scripts/integration/run-storage-connections-smoke.sh` | Proven |
| `scripts/integration/enroll-agent.sh` | `bash scripts/integration/enroll-agent.sh` | Not proven end to end |
| `scripts/frontend/browser-smoke-env.sh` | `scripts/frontend/browser-smoke-env.sh` | Proven for startup (reaches SMOKE_READY) |
| `scripts/frontend/run-download-smoke.sh` | `bash scripts/frontend/run-download-smoke.sh` | Partial: Central flow proven; the Windows part needs the private credential file |
| `scripts/frontend/run-r1-smoke.sh` | `bash scripts/frontend/run-r1-smoke.sh --acceptance-only` | Partial: 23 PASS records, the final crash-outage phase failed in the audit |
| `scripts/frontend/run-restore-smoke.sh` | `bash scripts/frontend/run-restore-smoke.sh` | Proven |
| `scripts/database/with-disposable-databases.sh` | `scripts/database/with-disposable-databases.sh -- scripts/database/check-databases.sh` | Proven |
| `scripts/database/check-databases.sh` | `scripts/database/with-disposable-databases.sh -- scripts/database/check-databases.sh` | Proven |
| `scripts/database/test-mssql.sh` | `scripts/database/test-mssql.sh` | Not proven end to end |
| `scripts/database/test-postgres.sh` | `scripts/database/test-postgres.sh` | Not proven end to end |
| `scripts/windows/check-vm.sh` | `scripts/windows/check-vm.sh` | Proven |
| `scripts/windows/copy-to-vm.sh` | `scripts/windows/copy-to-vm.sh local-file 'C:\Temp\remote-file'` | Proven |
| `scripts/windows/ssh-vm.sh` | `scripts/windows/ssh-vm.sh -- echo hello` | Proven |
| `scripts/windows/run-powershell.sh` | `scripts/windows/run-powershell.sh --command '$PSVersionTable.PSVersion'` | Proven |
| `scripts/windows/test-agent-service.sh` | `scripts/windows/test-agent-service.sh status` | Proven |
| `scripts/windows/dev-windows-agent.sh` | `scripts/windows/dev-windows-agent.sh` | Not proven end to end |
| `scripts/windows/run-a1-acceptance.sh` | `bash scripts/windows/run-a1-acceptance.sh` | Not proven: needs the private credential file and a long interactive session |
| `scripts/windows/run-a1-acceptance-drive.sh` | `bash scripts/windows/run-a1-acceptance-drive.sh` | Not proven: needs the private credential file and a long interactive session |
| `scripts/windows/run-bandwidth-acceptance-drive.sh` | `bash scripts/windows/run-bandwidth-acceptance-drive.sh` | Proven in #709: all 8 records PASS against the dev stack and Windows VM |
| `scripts/windows/run-windows-tests-interactive.sh` | `bash scripts/windows/run-windows-tests-interactive.sh` | Not proven: interactive console session |
| `scripts/ci/check-no-images.sh` | `scripts/ci/check-no-images.sh` | Proven by its CI self-test `scripts/ci/check-no-images.test.sh` |
| `backup-frontend/scripts/nginx-smoke.sh` | `bash backup-frontend/scripts/nginx-smoke.sh` | Proven |

Library files under `scripts/lib/` and module files under `scripts/e2e/` are not entry scripts; they run through the runners above. The e2e lab harness unit tests pass (`scripts/e2e/test_*.py`); full lab harness runs are not proven and predate the current two-role model.

### agent-update.py

A refused upload can look like a `ConnectionResetError` because the API rejects before reading the body; check the version, key id and signature first.

The release changelog is generated from conventional commit subjects:

```bash
python3 .github/scripts/generate-changelog.py --from "$(git describe --tags --abbrev=0)" --to main --write CHANGELOG.md
```

## Cutting a release

1. Rehearse the commit first: enable the Release workflow, run it on `main` with `publish: false`, disable it again, and enable it for the cut.
2. Run `Cut release` on `main` (Actions, Run workflow). It pushes `release/vX.Y.Z` and prints the pull request link in the run summary.
3. Open the link and create the pull request; the title and body are filled in.
4. Merge it when all checks are green.
5. Watch `Finish release` on the merged commit: it runs Nightly, tags the merged commit, publishes the Release and verifies its assets.
After v0.5 is published, set `PREVIOUS_RELEASE_VERSION` and `PREVIOUS_RELEASE_COMMIT` in `scripts/integration/previous-release.env` to that release so the Release upgrade check resumes; it compares the schema of a fresh and an upgraded database.

## Credentials

Local connection values live in the private, git-ignored `docs/test-cred.yaml` (override with `BP_CREDENTIAL_FILE`). Source `scripts/lib/common.sh` and call `load_local_env` to load them at runtime. Never hardcode, print or commit secrets.

## `/tmp` policy

`/tmp` is only for disposable runtime output: runtime files, staging, generated artifacts, temporary credentials and disposable container data. A script needed more than once belongs in `scripts/`.
