using BackupPlatform.Application.Backups;
using System.Data.Common;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Infrastructure.Backups;
using Microsoft.EntityFrameworkCore.Diagnostics;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;
using Npgsql;
using Xunit.Abstractions;
using static BackupPlatform.IntegrationTests.BackupStoreHarness;

namespace BackupPlatform.IntegrationTests;

public sealed class TenantIsolationPolicyIntegrationTests(PostgreSqlFixture fixture, ITestOutputHelper output) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = BackupStoreHarness.T0;
    private readonly BackupStoreHarness _kit = new(fixture);

    [Fact]
    public async Task WorkflowTablesDenyEveryForeignOperation()
    {
        var (a, b) = await SeedWorkflowTenantsAsync();
        foreach (var table in new[] { "backup_jobs", "backup_runs", "backup_artifacts", "restore_operations", "storage_connections" })
            await AssertTableIsolationAsync(table, "TenantId", a.TenantId.Value, b.TenantId.Value);
        await ProveExposureWithoutPolicyAsync("backup_runs");
    }

    [Fact]
    public async Task AUserScopeReachesOnlyOwnMembershipsAndTheirTenants()
    {
        var tenantA = await _kit.AddTenantAsync();
        var tenantB = await _kit.AddTenantAsync();
        var member = UserId.New();
        var other = UserId.New();
        await using (var database = fixture.CreatePlatformContext())
        {
            database.Users.Add(new User(member, "RLS member"));
            database.Users.Add(new User(other, "RLS other"));
            database.TenantMemberships.Add(new TenantMembership(tenantA, member));
            database.TenantMemberships.Add(new TenantMembership(tenantA, other));
            database.TenantMemberships.Add(new TenantMembership(tenantB, other));
            await database.SaveChangesAsync();
        }
        await using var connection = await OpenRuntimeAsync();

        Assert.Equal([tenantA.Value.ToString("D")], await UserRowsAsync(connection, member.Value, "SELECT \"TenantId\"::text FROM public.\"tenant_memberships\" ORDER BY 1"));
        Assert.Equal([tenantA.Value.ToString("D")], await UserRowsAsync(connection, member.Value, "SELECT \"Id\"::text FROM public.\"tenants\" ORDER BY 1"));
        Assert.Equal(new[] { tenantA.Value.ToString("D"), tenantB.Value.ToString("D") }.Order(StringComparer.Ordinal), await UserRowsAsync(connection, other.Value, "SELECT \"TenantId\"::text FROM public.\"tenant_memberships\" ORDER BY 1"));
        Assert.Empty(await UserRowsAsync(connection, null, "SELECT \"TenantId\"::text FROM public.\"tenant_memberships\""));
        Assert.Empty(await UserRowsAsync(connection, Guid.Empty, "SELECT \"TenantId\"::text FROM public.\"tenant_memberships\""));
        Assert.Equal(1, await CountAsync(connection, tenantA.Value, false, "SELECT count(*) FROM public.\"tenants\""));
        Assert.Equal(0, await CountAsync(connection, tenantB.Value, false, $"SELECT count(*) FROM public.\"tenants\" WHERE \"Id\" = '{tenantA.Value}'"));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await UserDeniedAsync(connection, member.Value, $"INSERT INTO public.\"tenant_memberships\" (\"TenantId\", \"UserId\") VALUES ('{tenantB.Value}', '{member.Value}')")).SqlState);
        Assert.Equal(0, await UserExecuteAsync(connection, member.Value, $"UPDATE public.\"tenant_memberships\" SET \"UserId\" = \"UserId\" WHERE \"TenantId\" = '{tenantA.Value}'"));
        Assert.Equal(0, await UserExecuteAsync(connection, member.Value, $"DELETE FROM public.\"tenant_memberships\" WHERE \"TenantId\" = '{tenantA.Value}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await UserDeniedAsync(connection, member.Value, $"INSERT INTO public.\"tenants\" (\"Id\", \"Name\") VALUES ('{Guid.NewGuid()}', 'RLS forged')")).SqlState);
        Assert.Equal(0, await UserExecuteAsync(connection, member.Value, $"UPDATE public.\"tenants\" SET \"Name\" = \"Name\" WHERE \"Id\" = '{tenantA.Value}'"));
        Assert.Equal(0, await UserExecuteAsync(connection, member.Value, $"DELETE FROM public.\"tenants\" WHERE \"Id\" = '{tenantA.Value}'"));
    }

    [Fact]
    public async Task UserNotificationsAndTheirEventsAreLimitedToTheRecipient()
    {
        var tenantA = await _kit.AddTenantAsync();
        var member = UserId.New();
        var other = UserId.New();
        var ownEvent = Guid.NewGuid();
        var foreignEvent = Guid.NewGuid();
        var memberNotification = Guid.NewGuid();
        await using (var database = fixture.CreatePlatformContext())
        {
            database.Users.Add(new User(member, "RLS member"));
            database.Users.Add(new User(other, "RLS other"));
            await database.SaveChangesAsync();
        }
        await fixture.ExecuteAsync($$"""
            INSERT INTO public."notification_events" ("Id", "TenantId", "Type", "Phase", "Severity", "SubjectKind", "SubjectName", "FactsJson", "DedupKey", "OccurredAt", "CreatedAt") VALUES
              ('{{ownEvent}}', '{{tenantA.Value}}', 'backup_failed', 'Raised', 'Warning', 'backup', 'own event', '{}', 'rls-own', now(), now()),
              ('{{foreignEvent}}', '{{tenantA.Value}}', 'backup_failed', 'Raised', 'Warning', 'backup', 'foreign event', '{}', 'rls-foreign', now(), now());
            INSERT INTO public."user_notifications" ("Id", "EventId", "UserId", "TenantId") VALUES
              ('{{memberNotification}}', '{{ownEvent}}', '{{member.Value}}', '{{tenantA.Value}}'),
              ('{{Guid.NewGuid()}}', '{{ownEvent}}', '{{other.Value}}', '{{tenantA.Value}}'),
              ('{{Guid.NewGuid()}}', '{{foreignEvent}}', '{{other.Value}}', '{{tenantA.Value}}');
            """);
        await using var connection = await OpenRuntimeAsync();

        Assert.Equal([memberNotification.ToString("D")], await UserRowsAsync(connection, member.Value, "SELECT \"Id\"::text FROM public.\"user_notifications\" ORDER BY 1"));
        Assert.Empty(await UserRowsAsync(connection, member.Value, $"SELECT \"Id\"::text FROM public.\"user_notifications\" WHERE \"UserId\" = '{other.Value}'"));
        Assert.Equal([ownEvent.ToString("D")], await UserRowsAsync(connection, member.Value, "SELECT \"Id\"::text FROM public.\"notification_events\" ORDER BY 1"));
        Assert.Empty(await UserRowsAsync(connection, member.Value, $"SELECT \"Id\"::text FROM public.\"notification_events\" WHERE \"Id\" = '{foreignEvent}'"));
        Assert.Equal(1, await UserExecuteAsync(connection, member.Value, "UPDATE public.\"user_notifications\" SET \"ReadAt\" = now() WHERE \"ReadAt\" IS NULL"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await UserDeniedAsync(connection, member.Value, $"UPDATE public.\"user_notifications\" SET \"EventId\" = '{foreignEvent}'")).SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await UserDeniedAsync(connection, member.Value, $"UPDATE public.\"user_notifications\" SET \"UserId\" = '{other.Value}'")).SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await UserDeniedAsync(connection, member.Value, $"INSERT INTO public.\"user_notifications\" (\"Id\", \"EventId\", \"UserId\", \"TenantId\") VALUES ('{Guid.NewGuid()}', '{ownEvent}', '{member.Value}', '{tenantA.Value}')")).SqlState);
        Assert.Equal(0, await UserExecuteAsync(connection, member.Value, "DELETE FROM public.\"user_notifications\""));
        Assert.Empty(await UserRowsAsync(connection, null, "SELECT \"Id\"::text FROM public.\"user_notifications\""));
        Assert.Empty(await UserRowsAsync(connection, Guid.Empty, "SELECT \"Id\"::text FROM public.\"user_notifications\""));

        Assert.Equal(0, await CountAsync(connection, tenantA.Value, false, "SELECT count(*) FROM public.\"user_notifications\""));
        Assert.Equal(0, await ExecuteAsync(connection, tenantA.Value, false, "UPDATE public.\"user_notifications\" SET \"ReadAt\" = now()"));
        Assert.Equal(0, await ExecuteAsync(connection, tenantA.Value, false, "DELETE FROM public.\"user_notifications\""));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await DeniedAsync(connection, tenantA.Value, false, $"INSERT INTO public.\"user_notifications\" (\"Id\", \"EventId\", \"UserId\", \"TenantId\") VALUES ('{Guid.NewGuid()}', '{ownEvent}', '{other.Value}', '{Guid.NewGuid()}')")).SqlState);
        Assert.Equal(1, await ExecuteAsync(connection, tenantA.Value, false, $"INSERT INTO public.\"user_notifications\" (\"Id\", \"EventId\", \"UserId\", \"TenantId\") VALUES ('{Guid.NewGuid()}', '{foreignEvent}', '{member.Value}', '{tenantA.Value}')"));
        Assert.Equal(3, await CountAsync(connection, null, true, $"SELECT count(*) FROM public.\"user_notifications\" WHERE \"EventId\" IN ('{ownEvent}', '{foreignEvent}')"));

        var tenantB = await _kit.AddTenantAsync();
        var tenantBEvent = Guid.NewGuid();
        var platformEvent = Guid.NewGuid();
        await fixture.ExecuteAsync($$"""
            INSERT INTO public."notification_events" ("Id", "TenantId", "Type", "Phase", "Severity", "SubjectKind", "SubjectName", "FactsJson", "DedupKey", "OccurredAt", "CreatedAt") VALUES
              ('{{tenantBEvent}}', '{{tenantB.Value}}', 'backup_failed', 'Raised', 'Warning', 'backup', 'tenant b event', '{}', 'rls-tenant-b', now(), now()),
              ('{{platformEvent}}', NULL, 'security_alert', 'Raised', 'Warning', 'user', 'platform event', '{}', 'rls-platform', now(), now());
            """);
        string Insert(Guid eventId, string tenant) =>
            $"INSERT INTO public.\"user_notifications\" (\"Id\", \"EventId\", \"UserId\", \"TenantId\") VALUES ('{Guid.NewGuid()}', '{eventId}', '{member.Value}', {tenant})";
        var ownTenant = $"'{tenantA.Value}'";
        foreach (var eventId in new[] { tenantBEvent, platformEvent })
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (await DeniedAsync(connection, tenantA.Value, false, Insert(eventId, ownTenant))).SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await DeniedAsync(connection, tenantA.Value, false, Insert(platformEvent, "NULL"))).SqlState);
        var sharedEvent = Guid.NewGuid();
        await fixture.ExecuteAsync($$"""
            INSERT INTO public."notification_events" ("Id", "TenantId", "Type", "Phase", "Severity", "SubjectKind", "SubjectName", "FactsJson", "DedupKey", "OccurredAt", "CreatedAt")
            VALUES ('{{sharedEvent}}', '{{tenantA.Value}}', 'artifact_shared', 'Raised', 'Info', 'artifact', 'shared', '{}', 'rls-shared', now(), now());
            """);
        foreach (var (eventId, tenant, platform) in new[] { (sharedEvent, ownTenant, false), (platformEvent, "NULL", true) })
        {
            await using var transaction = await connection.BeginTransactionAsync();
            await SetScopeAsync(connection, transaction, platform ? null : tenantA.Value, platform);
            await using var insert = new NpgsqlCommand(Insert(eventId, tenant), connection, transaction);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
            await transaction.CommitAsync();
        }
        Assert.Equal(new[] { sharedEvent.ToString("D"), platformEvent.ToString("D") }.Order(StringComparer.Ordinal),
            await UserRowsAsync(connection, member.Value, $"SELECT \"Id\"::text FROM public.\"notification_events\" WHERE \"Id\" IN ('{sharedEvent}', '{platformEvent}', '{tenantBEvent}') ORDER BY 1"));
    }

    [Fact]
    public async Task RawTenantTablesAreProtectedByPolicy()
    {
        var (a, b) = await SeedWorkflowTenantsAsync();
        await SeedRawTablesAsync(a, b);
        foreach (var table in new[] { "agent_logs", "central_upload_sessions" })
            await AssertTableIsolationAsync(table, "TenantId", a.TenantId.Value, b.TenantId.Value);
        await ProveExposureWithoutPolicyAsync("agent_logs");
    }

    [Fact]
    public async Task WorkspaceTablesAreKeyedByTheirTenant()
    {
        var a = await _kit.AddTenantAsync();
        var b = await _kit.AddTenantAsync();
        await fixture.ExecuteAsync($"""
            INSERT INTO workspace_fences ("WorkspaceId", "AcquiredAt") VALUES ('{a.Value}', now()), ('{b.Value}', now());
            INSERT INTO workspace_mount_access ("WorkspaceId", "EnabledAt") VALUES ('{a.Value}', now()), ('{b.Value}', now());
            """);
        foreach (var table in new[] { "workspace_fences", "workspace_mount_access" })
            await AssertTableIsolationAsync(table, "WorkspaceId", a.Value, b.Value);
        await ProveExposureWithoutPolicyAsync("workspace_fences");
    }

    [Fact]
    public async Task TransferScheduleWindowsFollowTheirParentProfileTenant()
    {
        var a = await _kit.AddTenantAsync();
        var b = await _kit.AddTenantAsync();
        var profileA = Guid.NewGuid();
        var profileB = Guid.NewGuid();
        var windowA = Guid.NewGuid();
        var windowB = Guid.NewGuid();
        await fixture.ExecuteAsync($"""
            INSERT INTO bandwidth_profiles ("Id", "TenantId", "Name", "TimeZoneId", "CreatedAt", "UpdatedAt")
            VALUES ('{profileA}', '{a.Value}', 'profile a', 'UTC', now(), now()), ('{profileB}', '{b.Value}', 'profile b', 'UTC', now(), now());
            INSERT INTO transfer_schedule_windows ("Id", "ProfileId", "DayOfWeek", "StartTime", "EndTime", "BytesPerSecond")
            VALUES ('{windowA}', '{profileA}', 1, '00:00', '12:00', 0), ('{windowB}', '{profileB}', 2, '00:00', '12:00', 0);
            """);
        await using var connection = await OpenRuntimeAsync();

        Assert.Equal(0, await CountAsync(connection, null, false, "SELECT count(*) FROM public.\"transfer_schedule_windows\""));
        Assert.Equal(1, await CountAsync(connection, a.Value, false, $"SELECT count(*) FROM public.\"transfer_schedule_windows\" WHERE \"Id\" = '{windowA}'"));
        Assert.Equal(0, await CountAsync(connection, a.Value, false, $"SELECT count(*) FROM public.\"transfer_schedule_windows\" WHERE \"Id\" = '{windowB}'"));
        Assert.Equal(1, await CountAsync(connection, b.Value, false, $"SELECT count(*) FROM public.\"transfer_schedule_windows\" WHERE \"Id\" = '{windowB}'"));
        Assert.Equal(0, await CountAsync(connection, b.Value, false, $"SELECT count(*) FROM public.\"transfer_schedule_windows\" WHERE \"Id\" = '{windowA}'"));
        Assert.Equal(0, await ExecuteAsync(connection, b.Value, false, $"UPDATE public.\"transfer_schedule_windows\" SET \"BytesPerSecond\" = 0 WHERE \"Id\" = '{windowA}'"));
        Assert.Equal(0, await ExecuteAsync(connection, b.Value, false, $"DELETE FROM public.\"transfer_schedule_windows\" WHERE \"Id\" = '{windowA}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await DeniedAsync(connection, b.Value, false, $"""
            INSERT INTO public."transfer_schedule_windows" ("Id", "ProfileId", "DayOfWeek", "StartTime", "EndTime", "BytesPerSecond")
            VALUES (gen_random_uuid(), '{profileA}', 1, '00:00', '12:00', 0)
            """)).SqlState);
        Assert.Equal(2, await CountAsync(connection, null, true, "SELECT count(*) FROM public.\"transfer_schedule_windows\""));
    }

    [Fact]
    public async Task BandwidthProfileAssignmentRejectsAProfileOfAnotherTenant()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await AssertForeignKeyRejectsOtherTenantAsync("bandwidth_profile_assignments", "ProfileId", rows.ProfileB,
            $"\"TenantId\" = '{rows.TenantA}' AND \"Scope\" = 'Tenant' AND \"ScopeId\" = '{rows.TenantA}'",
            new Dictionary<string, string> { ["ScopeId"] = "gen_random_uuid()" });
    }

    [Fact]
    public async Task StorageCapacitySnapshotRejectsAConnectionOfAnotherTenant()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await AssertForeignKeyRejectsOtherTenantAsync("storage_capacity_snapshots", "ConnectionId", rows.ConnectionB,
            $"\"Id\" = '{rows.SnapshotA}'",
            new Dictionary<string, string> { ["Id"] = "gen_random_uuid()", ["ReportedAt"] = "now()" });
    }

    [Fact]
    public async Task DownloadSessionRejectsAShareOfAnotherTenant()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await AssertForeignKeyRejectsOtherTenantAsync("download_sessions", "ShareId", rows.ShareB,
            $"\"Id\" = '{rows.DownloadSessionA}'",
            new Dictionary<string, string> { ["Id"] = "gen_random_uuid()" });
    }

    [Fact]
    public async Task BackupChainRejectsAJobOfAnotherTenant()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await AssertForeignKeyRejectsOtherTenantAsync("backup_chains", "JobId", rows.JobB,
            $"\"Id\" = '{rows.ChainA}'",
            new Dictionary<string, string> { ["Id"] = "gen_random_uuid()" });
    }

    [Fact]
    public async Task BackupChainRejectsAnAgentOfAnotherTenant()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await AssertForeignKeyRejectsOtherTenantAsync("backup_chains", "AgentId", rows.AgentB,
            $"\"Id\" = '{rows.ChainA}'",
            new Dictionary<string, string> { ["Id"] = "gen_random_uuid()" });
    }

    [Fact]
    public async Task BackupReplicaRejectsAnOwningAgentOfAnotherTenant()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await AssertForeignKeyRejectsOtherTenantAsync("backup_replicas", "OwningAgentId", rows.AgentB,
            $"\"Id\" = '{rows.AgentReplicaA}'",
            new Dictionary<string, string> { ["Id"] = "gen_random_uuid()", ["StorageTarget"] = "\"StorageTarget\" || '-copy'", ["Key"] = "\"Key\" || '-copy'", ["VerificationState"] = "'Unverified'", ["VerifiedAt"] = "NULL" });
    }

    [Fact]
    public async Task BackupDestinationOutcomeRejectsARunOfAnotherTenant()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await AssertForeignKeyRejectsOtherTenantAsync("backup_destination_outcomes", "RunId", rows.RunB,
            $"\"Id\" = '{rows.OutcomeA}'",
            new Dictionary<string, string> { ["Id"] = "gen_random_uuid()", ["StorageConnectionId"] = $"'{rows.ConnectionA2}'::uuid" });
    }

    [Fact]
    public async Task BandwidthScopeChecksRejectUnknownValues()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await using var connection = await OpenRuntimeAsync();
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await DeniedAsync(connection, null, true,
            $"UPDATE public.\"bandwidth_profile_assignments\" SET \"Scope\" = 'Unknown' WHERE \"TenantId\" = '{rows.TenantA}'")).SqlState);
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await DeniedAsync(connection, null, true,
            $"UPDATE public.\"upload_bandwidth_limits\" SET \"Scope\" = 'Unknown' WHERE \"TenantId\" = '{rows.TenantA}'")).SqlState);
    }

    [Fact]
    public async Task DestinationOutcomeAndRunChecksRejectUnknownValues()
    {
        var rows = await SeedForeignKeyRowsAsync();
        await using var connection = await OpenRuntimeAsync();
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await DeniedAsync(connection, null, true,
            $"UPDATE public.\"backup_destination_outcomes\" SET \"ExecutionLocation\" = 'Unknown' WHERE \"Id\" = '{rows.OutcomeA}'")).SqlState);
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await DeniedAsync(connection, null, true,
            $"UPDATE public.\"backup_runs\" SET \"SizeAnomalyStatus\" = 'Unknown' WHERE \"Id\" = '{rows.RunA}'")).SqlState);
    }

    [Fact]
    public async Task TheLastSuccessAndReplicaRepairTenantIndexesExist()
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT indexname, indexdef FROM pg_indexes
            WHERE schemaname = 'public' AND indexname IN ('ix_backup_runs_last_success', 'IX_replica_repair_operations_TenantId')
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var indexes = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync()) indexes[reader.GetString(0)] = reader.GetString(1);
        Assert.True(indexes.TryGetValue("ix_backup_runs_last_success", out var lastSuccess));
        Assert.Contains("backup_runs", lastSuccess, StringComparison.Ordinal);
        Assert.Contains("\"Status\" = 4", lastSuccess, StringComparison.Ordinal);
        Assert.True(indexes.TryGetValue("IX_replica_repair_operations_TenantId", out var repairTenant));
        Assert.Contains("replica_repair_operations", repairTenant, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PlatformCoordinationTablesArePlatformOnly()
    {
        await fixture.ExecuteAsync("""
            INSERT INTO backup_transfer_leases ("LockId", "OwnerId", "ExpiresAt") VALUES (4711, gen_random_uuid(), now() + interval '1 hour');
            INSERT INTO job_credential_claims ("Reference", "ClaimedAt") VALUES ('rls-credential-reference', now());
            INSERT INTO google_drive_staging_reservations ("Id", "LeaseToken", "VolumeId", "NodeId", "SharedVolume", "DirectoryPath", "FileName", "ExpectedBytes", "WrittenBytes", "CreatedAt", "LeaseExpiresAt")
            VALUES (gen_random_uuid(), gen_random_uuid(), 'rls-volume', 'rls-node', false, '/tmp/rls', 'rls.stage', 1024, 0, now(), now() + interval '1 hour');
            """);
        var tenant = TenantId.New();
        await using var connection = await OpenRuntimeAsync();

        foreach (var table in new[] { "backup_transfer_leases", "job_credential_claims", "google_drive_staging_reservations" })
        {
            Assert.Equal(0, await CountAsync(connection, tenant.Value, false, $"SELECT count(*) FROM public.\"{table}\""));
            Assert.Equal(0, await ExecuteAsync(connection, tenant.Value, false, $"DELETE FROM public.\"{table}\""));
        }
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await DeniedAsync(connection, tenant.Value, false, "INSERT INTO backup_transfer_leases (\"LockId\", \"OwnerId\", \"ExpiresAt\") VALUES (4712, gen_random_uuid(), now())")).SqlState);

        Assert.True(await CountAsync(connection, null, true, "SELECT count(*) FROM public.\"backup_transfer_leases\"") > 0);
        Assert.Equal(1, await ExecuteAsync(connection, null, true, "UPDATE backup_transfer_leases SET \"ExpiresAt\" = \"ExpiresAt\" WHERE \"LockId\" = 4711"));

        foreach (var statement in TenantPolicyConvention.DisableStatements("backup_transfer_leases")) await fixture.ExecuteAsync(statement);
        try
        {
            Assert.True(await CountAsync(connection, tenant.Value, false, "SELECT count(*) FROM public.\"backup_transfer_leases\"") > 0);
        }
        finally
        {
            foreach (var statement in TenantPolicyConvention.EnableStatements("backup_transfer_leases")) await fixture.ExecuteAsync(statement);
        }
    }

    [Fact]
    public async Task GlobalCapacityCounterIsPlatformOnly()
    {
        await fixture.ExecuteAsync("""
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('global', '00000000-0000-0000-0000-000000000000', '00000000-0000-0000-0000-000000000000', 0, now())
            ON CONFLICT DO NOTHING
            """);
        var tenant = TenantId.New();
        await fixture.ExecuteAsync($"""
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('tenant', '{tenant.Value}', '00000000-0000-0000-0000-000000000000', 0, now())
            ON CONFLICT DO NOTHING
            """);
        await using var connection = await OpenRuntimeAsync();

        Assert.Equal(0, await ExecuteAsync(connection, tenant.Value, false, "UPDATE backup_capacity_counters SET \"Held\" = \"Held\" WHERE \"Scope\" = 'global'"));
        Assert.Equal(0, await ExecuteAsync(connection, tenant.Value, false, "DELETE FROM backup_capacity_counters WHERE \"Scope\" = 'global'"));
        Assert.Equal(0, await CountAsync(connection, Guid.Empty, false, "SELECT count(*) FROM backup_capacity_counters WHERE \"Scope\" = 'global'"));
        Assert.Equal(0, await ExecuteAsync(connection, Guid.Empty, false, "UPDATE backup_capacity_counters SET \"Held\" = \"Held\" WHERE \"Scope\" = 'global'"));
        Assert.Equal(1, await ExecuteAsync(connection, tenant.Value, false, "UPDATE backup_capacity_counters SET \"Held\" = 1 WHERE \"Scope\" = 'tenant'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await DeniedAsync(connection, tenant.Value, false, """
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('global', '00000000-0000-0000-0000-000000000000', '00000000-0000-0000-0000-000000000000', 1, now())
            ON CONFLICT DO NOTHING
            """)).SqlState);
        Assert.Equal(1, await ExecuteAsync(connection, null, true, "UPDATE backup_capacity_counters SET \"Held\" = \"Held\" WHERE \"Scope\" = 'global'"));
    }

    [Fact]
    public async Task TheCapacityTriggerChangesTheGlobalRowInAPlatformSession()
    {
        var agent = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var store = _kit.Store(Limits(agent: 4));
        await _kit.StartRunAsync(store, job, "capacity-trigger", T0);
        var claim = (await ClaimAsync(store, agent, T0))!;
        await StartAttemptAsync(store, claim, T0.AddSeconds(1));
        await fixture.ExecuteAsync("""
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('global', '00000000-0000-0000-0000-000000000000', '00000000-0000-0000-0000-000000000000', 5, now())
            ON CONFLICT ("Scope", "TenantId", "AgentId") DO UPDATE SET "Held" = 5;
            """);

        await using var connection = await OpenRuntimeAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await SetScopeAsync(connection, transaction, null, true);
        Assert.Equal(5, await HeldAsync(connection, transaction));
        await using (var release = new NpgsqlCommand($"DELETE FROM backup_capacity_reservations WHERE \"AttemptId\" = '{claim.Attempt.Id}'", connection, transaction))
            Assert.Equal(1, await release.ExecuteNonQueryAsync());
        Assert.Equal(4, await HeldAsync(connection, transaction));
        await using (var acquire = new NpgsqlCommand($"""
            INSERT INTO backup_capacity_reservations ("AttemptId", "TenantId", "AgentId", "ReservedAt")
            VALUES ('{claim.Attempt.Id}', '{agent.TenantId.Value}', '{agent.AgentId.Value}', now())
            """, connection, transaction))
            Assert.Equal(1, await acquire.ExecuteNonQueryAsync());
        Assert.Equal(5, await HeldAsync(connection, transaction));
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task TenantQueriesKeepTheirTenantIndexes()
    {
        var a = await _kit.AddAgentAsync();
        var b = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(a);
        var store = _kit.Store(Limits(agent: 1000));
        for (var index = 0; index < 2000; index++)
            await _kit.StartRunAsync(store, job, $"plan-{index}", T0.AddMinutes(index));
        await fixture.ExecuteAsync($"""
            INSERT INTO agent_logs ("Id", "TenantId", "AgentId", "Timestamp", "Code", "Message", "Level")
            SELECT gen_random_uuid(), seed.tenant, seed.agent, now() - (entry || ' seconds')::interval, 'agent.heartbeat', 'plan', 'Information'
            FROM generate_series(1, 5000) entry
            CROSS JOIN (VALUES ('{a.TenantId.Value}'::uuid, '{a.AgentId.Value}'::uuid), ('{b.TenantId.Value}'::uuid, '{b.AgentId.Value}'::uuid)) seed(tenant, agent);
            """);

        await using var connection = await OpenRuntimeAsync();
        var logPlan = await ExplainAsync(connection, a.TenantId.Value, """
            SELECT "Id", "AgentId", "Timestamp", "Code", "Message", "Level", "JobId", "RunId" FROM agent_logs
            WHERE "TenantId" = @tenant AND (@agent IS NULL OR "AgentId" = @agent)
              AND (@job IS NULL OR "JobId" = @job) AND (@run IS NULL OR "RunId" = @run)
              AND (@level IS NULL OR "Level" = @level) AND (@from IS NULL OR "Timestamp" >= @from)
              AND (@to IS NULL OR "Timestamp" <= @to) AND (@text IS NULL OR position(@text in lower(translate("Message", @foldFrom, @foldTo))) > 0)
            ORDER BY "Timestamp" DESC, "Id" DESC LIMIT 1000
            """, command =>
        {
            command.Parameters.AddWithValue("tenant", a.TenantId.Value);
            command.Parameters.Add(new NpgsqlParameter("agent", NpgsqlDbType.Uuid) { Value = DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("job", NpgsqlDbType.Uuid) { Value = DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("run", NpgsqlDbType.Uuid) { Value = DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("level", NpgsqlDbType.Text) { Value = DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.TimestampTz) { Value = DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.TimestampTz) { Value = DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("text", NpgsqlDbType.Text) { Value = DBNull.Value });
            command.Parameters.AddWithValue("foldFrom", TextFold.From);
            command.Parameters.AddWithValue("foldTo", TextFold.To);
        });

        var recorder = new SqlRecorder();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(fixture.ConnectionString).AddInterceptors(recorder).Options;
        var uiStore = new PostgreSqlBackupUiStore(options, new TenantScopeContext(a.TenantId));
        await uiStore.ListRunsAsync(a.TenantId, new BackupRunQuery(new ListQuery()), CancellationToken.None);
        var page = recorder.Commands[1];
        Assert.Contains("backup_runs", page.Text, StringComparison.Ordinal);
        var runPlan = await ExplainAsync(connection, a.TenantId.Value, page.Text, command =>
        {
            foreach (var parameter in page.Parameters)
                command.Parameters.Add(new NpgsqlParameter(parameter.Name, parameter.Type) { Value = parameter.Value ?? DBNull.Value });
        });

        output.WriteLine($"agent log plan:{Environment.NewLine}{logPlan}");
        output.WriteLine($"backup run list plan:{Environment.NewLine}{runPlan}");
        Assert.Contains("IX_agent_logs_tenant_time", logPlan, StringComparison.Ordinal);
        Assert.Contains("IX_backup_runs_TenantId", runPlan, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InboxAndAuditListQueriesKeepTheirIndexes()
    {
        var tenant = await _kit.AddTenantAsync();
        var user = UserId.New();
        await using (var database = fixture.CreatePlatformContext())
        {
            database.Users.Add(new User(user, "Plan inbox user"));
            await database.SaveChangesAsync();
        }
        await fixture.ExecuteAsync($$"""
            INSERT INTO public."notification_events" ("Id", "TenantId", "Type", "Phase", "Severity", "SubjectKind", "SubjectName", "FactsJson", "DedupKey", "OccurredAt", "CreatedAt")
            SELECT gen_random_uuid(), '{{tenant.Value}}', 'backup_failed', 'Raised', 'Warning', 'backup', 'plan', '{}', 'plan-' || entry, now() - (entry || ' seconds')::interval, now()
            FROM generate_series(1, 5000) entry;
            INSERT INTO public."user_notifications" ("Id", "EventId", "UserId")
            SELECT gen_random_uuid(), notification_event."Id", '{{user.Value}}' FROM public."notification_events" notification_event WHERE notification_event."DedupKey" LIKE 'plan-%';
            INSERT INTO public."audit_events" ("Id", "At", "ActorUserId", "ActorKind", "Action", "TenantId", "TargetType", "TargetId", "DetailsJson")
            SELECT gen_random_uuid(), now() - (entry || ' seconds')::interval, '{{user.Value}}', 4, 'backup_job.created', '{{tenant.Value}}', 'backup_job', entry::text, '{}'
            FROM generate_series(1, 5000) entry;
            """);

        await using var connection = await OpenRuntimeAsync();
        var inboxPlan = await ExplainAsync(connection, null, false, user.Value, """
            SELECT "Id", "EventId", "ReadAt", "RecognizedAt" FROM public."user_notifications" WHERE "UserId" = @user
            """, command => command.Parameters.AddWithValue("user", user.Value));
        var auditPlan = await ExplainAsync(connection, null, true, null, """
            SELECT "Id", "At", "ActorUserId", "ActorKind", "Action", "TenantId", "TargetType", "TargetId", "DetailsJson"
            FROM public."audit_events" WHERE "TenantId" = @tenant ORDER BY "At" DESC, "Id" DESC LIMIT 50
            """, command => command.Parameters.AddWithValue("tenant", tenant.Value));

        output.WriteLine($"inbox list plan:{Environment.NewLine}{inboxPlan}");
        output.WriteLine($"audit list plan:{Environment.NewLine}{auditPlan}");
        Assert.Contains("IX_user_notifications_UserId", inboxPlan, StringComparison.Ordinal);
        Assert.Contains("IX_audit_events_TenantId_At", auditPlan, StringComparison.Ordinal);
    }

    private static Task<string> ExplainAsync(NpgsqlConnection connection, Guid tenant, string sql, Action<NpgsqlCommand>? parameters = null) =>
        ExplainAsync(connection, tenant, false, null, sql, parameters);

    private static async Task<string> ExplainAsync(NpgsqlConnection connection, Guid? tenant, bool platform, Guid? user, string sql, Action<NpgsqlCommand>? parameters = null)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, platform, user);
            await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS, COSTS OFF) " + sql, connection, transaction);
            parameters?.Invoke(command);
            await using var reader = await command.ExecuteReaderAsync();
            var lines = new List<string>();
            while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
            return string.Join("\n", lines);
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private sealed class SqlRecorder : DbCommandInterceptor
    {
        public List<(string Text, List<(string Name, NpgsqlDbType Type, object? Value)> Parameters)> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add((command.CommandText, command.Parameters.Cast<DbParameter>()
                .Select(parameter => (parameter.ParameterName, ((NpgsqlParameter)parameter).NpgsqlDbType, parameter.Value)).ToList()));
            return ValueTask.FromResult(result);
        }
    }

    private static async Task<int> HeldAsync(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        await using var command = new NpgsqlCommand("SELECT \"Held\" FROM backup_capacity_counters WHERE \"Scope\" = 'global'", connection, transaction);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private sealed record ForeignKeyRows(
        Guid TenantA, Guid TenantB, Guid AgentB, Guid JobB, Guid RunA, Guid RunB,
        Guid ConnectionA2, Guid ConnectionB, Guid ProfileB, Guid ShareB,
        Guid SnapshotA, Guid DownloadSessionA, Guid ChainA, Guid AgentReplicaA, Guid OutcomeA);

    private async Task<ForeignKeyRows> SeedForeignKeyRowsAsync()
    {
        var (a, b) = await SeedWorkflowTenantsAsync();
        var tenantA = a.TenantId.Value;
        var tenantB = b.TenantId.Value;
        var user = UserId.New();
        await using (var context = fixture.CreatePlatformContext())
        {
            context.Users.Add(new User(user, "Foreign key test user"));
            await context.SaveChangesAsync();
            var agentA = (await context.Agents.SingleAsync(row => row.TenantId == a.TenantId)).Id.Value;
            var agentB = (await context.Agents.SingleAsync(row => row.TenantId == b.TenantId)).Id.Value;
            var jobA = (await context.BackupJobs.SingleAsync(row => row.TenantId == a.TenantId)).Id;
            var jobB = (await context.BackupJobs.SingleAsync(row => row.TenantId == b.TenantId)).Id;
            var runA = (await context.BackupRuns.SingleAsync(row => row.TenantId == a.TenantId)).Id;
            var runB = (await context.BackupRuns.SingleAsync(row => row.TenantId == b.TenantId)).Id;
            var attemptA = (await context.BackupRunAttempts.SingleAsync(row => row.TenantId == a.TenantId)).Id;
            var artifactA = (await context.BackupArtifacts.SingleAsync(row => row.TenantId == a.TenantId)).Id;
            var artifactB = (await context.BackupArtifacts.SingleAsync(row => row.TenantId == b.TenantId)).Id;
            var replicaA = (await context.BackupReplicas.SingleAsync(row => row.TenantId == a.TenantId)).Id;
            var connectionA = (await context.StorageConnections.SingleAsync(row => row.TenantId == a.TenantId)).Id;
            var connectionB = (await context.StorageConnections.SingleAsync(row => row.TenantId == b.TenantId)).Id;

            var profileA = Guid.NewGuid();
            var profileB = Guid.NewGuid();
            var connectionA2 = Guid.NewGuid();
            var shareA = Guid.NewGuid();
            var shareB = Guid.NewGuid();
            var snapshotA = Guid.NewGuid();
            var downloadSessionA = Guid.NewGuid();
            var chainA = Guid.NewGuid();
            var agentReplicaA = Guid.NewGuid();
            var outcomeA = Guid.NewGuid();

            await fixture.ExecuteAsync($"""
                INSERT INTO storage_connections ("Id", "TenantId", "Name", "NormalizedName", "ProviderType", "Ownership", "QuotaScope",
                    "Enabled", "AdministrativelyDisabled", "IsDefault", "ConfigurationJson", "SecretFieldNamesJson", "CreatedAt", "UpdatedAt")
                VALUES ('{connectionA2}', '{tenantA}', 'Second local', 'second local', 'local', 'TenantManaged', 'tenant',
                    true, false, false, jsonb_build_object(), jsonb_build_array(), now(), now());
                INSERT INTO bandwidth_profiles ("Id", "TenantId", "Name", "TimeZoneId", "CreatedAt", "UpdatedAt")
                VALUES ('{profileA}', '{tenantA}', 'profile a', 'UTC', now(), now()), ('{profileB}', '{tenantB}', 'profile b', 'UTC', now(), now());
                INSERT INTO bandwidth_profile_assignments ("TenantId", "Scope", "ScopeId", "ProfileId", "UpdatedAt")
                VALUES ('{tenantA}', 'Tenant', '{tenantA}', '{profileA}', now());
                INSERT INTO upload_bandwidth_limits ("TenantId", "Scope", "ScopeId", "BytesPerSecond", "UpdatedAt")
                VALUES ('{tenantA}', 'Tenant', '{tenantA}', 100000, now());
                INSERT INTO backup_shares ("Id", "TenantId", "ArtifactId", "CreatedByUserId", "CreatedByRole", "CreatedAtUtc", "ExpiresAtUtc")
                VALUES ('{shareA}', '{tenantA}', '{artifactA}', '{user.Value}', 2, now(), now() + interval '1 day'),
                       ('{shareB}', '{tenantB}', '{artifactB}', '{user.Value}', 2, now(), now() + interval '1 day');
                INSERT INTO download_sessions ("Id", "TenantId", "ArtifactId", "ReplicaId", "UserId", "ShareId", "StorageProvider",
                    "StorageTarget", "Key", "Checksum", "SizeBytes", "Filename", "CreatedAt", "ExpiresAt", "State", "TransferredBytes")
                SELECT '{downloadSessionA}', '{tenantA}', '{artifactA}', '{replicaA}', '{user.Value}', '{shareA}', replica."StorageProvider",
                    replica."StorageTarget", replica."Key", replica."Checksum", replica."SizeBytes", 'file.bak',
                    now(), now() + interval '1 hour', 'Preparing', 0
                FROM backup_replicas replica WHERE replica."Id" = '{replicaA}';
                INSERT INTO storage_capacity_snapshots ("Id", "TenantId", "ConnectionId", "TotalBytes", "UsedBytes", "FreeBytes", "Status", "ReportedAt")
                VALUES ('{snapshotA}', '{tenantA}', '{connectionA}', 100, 50, 50, 'Available', now());
                INSERT INTO backup_chains ("Id", "TenantId", "JobId", "AgentId", "DatabaseName", "DatabaseFamilyId", "AnchorArtifactId",
                    "AdmissionState", "CreatedAt", "LastMemberAt")
                VALUES ('{chainA}', '{tenantA}', '{jobA}', '{agentA}', 'db', '{Guid.NewGuid()}', '{artifactA}', 'Active', now(), now());
                INSERT INTO backup_destination_outcomes ("Id", "TenantId", "RunId", "AttemptId", "StorageProvider", "StorageConnectionId",
                    "IsPrimary", "ExecutionLocation", "State", "Upload", "Verification", "FailureCode", "ObjectMayRemain", "StartedAt", "CompletedAt")
                VALUES ('{outcomeA}', '{tenantA}', '{runA}', '{attemptA}', 'local', '{connectionA}',
                    true, 'Backend', 'Failed', 'Succeeded', 'Failed', 'copy_failed', false, now(), now());
                """);

            await using (var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fixture.OwnerConnectionString) { Pooling = false }.ConnectionString))
            {
                await owner.OpenAsync();
                await using var command = new NpgsqlCommand("SELECT set_config('app.platform_operation', 'on', false);\n" +
                    await CopyRowSqlAsync(owner, "backup_replicas", $"\"Id\" = '{replicaA}'",
                    new Dictionary<string, string>
                    {
                        ["Id"] = $"'{agentReplicaA}'::uuid",
                        ["StorageTarget"] = "\"StorageTarget\" || '-agent'",
                        ["Key"] = "\"Key\" || '-agent'",
                        ["StorageConnectionId"] = $"'{connectionA2}'::uuid",
                        ["ExecutionLocation"] = "'Agent'",
                        ["OwningAgentId"] = $"'{agentA}'::uuid"
                    }), owner);
                Assert.Equal(1, await command.ExecuteNonQueryAsync());
            }

            return new ForeignKeyRows(tenantA, tenantB, agentB, jobB, runA, runB, connectionA2,
                connectionB, profileB, shareB, snapshotA, downloadSessionA, chainA, agentReplicaA, outcomeA);
        }
    }

    private async Task AssertForeignKeyRejectsOtherTenantAsync(string table, string foreignKeyColumn, Guid foreignId,
        string sourceWhere, IReadOnlyDictionary<string, string> overrides)
    {
        var merged = new Dictionary<string, string>(overrides) { [foreignKeyColumn] = $"'{foreignId}'::uuid" };
        await using var connection = await OpenRuntimeAsync();
        var insert = await CopyRowSqlAsync(connection, table, sourceWhere, merged);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (await DeniedAsync(connection, null, true, insert)).SqlState);
    }

    private static async Task<string> CopyRowSqlAsync(NpgsqlConnection connection, string table, string sourceWhere,
        IReadOnlyDictionary<string, string> overrides)
    {
        var columns = new List<string>();
        await using (var command = new NpgsqlCommand("""
            SELECT attribute.attname FROM pg_attribute attribute
            JOIN pg_class relation ON relation.oid = attribute.attrelid
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = 'public' AND relation.relname = @table
              AND attribute.attnum > 0 AND NOT attribute.attisdropped
            ORDER BY attribute.attnum
            """, connection))
        {
            command.Parameters.AddWithValue("table", table);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) columns.Add(reader.GetString(0));
        }
        var expressions = columns.Select(column => overrides.TryGetValue(column, out var expression) ? expression : $"\"{column}\"");
        return $"INSERT INTO public.\"{table}\" ({string.Join(", ", columns.Select(column => $"\"{column}\""))}) " +
               $"SELECT {string.Join(", ", expressions)} FROM public.\"{table}\" WHERE {sourceWhere}";
    }

    private async Task<(StoreAgent A, StoreAgent B)> SeedWorkflowTenantsAsync()
    {
        var a = await _kit.AddAgentAsync();
        var b = await _kit.AddAgentAsync();
        var store = _kit.Store(Limits(agent: 4));
        foreach (var agent in new[] { a, b })
        {
            var job = await _kit.AddJobAsync(agent);
            await _kit.StartRunAsync(store, job, $"rls-{agent.TenantId.Value:N}", T0);
            var claim = (await ClaimAsync(store, agent, T0))!;
            await StartAttemptAsync(store, claim, T0.AddSeconds(1));
            await CompleteAsync(store, claim, Success(T0), T0.AddSeconds(2));
        }
        await using var database = fixture.CreatePlatformContext();
        foreach (var agent in new[] { a, b })
        {
            var artifact = await database.BackupArtifacts.Include(row => row.Replicas).SingleAsync(row => row.TenantId == agent.TenantId);
            var replica = Assert.Single(artifact.Replicas);
            var restore = new RestoreOperation(Guid.NewGuid(), agent.TenantId, artifact.Id, replica.Id, RestoreSourceAccess.BackendRelayed, agent.AgentId,
                new RestoreTarget("sql-target", null, true, null, true, false), "bp_verify_" + Guid.NewGuid().ToString("N"), RestoreMode.NewDatabase, false, null,
                Guid.NewGuid().ToString("N"), "rls-fixture", null, T0, RestorePurpose.Verification);
            restore.QueueFirstAttempt(Guid.NewGuid(), T0);
            database.RestoreOperations.Add(restore);
        }
        await database.SaveChangesAsync();
        return (a, b);
    }

    private async Task SeedRawTablesAsync(StoreAgent a, StoreAgent b)
    {
        await using var database = fixture.CreatePlatformContext();
        foreach (var agent in new[] { a, b })
        {
            var attempt = await database.BackupRunAttempts.FirstAsync(row => row.TenantId == agent.TenantId);
            await fixture.ExecuteAsync($"""
                INSERT INTO agent_logs ("Id", "TenantId", "AgentId", "Timestamp", "Code", "Message", "Level")
                VALUES (gen_random_uuid(), '{agent.TenantId.Value}', '{agent.AgentId.Value}', now(), 'agent.heartbeat', 'rls', 'Information');
                INSERT INTO quota_reservations ("RunId", "TenantId", "Bytes", "CreatedAt", "ExpiresAt")
                VALUES ('{attempt.RunId}', '{agent.TenantId.Value}', 1024, now(), now() + interval '1 hour') ON CONFLICT DO NOTHING;
                INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "BytesWritten", "LeaseUntil", "CreatedAt", "UpdatedAt")
                VALUES (gen_random_uuid(), '{agent.TenantId.Value}', '{attempt.Id}', '{attempt.RunId}', 'Open', 'tmp/rls', 'final/rls', 0, now() + interval '1 hour', now(), now());
                """);
        }
    }

    private async Task AssertTableIsolationAsync(string table, string tenantColumn, Guid tenantA, Guid tenantB)
    {
        await using var connection = await OpenRuntimeAsync();

        Assert.Equal(0, await CountAsync(connection, null, false, $"SELECT count(*) FROM public.\"{table}\""));
        Assert.Equal(0, await CountAsync(connection, tenantA, false, $"SELECT count(*) FROM public.\"{table}\" WHERE \"{tenantColumn}\" = '{tenantB}'"));
        Assert.True(await CountAsync(connection, tenantA, false, $"SELECT count(*) FROM public.\"{table}\" WHERE \"{tenantColumn}\" = '{tenantA}'") > 0);
        Assert.Equal(0, await ExecuteAsync(connection, tenantA, false, $"UPDATE public.\"{table}\" SET \"{tenantColumn}\" = \"{tenantColumn}\" WHERE \"{tenantColumn}\" = '{tenantB}'"));
        Assert.Equal(0, await ExecuteAsync(connection, tenantA, false, $"DELETE FROM public.\"{table}\" WHERE \"{tenantColumn}\" = '{tenantB}'"));

        var move = await DeniedAsync(connection, tenantA, false, $"UPDATE public.\"{table}\" SET \"{tenantColumn}\" = '{tenantB}' WHERE \"{tenantColumn}\" = '{tenantA}'");
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, move.SqlState);

        await CopyForeignRowAsync(connection, table, tenantColumn, tenantB);
        var insert = await DeniedAsync(connection, tenantA, false, await ForeignCopyInsertSqlAsync(connection, table, tenantColumn));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, insert.SqlState);
    }

    private async Task ProveExposureWithoutPolicyAsync(string table)
    {
        foreach (var statement in TenantPolicyConvention.DisableStatements(table)) await fixture.ExecuteAsync(statement);
        try
        {
            await using var connection = await OpenRuntimeAsync();
            Assert.True(await CountAsync(connection, null, false, $"SELECT count(*) FROM public.\"{table}\"") > 0);
        }
        finally
        {
            foreach (var statement in TenantPolicyConvention.EnableStatements(table)) await fixture.ExecuteAsync(statement);
        }
    }

    private static async Task CopyForeignRowAsync(NpgsqlConnection connection, string table, string tenantColumn, Guid foreignTenant)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, null, true);
            await using var command = new NpgsqlCommand($"CREATE TEMP TABLE rls_foreign_copy AS SELECT * FROM public.\"{table}\" WHERE \"{tenantColumn}\" = '{foreignTenant}' LIMIT 1", connection, transaction);
            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    private static async Task<string> ForeignCopyInsertSqlAsync(NpgsqlConnection connection, string table, string tenantColumn)
    {
        var columns = new List<string>();
        var selected = new List<string>();
        await using (var command = new NpgsqlCommand("""
            SELECT attribute.attname,
                   attribute.atttypid::regtype::text,
                   EXISTS (SELECT 1 FROM pg_index index
                           WHERE index.indrelid = relation.oid AND index.indisprimary AND attribute.attnum = ANY(index.indkey))
            FROM pg_attribute attribute
            JOIN pg_class relation ON relation.oid = attribute.attrelid
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = 'public' AND relation.relname = @table
              AND attribute.attnum > 0 AND NOT attribute.attisdropped
            ORDER BY attribute.attnum
            """, connection))
        {
            command.Parameters.AddWithValue("table", table);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var name = reader.GetString(0);
                var type = reader.GetString(1);
                var primaryKey = reader.GetBoolean(2);
                columns.Add($"\"{name}\"");
                selected.Add(primaryKey && name != tenantColumn && type == "uuid" ? "gen_random_uuid()" : $"\"{name}\"");
            }
        }
        return $"INSERT INTO public.\"{table}\" ({string.Join(", ", columns)}) SELECT {string.Join(", ", selected)} FROM rls_foreign_copy";
    }

    private async Task<NpgsqlConnection> OpenRuntimeAsync()
    {
        var builder = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task SetScopeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid? tenant, bool platform, Guid? user = null)
    {
        await using var command = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true), set_config('app.platform_operation', @platform, true), set_config('app.user_id', @user, true)", connection, transaction);
        command.Parameters.AddWithValue("tenant", tenant?.ToString("D") ?? string.Empty);
        command.Parameters.AddWithValue("platform", platform ? "on" : string.Empty);
        command.Parameters.AddWithValue("user", user?.ToString("D") ?? string.Empty);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, Guid? tenant, bool platform, string sql)
    {
        if (tenant is null && !platform)
        {
            await using var plain = new NpgsqlCommand(sql, connection);
            return (long)(await plain.ExecuteScalarAsync())!;
        }
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, platform);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return (long)(await command.ExecuteScalarAsync())!;
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, Guid? tenant, bool platform, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, platform);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static async Task<PostgresException> DeniedAsync(NpgsqlConnection connection, Guid? tenant, bool platform, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, platform);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static async Task<string[]> UserRowsAsync(NpgsqlConnection connection, Guid? user, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, null, false, user);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
            return rows.ToArray();
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static async Task<int> UserExecuteAsync(NpgsqlConnection connection, Guid? user, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, null, false, user);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static async Task<PostgresException> UserDeniedAsync(NpgsqlConnection connection, Guid? user, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, null, false, user);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }
}
