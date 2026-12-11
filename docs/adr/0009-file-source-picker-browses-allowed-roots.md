# 0009: The file source picker browses the agent's allowed roots

The job wizard offers a folder tree picker instead of a typed source reference. The agent lists one directory level at a time under its configured roots; the customer selects several folders and single files in one job, seeing names with type and size, with search and a path breadcrumb. See [#634](https://github.com/mtsarac/backup-platform/issues/634).

Decisions:

- The named `FileSources` configuration stays internal: it carries per-root snapshot settings the picker does not replace. The customer never sees or types a reference name. A job stores the root reference plus root-relative paths, so backup and restore execution is unchanged.
- Absolute paths never travel to the server or the customer. Roots are shown by folder name; selections are confined relative paths. Path traversal is rejected on the server and again on the agent, which stays the security boundary: nothing outside a configured root is listed or backed up, and a symbolic link or reparse point is shown but never entered.
- Listing is lazy, one level per request, through a polling task on the agent's existing outbound channel, capped per directory. Opening a folder must feel fast: the listing round trip is measured, and if a level takes more than about 2 seconds a fast poll while a picker session is open or a short cache is added.
- An invalid `FileSources` entry never crashes the agent. It is logged and skipped at startup while valid sources and database backups keep running.

Delivery steps: (1) agent folder listing with allowed-root enforcement and invalid-config tolerance, (2) backend task, claim and server-side path validation, (3) wizard picker UI and operator docs.
