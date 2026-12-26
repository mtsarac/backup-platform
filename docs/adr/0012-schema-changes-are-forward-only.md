# 0012: Schema changes are forward only with an immutable baseline

## Context

The platform stores its data in PostgreSQL and manages the schema with EF Core migrations in `backup-backend/src/core/infrastructure/Persistence/Migrations`. The first migration, `20261226062204_Baseline`, is the single baseline of the current model. The API applies migrations at startup through the EF migration bundle in the container entrypoint, and one API instance runs against the database.

A deployed database therefore moves forward while an operator may still need to return to the previous image. No written policy said how a migration may change, so this record fixes the schema policy for this release. An upgrade from the previous release's schema to the current one must be provable in CI before a release.

## Decision

### Forward only

- A migration runs only in the `Up` direction. The database is never migrated backwards, and a generated `Down` method is not a rollback path.
- An applied migration is never edited. Once a migration has run on any shared database, its operations, SQL and recorded identity stay as they were, including cosmetic edits. EF Core records applied migration ids, so editing history makes databases diverge silently. A mistake is corrected by a new migration.
- The baseline is immutable from v0.5 onward. Owner decision 2026-12-26 (#1224): before v0.5 there is no backward compatibility, so the earlier migration history was squashed into `20261226062204_Baseline`, and test installs from before v0.5 must be installed from scratch. New schema is a new migration after this baseline.
- Changes are additive where possible: a new table, a new index, or a new column that is nullable or has a default.
- A destructive step needs one release of deprecation. Dropping a column or table, renaming one, narrowing a type, or adding a `NOT NULL` column without a default ships only after a release that stopped reading and writing the old shape and marked it deprecated. The destructive migration comes in a later release.
- Data migrations are idempotent and use a bounded batch size. Running one twice has the same result as running it once, and each statement handles a bounded number of rows, repeated until no rows remain, instead of one long transaction over a whole table. They do not depend on application code that changes later.

### Rollback boundary

- The rollback of a release is the previous image, not a schema rollback. The previous image runs against a compatible forward-only schema, which is why changes stay additive during a release window.
- There is no data rollback. Data written, changed or deleted by a migration is not undone by deploying the previous image. Restoring a backup is disaster recovery, not rollback.

### Upload ownership

- New upload ownership schema is additive, with no backfill and no dual write. It adds tables and nullable or defaulted columns that the previous image ignores. Existing rows are not backfilled, and there is no period in which both the old and the new ownership are written.

### Future policy

Expand-and-contract, meaning add the new shape, backfill in batches, dual write, switch reads and then remove the old shape, is the recognized pattern for a future change that needs a backfill or a dual write. It is future policy, not an implementation commitment of this release: this release commits to neither backfill nor dual write, and the upload ownership schema deliberately avoids both.

### Row level security and data migrations

Tenant-owned tables are forced into row level security, and the owning role is subject to it too. The migration connection starts with `-c app.platform_operation=on` (#1224), so migrations see all rows; a statement that runs without that scope sees no rows and changes nothing, so a migration that ignores its row count can report success silently. A tenant-scoped data migration clears the platform scope with `SELECT set_config('app.platform_operation', '', true)` and sets `SELECT set_config('app.tenant_id', '<tenant>', true)`, then checks the number of changed rows against the number it expected. When applying `sql/migrations.sql` directly with `psql` from a release archive, start `psql` with `PGOPTIONS='-c app.platform_operation=on'`.

Stop the API before running a migration: a migration takes table locks, and a concurrent backup or upload completion can hold a lock on the same tables and deadlock with it.

## Consequences

- An upgrade is one way. An operator who returns to the previous image keeps the newer schema and any data the newer version wrote.
- A destructive change takes at least two releases.
- A mistake costs a new migration, never a history rewrite.
- A database whose migration history was edited is not trusted. The fix is a forward migration, or a restore from backup.
