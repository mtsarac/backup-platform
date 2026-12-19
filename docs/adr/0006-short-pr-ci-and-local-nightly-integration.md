# 0006: Short pull request CI with local and nightly integration suites

Pull request CI runs only fast checks (frontend lint, typecheck, unit tests and build; backend build, unit, architecture and fast agent tests; E2E static checks; frontend and NuGet dependency advisories; the committed-image guard) so feedback finishes under ten minutes instead of waiting thirty to sixty minutes on containerized integration suites. Developers and agents run affected integration slices locally through `scripts/integration/run-integration.sh` (`--full` for the entire suite) and record the command, pass/fail counts and duration in the pull request's Local integration section. A scheduled nightly workflow (`.github/workflows/nightly.yml`, also manually dispatchable) runs the full CI including all integration tests on `main` and opens or updates a `bug`-labeled GitHub issue when it fails. Releases require both a passing local full integration run and a passing nightly run on the release commit.

## Amendment: guarded-path integration gate on pull requests

Amended by ticket #865 under the v0.5.0 Security foundation spec (#843, decisions D16 and D17). The paragraph above stays the record of the original decision; this section changes one part of it.

Pull requests that touch a guarded path now run their affected integration slices as a pull request gate. The guarded families are persistence, agent, security, shared contracts and providers, and the selector itself. The gate reuses the one authoritative path-to-slice map in `scripts/integration/run-integration.sh`, runs under the same integration lock as local runs, and compares against the exact pull request base with sufficient history. A diff failure or a test failure fails the job. A guarded change that selects no slice fails or runs the full suite instead of passing silently. An unguarded change gets an explicit successful skip on a stable required job.

The full integration suite stays local and nightly. Developers and agents still run it with `scripts/integration/run-integration.sh --full` before a release, and `.github/workflows/nightly.yml` still runs every integration test on `main` and opens or updates the failure issue.

The short pull request CI target stays for unguarded changes. Guarded pull requests may take longer, in proportion to the slices the selector picks.

Consequences:

- The selector is load-bearing for pull request CI as well as local runs, so its path map and self-tests cover every guarded family.
- A guarded pull request cannot merge on the author's word alone: the affected slices are evidence.
- The integration lock serializes CI and local runs on the same machine.
