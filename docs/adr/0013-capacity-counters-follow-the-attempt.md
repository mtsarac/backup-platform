# 0013: Capacity counters follow the attempt

Status: Superseded by ADR 0014 for admission locking and capacity enforcement. The admission and lock-order notes below describe this ticket's intermediate state, not the current code.

## Context

Backup admission is serialized by one global advisory lock, and the claim path counts live attempts with a query each time. Spec D (#844) replaces that lock with a per-tenant lock and row-locked capacity counters. The counters are introduced before admission switches to them, so they must mirror the attempts exactly while the existing admission decision stays unchanged.

An attempt is live for capacity while it holds a lease. A completed, cancelled, failed, paused or expired attempt must not keep a slot, and an attempt that is claimed twice, completed twice or retried must not be counted twice. Expiry is a time condition, so it can happen without any row changing.

## Decision

- `backup_capacity_counters` has one row per scope: `global`, `tenant`, and `agent` (tenant plus agent). `TenantId` and `AgentId` are the empty GUID where the scope does not have them, and a check constraint ties the columns to the scope.
- `backup_capacity_reservations` has one row per held attempt, keyed by `AttemptId`, with its tenant and agent. The row is the idempotency token: a second insert conflicts and a second delete removes nothing. The attempt is the source of truth, and the reservation is the accounted form of one live attempt.
- A trigger on `backup_run_attempts` inserts a reservation when an attempt enters `Leased` or `Running` and deletes it when the attempt leaves those states. A trigger on `backup_capacity_reservations` adds one to the global, tenant and agent counter rows on insert and subtracts one on delete, in that fixed order. Both run in the same transaction as the state change, so a retry, a duplicate completion or a rollback cannot double count.
- Lease expiry is a time condition, so the claim path and the reconciler delete reservations whose attempt lease has expired. That delete is bounded, ordered and uses `FOR UPDATE SKIP LOCKED`, so it never waits on a completion transaction.
- `ReconcileCapacityAsync` runs at startup and every fourth stale-detector tick. It first inserts reservations missing for live attempts and deletes reservations for attempts that are no longer live, in bounded batches. It then takes an exclusive table lock on the counters and rewrites every counter row from the reservations. A concurrent reservation change blocks on the table lock, so its delta is applied after the rewrite and is never lost.
- Admission in this ticket still uses the live attempt query under the global advisory lock. The counters are accounting only until the next ticket switches admission to them.

## Lock order

Every path takes locks in this order, and a path that needs several rows of one kind takes them in a fixed order:

1. Admission advisory lock (the global claim key in this ticket).
2. Agent row, then job row, then tenant row.
3. Attempt row.
4. Reservation row.
5. Capacity counter rows: `global`, then `tenant`, then `agent`.

The lease path follows attempt, reservation, counters. The expiry release and the reconciler take reservation then counters and never wait on an attempt row, so they cannot close a cycle with a lease path. The counter rewrite takes only the counter table lock and reads reservations without locking them.

## Consequences

- A lease that expires without cleanup keeps its slot until the expiry release or the reconciler removes the reservation, which is at most one stale-detector cycle.
- A corrupted counter row or a missing reservation is repaired from the attempts, and the repair cannot lose a concurrent change.
- Admission behavior and its tests do not change in this ticket.
