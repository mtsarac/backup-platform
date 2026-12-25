# Code Quality Rules

Version 3.1 · December 2026

Simple rules for clean, maintainable, modular code. They apply to any language, framework, project size, frontend or backend.

## How to read this file

- **Must** rules are required (security, data integrity, honesty about what was done). They are marked **Must:**.
- Every other rule is a strong default. Break one only with a good reason, and write the reason down (in the PR, a comment or the exceptions table at the end). **Must** rules can't be overridden by project exceptions.
- Apply a rule only where it is relevant to the project (a CLI has no UI accessibility or HTTP health check). Never add infrastructure, abstractions or features just to satisfy a rule.
- When rules pull in different directions: **correct and safe first, then clear, then consistent with the existing code, then fast.**
- Rules describe goals, not tools. Use whatever your language and platform offer to meet them.
- Suggested layout: keep this file universal. Put project-specific architecture, stack and decisions in `ARCHITECTURE.md`, and AI instructions plus the project's actual commands (format, lint, test, run) in `AGENTS.md` / `CLAUDE.md`, pointing to this file.

## Principles

1. **Write for the reader.** Code is read far more often than it is written.
2. **Keep it simple.** Solve today's problem. Don't build for needs you don't have yet.
3. **Small pieces with one clear responsibility.** Easy to understand, test and replace.
4. **No surprises.** Clear control flow, visible side effects, explicit dependencies.
5. **Single source of truth.** Each business rule and each piece of authoritative state has one clear owner.
6. **Make invalid states hard to represent.** Use types, constraints and invariants to keep bad data out.
7. **Prefer composition over inheritance.** Combine small focused pieces instead of building deep hierarchies.
8. **Leave it a little better** than you found it, within the scope of your change.

## 1. Naming

- Names say what something is or does, without reading its body.
- Functions are verbs (`sendInvoice`), values and types are nouns (`invoice`, `pendingOrders`).
- Booleans read as yes/no questions: `isActive`, `hasAccess`, `canRetry`.
- Put units in the name when the type doesn't carry them: `timeoutSeconds`, `sizeBytes`.
- No cryptic abbreviations. Use one word per concept across the project.
- Avoid vague names like `data`, `info`, `helper`, `utils`, `temp`.
- Follow the language's own naming conventions, idioms and established terms.

## 2. Functions

- A function has one cohesive responsibility. Split it when that makes it clearer, easier to test or reusable; don't fragment related steps just to make functions shorter.
- Length is a signal, not a rule. Long, deeply nested or hard-to-name functions deserve a second look.
- Long parameter lists are a smell. Group parameters that belong together; don't invent wrapper objects for unrelated ones.
- Avoid a boolean argument that switches between two different behaviors (`save(user, true)`). A clearly named option is fine.
- Return early instead of nesting conditions deeply.
- A function that looks like a read (`get`, `is`, `find`) doesn't change anything.
- Give magic numbers and strings a name.
- Delete dead code and commented-out code. Version control remembers it.

```text
// Hard to follow
function handle(order, flag):
    if order:
        if order.items:
            if flag or order.owner == user:
                ...

// Easier
function confirmOrder(order, user):
    if order is missing: return error("order not found")
    if order.items is empty: return error("order is empty")
    if not user.canConfirm(order): return error("not allowed")
    order.confirm()
    save(order)
```

## 3. Structure and modules

- Group code by feature (`orders/`, `billing/`, `auth/`), not only by file type.
- Keep business logic separate from the outside world (database, network, files, UI, clock). It should be testable without them.
- Pass dependencies in explicitly; avoid hidden globals and singletons that code reaches for on its own.
- Each module exposes as little as possible.
- No circular dependencies between modules.
- Things that change together live together.
- Prefer direct, idiomatic solutions over extra abstraction, indirection or layers. Don't abstract too early: copying something twice is fine; abstract when the pattern is clear (usually the third time).
- No "misc" folders that collect unrelated code.

## 4. Types and data

- Use specific types (for IDs, money, states and the like) when they prevent invalid states, ambiguity or mix-ups. Skip wrappers that add no real safety.
- Prefer enums or tagged variants over loose strings and combinations of booleans.
- Handle "missing" explicitly. Decide whether a value can be null/empty and make that visible in the type or the contract.
- Convert explicitly. Avoid unchecked casts and "trust me" escapes from the type system (`any`, forced unwraps, unchecked casts) unless there is no alternative, and then explain why.
- Prefer values that don't change; change state only where that is the point.
- **Must:** Never use floating point for money.
- Store moments in time (timestamps) in UTC. Store calendar dates (birthdays, due dates) as dates, and local schedules ("every day at 09:00 in Istanbul") with their time zone.

## 5. Errors

- **Must:** Never hide an error. Every catch either fixes the situation, adds context and passes it on, or reports it clearly.
- Fail fast and loudly on bugs and bad configuration, ideally at startup.
- Error messages say what failed, for which item, and what to do next. No secrets in them.
- Each entry point (API, CLI, job, UI) handles unexpected errors in one place and returns a consistent, useful response.
- Anything that can hang (network calls, external processes, locks, slow I/O) has a timeout or cancellation, where the platform supports it.
- Retry only temporary failures, with growing delays, a limit, and only when repeating the action is safe.
- In a loop or scheduled job, one failed run must not stop the next one.
- Always release resources (files, connections, locks), even when an error happens.

```text
// Bad: the error disappears and the job silently stops
try: next = computeNextRun()
catch: return null

// Good: retry temporary failures a limited number of times, then give up loudly
for attempt in 1..maxAttempts:
    try:
        return computeNextRun()
    catch TemporaryError as e:
        if attempt == maxAttempts:
            throw e with context "could not compute next run"
        log.warn("next run failed, retrying", attempt=attempt, error=e)
        wait(baseDelay * 2^(attempt - 1) + smallRandomJitter())
```

## 6. Concurrency and async work

- Avoid shared mutable state between concurrent tasks. If you must share it, protect it and keep the protected section small.
- Think about races: two requests, two tabs, two workers doing the same thing at the same time. Guard with constraints, locks or atomic operations.
- Limit concurrency. Don't start an unbounded number of tasks, requests or threads.
- Every background task has an owner, a way to be cancelled, and a place where its errors are reported. No fire-and-forget without error handling.
- Don't block while waiting in code that is supposed to be asynchronous.
- Don't let a slow, stale async result overwrite newer state (for example an old search response arriving after a newer one).

## 7. APIs and contracts

- The contract between parts of the system (frontend and backend, services, public library APIs) is written down in a machine-readable form where possible (schema or typed definitions), and kept as the single source of truth.
- Requests and responses have a defined shape; validate both sides of the boundary that you don't fully control.
- Errors use one consistent format across the API, with a stable code the caller can act on and a readable message.
- **Must:** Don't break things others depend on (fields, endpoints, CLI options, config names, events) without warning. Add new things, deprecate old ones, remove them later. Until the first customer installation this does not apply: no compatibility or migration code (owner decision 2026-12-13, recorded in #845).
- Operations that may be retried (payments, submissions, webhooks) are idempotent.
- Lists are paginated; inputs have size limits.

## 8. Frontend and UI

- **Must:** Accessible by default: semantic elements, keyboard navigation, visible focus, labels for inputs, text alternatives for images, sufficient contrast.
- Works on different screen sizes and input methods.
- Every view that loads data handles loading, empty and error states, not only the happy path.
- Prevent double submissions and out-of-order responses (disable while sending, ignore outdated results).
- Components have one clear responsibility. Separate presentation from data fetching and business rules where it helps.
- Keep state as local as possible and in one place; derive what you can instead of storing copies that can go out of sync.
- Avoid unnecessary re-renders and heavy work on every interaction; measure before optimizing.
- Never trust the client: everything the UI checks, the server checks again.
- User-facing text is clear, consistent and ready for translation if the product needs it.

## 9. Persistence

- **Must:** Writes that must succeed together happen together (transaction or equivalent).
- **Must:** Protect data integrity in the database too: required fields, unique keys, references between records, valid values.
- Index for the queries you actually run.
- Schema changes are versioned, committed with the code, and safe to run while the old version is still live.
- Handle concurrent updates to the same record (for example with version checks) when lost updates would matter.
- Don't load unbounded data and avoid one query per item in a loop.
- If data is backed up, test the restore. A backup that has never been restored doesn't count.

## 10. Testing

- New behavior comes with tests. A bug fix starts with a test that reproduces the bug.
- Test what the code does, not how it does it. Tests should survive a refactor.
- Mostly fast unit tests, some tests against real dependencies (like a real database), a few end-to-end tests for the most important flows.
- Tests are reliable: no real clock, no random sleeps, no internet, no dependence on test order.
- Test names describe the behavior: `returns_not_found_when_order_is_missing`.
- Test the unhappy paths too: empty, missing, too large, not allowed, timeout, concurrent.
- Treat flaky tests as bugs and fix the root cause; don't rerun until green.
- **Must:** Never remove or weaken meaningful tests to make CI pass.
- Coverage numbers are a hint, not a goal.

## 11. Dependencies

- Add a library only when it saves real work. Check that it is maintained, its license fits, and it is not much bigger than the problem.
- Commit the lock file so builds are repeatable.
- Update dependencies regularly; CI must pass after each update.
- Remove what you no longer use.
- Use the same tool and runtime versions locally, in CI and in production.

## 12. Security and secrets

- **Must:** Treat all outside input as untrusted. Validate and normalize it at every trust boundary (user input, other services, files, webhooks), and enforce business rules wherever state changes.
- **Must:** Never build SQL, shell commands, file paths or HTML by gluing strings with user input. Use parameters and safe APIs.
- **Must:** Deny access by default. Protected resources require proper authentication (user login, API key, service identity) and authorization. Check permissions on the trusted server side, for each item, not just each page.
- **Must:** Hash passwords with a slow, standard algorithm. Never write your own crypto.
- **Must:** Secrets never go into the repo, logs, error messages or frontend code. Commit a `.env.example`, never `.env`.
- **Must:** If a secret leaks, change it right away. Deleting the commit is not enough.
- Give every user, token, service and container only the access it needs.
- Keep secure defaults on (HTTPS, safe cookies, CSRF protection, limited CORS), also in development modes.
- Let CI check dependencies and secrets for known problems.
- Keep an audit trail of sensitive actions (permission changes, deletions, data exports) where the system has them.

## 13. Configuration

- Settings come from environment variables or config files, not from code.
- Prefer one build that runs everywhere with different configuration. Where the platform can't do that (some frontend or mobile builds), keep builds reproducible and keep secrets out of them.
- Check configuration at startup and stop with a clear message if something is missing or wrong.
- Every setting has a safe default (or is clearly required) and is documented.

## 14. Running in production

- Log in a structured way (key/value), with clear messages and honest levels: error = someone must act, warn = handled but unusual, info = important events, debug = development detail.
- Log an error once, where it is handled. **Must:** never log passwords, tokens or personal data.
- Carry a request or correlation ID through logs and calls so one action can be followed end to end.
- A running service has a health check and basic numbers: requests, errors, response time.
- Shut down gracefully: stop taking new work, finish or hand back what is running, close connections.
- Set limits: memory, connections, request size, rate limits on expensive or sensitive endpoints.
- When a dependency fails, degrade in a controlled way (clear error, fallback, retry later) instead of failing everything or hanging.
- Deploy safely: changes can be rolled back, and database changes don't break the running version.

## 15. Documentation

- The README says what the project is, how to run it, test it and configure it, in a few minutes of reading.
- No comments in code (owner decision 2026-12-01, enforced by scripts/ci/check-no-comments.py); names and tests carry the meaning.
- Write down important decisions and their reasons in a short note in the repo.
- Note user-visible and breaking changes in a changelog or release notes.
- Every `TODO` has an issue link or an owner. Public repos have a `LICENSE` file.

## 16. Git and pull requests

- One change, one purpose. Keep it small enough to review in one sitting. Keep refactors separate from behavior changes.
- Commit messages: short summary in the imperative (`fix: handle empty cart`), then why if it isn't obvious.
- The main branch always builds and passes tests. In shared projects, changes go through pull requests and CI; solo projects may push directly but still keep main green.
- **Must:** Never commit secrets or local settings. Don't commit build output unless the project needs it (for example published artifacts or required generated code), and mark generated files as generated.
- A PR description says what changed, why, how it was tested and what could go wrong.
- Tag releases with version numbers (`v1.4.0`).

## 17. Tools and automation

- Use the standard formatter for the language and run it automatically. Don't argue about style in reviews.
- Run a linter. Fix warnings instead of silencing them; if you must silence one, say why.
- CI runs the checks the project has (format, lint, type check, build, tests) on every change. Merge only when it is green.

## 18. Performance

- Measure before optimizing.
- But avoid the obvious traps from the start: queries in loops, unbounded lists, loading everything into memory, blocking calls where waiting is costly, large frontend bundles.

## 19. For AI coding assistants

If you are an AI assistant working in this repository:

1. Read this file, the project's `AGENTS.md`/`ARCHITECTURE.md` if present, and the surrounding code first. Follow the project's existing style.
2. Make the smallest change that solves the task. No unrelated refactors, reformatting, abstractions or wrapper layers, and don't fix unrelated issues without approval; mention them instead.
3. Never overwrite or revert changes you didn't make, unless asked.
4. Preserve existing public contracts (APIs, CLI options, config, file formats) unless asked to change them.
5. Don't add or upgrade dependencies without asking.
6. Fix root causes instead of hiding symptoms. Never disable or weaken tests, lint rules or checks to make something pass.
7. Never invent APIs, files, commands or results. Check the documentation for the version in use.
8. Never put secrets or real credentials in code, tests or commits.
9. Never perform destructive or irreversible operations outside the requested scope (deleting data or files, force pushes, dropping tables, rewriting history) without explicit approval.
10. Run the checks this project has before saying "done". Report what you ran and the result; if a check couldn't run, say why. Separate failures that existed before your change from failures your change introduced.
11. Report your assumptions, limitations and anything you couldn't verify.
12. If a requirement is unclear in a way that changes behavior, ask.
13. Don't add AI attribution (co-author lines, "generated by") to commits, PRs or files unless the project asks for it.

## Checklist

Use it for self-review and code review. Copy it into your PR template if you like.

- [ ] Names are clear; functions have one clear responsibility
- [ ] No dead code, commented-out code or magic values
- [ ] Business logic is separate from I/O; dependencies are explicit; no circular dependencies
- [ ] Types express meaning; nulls and conversions are handled explicitly
- [ ] Untrusted input is validated at trust boundaries; access denied by default, permissions checked on the server
- [ ] No hidden errors; timeouts where things can hang; retries are limited and safe
- [ ] No races on shared state; stale async results can't overwrite newer state; background work has an owner
- [ ] API changes are backward compatible; errors have a consistent format
- [ ] UI is accessible and handles loading, empty and error states
- [ ] Data integrity is enforced; no unbounded queries or queries in loops
- [ ] No secrets in code, logs or commits; config checked at startup
- [ ] Tests cover new behavior and unhappy paths, and are reliable; no tests removed to pass CI
- [ ] Logs are useful and contain no sensitive data
- [ ] README, changelog and docs updated where needed
- [ ] Change is small, has one purpose and a clear description
- [ ] The project's checks pass in CI

## Project exceptions

List deliberate exceptions to these rules here, with the reason. **Must** rules can't be listed here. Everything not listed applies as written.

| Rule | Exception | Reason |
|------|-----------|--------|
|      |           |        |
