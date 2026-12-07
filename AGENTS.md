# Backup Platform

Navigation pointers only. Read the linked file instead of guessing.

- Issue tracker: GitHub issues through the `gh` CLI. See `docs/agents/issue-tracker.md`.
- Triage labels: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.
- Domain language and decisions: `GLOSSARY.md` and `docs/adr/`. See `docs/agents/domain.md`.
- Web UI design language: `backup-frontend/DESIGN.md`.
- Review standards: `CODING_STANDARDS.md`.
- Local integration tests: `scripts/integration/run-integration.sh` (affected slices by changed paths; `--full` for the full suite).

## Status

nexus-pi is a prod-like test environment. There is no production.

## Owner decisions

Change happens at the owner's request. Do not decide scope changes, product or security trade-offs, capability removals or anything hard to reverse on your own. Stop and ask the owner with a recommendation. Implementation details inside an approved decision are yours to choose.
