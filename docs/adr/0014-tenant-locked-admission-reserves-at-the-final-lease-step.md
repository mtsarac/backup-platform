# 0014: Tenant-locked admission reserves capacity at the final lease step

## Context

ADR 0013 introduced capacity counters but kept the old admission decision: one global advisory lock and a live attempt query. Spec D (#844, ticket #879) replaces that lock with a tenant-scoped one and makes the counter rows the admission decision, so claims of different tenants stop serializing.

## Decision

- The claim path takes `pg_advisory_xact_lock` on a key derived from the tenant id, not the fixed platform key. The lock still covers the agent-held attempt expiry writes of that tenant, and the agent row lock and the job/run coordination behind it are unchanged.
- Restore exclusion, eligibility, capability, destination, upload-limit and quota-bound checks run before any capacity counter row is locked.
- Admission is the last step of the claim transaction. It locks the counter rows in the fixed order global, tenant, agent, compares each `Held` with its limit, and only then claims the attempt. The attempt trigger inserts the reservation and updates the same locked counter rows, and the transaction commits immediately after.
- Expired reservations are released inside the claim transaction before admission, bounded and with `FOR UPDATE SKIP LOCKED`, so a lease-expired attempt that has not been terminally cleaned up frees its slot.
- The live-attempt count under the global advisory lock is removed; no caller remains.

## Lock order

1. Tenant claim advisory lock.
2. Agent row, then job row.
3. Attempt row.
4. Reservation row.
5. Capacity counter rows: `global`, then `tenant`, then `agent`.

Admission holds the counter rows only for the final attempt transition. A slower check or a candidate evaluation never holds them, so contention between tenants is limited to that short step.

## Consequences

- Claims of different tenants evaluate candidates concurrently; claims of one tenant still serialize on its advisory lock, which keeps its tenant and agent counter checks race-free.
- The global counter row is the one point shared by every tenant's admission, so it bounds admission concurrency by the length of the final lease transition.
- A counter corrupted above the real attempt count denies claims until the reconciler repairs it at startup or on the periodic path.
