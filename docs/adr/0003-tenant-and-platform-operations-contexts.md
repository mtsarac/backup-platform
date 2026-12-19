# 0003: Tenant requests use a filtered context, platform work a separate unfiltered one

Tenant isolation was carried by hand-written `TenantId ==` predicates in every store while the filtered tenant context sat unused. Tenant data is now reached through `PlatformDbContext` bound to the request's `ITenantContext` (global query filters plus a write guard), and platform-wide work (workers, agent identity and leases, authentication, platform administration) through `PlatformOperationsDbContext`, a distinct unfiltered type. We chose application-level isolation over PostgreSQL row-level security: the boundary stays in code review and architecture tests, and an architecture test pins the files that may name the unfiltered type, so using it from tenant code is a visible, reviewed exception. Stores that served both kinds of caller were split into a tenant store and a `*PlatformStore`; tenant operations that must write platform-owned rows (audit, notifications, storage connections, discovery inventory) do so through the platform-operations companion of their own transaction, so the write guard is never relaxed. Addresses the tenant isolation finding in the platform audit.

## Amendment: row level security as a second isolation layer

Amended by ticket #867 under the v0.5.3 Hardening spec (#844, decision D-01). The paragraph above stays the record of the original decision; this section adds a second layer and does not replace the first.

The first layer is unchanged: tenant requests reach tenant data through `PlatformDbContext` bound to the request's `ITenantContext`, with its global query filters and write guard, and the architecture test pins the files that may name `PlatformOperationsDbContext`. PostgreSQL row level security becomes the second layer over an explicit inventory of tenant-owned tables. Each tenant-owned table is enabled and forced into row level security under one shared policy convention over the tenant-owned model, so a new tenant-owned entity cannot be added without the policy.

Migrations run as the owning role: it owns the schema, applies the migrations and manages the policies. The API runs as a restricted role that is subject to those policies and cannot bypass them. Startup checks the configured role and refuses to start when it could bypass row level security, so a misconfigured deployment fails loudly instead of silently losing the second layer. A platform operation crosses tenants only through an explicit bypass that is set locally in the platform operations context and pinned by the architecture test, so the bypass is a reviewed exception like the unfiltered context itself.

The tenant setting is application-controlled, and that bounds the claim: the second layer protects against a store or query that omits a tenant predicate in a trusted execution path, not against arbitrary SQL executed by the application itself. Code that can issue arbitrary SQL can also change the setting, so this is defense in depth for application code that follows the tenant context, not a sandbox against a compromised application.

Consequences:

- Tenant isolation no longer depends on the application remembering every predicate, but it still depends on the API role being unable to bypass row level security, which is why startup checks it.
- The existing filtered context, write guard and architecture pins stay in place; the two layers are independent and one is not traded for the other.
- A pooled connection must not carry a tenant setting into another request, because a stale setting would defeat the layer.
