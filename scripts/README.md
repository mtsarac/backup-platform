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

The release changelog is generated from conventional commit subjects:

```bash
python3 .github/scripts/generate-changelog.py --from "$(git describe --tags --abbrev=0)" --to main --write CHANGELOG.md
```

## Credentials

Local connection values live in the private, git-ignored `docs/test-cred.yaml` (override with `BP_CREDENTIAL_FILE`). Source `scripts/lib/common.sh` and call `load_local_env` to load them at runtime. Never hardcode, print or commit secrets.

## `/tmp` policy

`/tmp` is only for disposable runtime output: runtime files, staging, generated artifacts, temporary credentials and disposable container data. A script needed more than once belongs in `scripts/`.
