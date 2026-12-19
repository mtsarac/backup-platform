INSERT INTO tenants ("Id", "Name")
VALUES ('11111111-1111-1111-1111-111111111111', 'Upgrade Seeded Tenant');

INSERT INTO audit_events ("Id", "At", "ActorUserId", "ActorKind", "Action", "TargetType", "TargetId", "DetailsJson")
SELECT '22222222-2222-2222-2222-222222222222', now(), "Id", 1, 'tenant.created', 'Tenant',
       '11111111-1111-1111-1111-111111111111', '{}'::jsonb
FROM users
ORDER BY "Id"
LIMIT 1;
