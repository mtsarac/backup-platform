# Coding standards

Judgement-call rules for review. Mechanical rules live in lint and tests.

## All code

- No code comments except tooling directives (oxlint, TypeScript, Vitest, biome, istanbul or c8, `#__PURE__`, `// <`). Make the code say it.
- No em dash in a string, template text, JSX text or identifier. Use a hyphen, a comma or a new sentence.

## Frontend

- Follow `backup-frontend/DESIGN.md`. Build pages from the shared patterns; do not hand-roll a second version of a pattern.
- Color carries status only. No decorative color.
- Mobile is view-only: status, recent backups and errors. Do not add mutating actions to mobile layouts.
- Every page change ships with a page test and an axe accessibility check.

## Backend

- Tenant data is reached only through the tenant-bound context. Platform-wide work uses the platform operations context. Follow the tenant data and platform operation rules in `GLOSSARY.md` and `docs/adr/0003-tenant-and-platform-operations-contexts.md`.
- Using the unfiltered platform operations context from tenant code is a reviewed exception, never a convenience.
