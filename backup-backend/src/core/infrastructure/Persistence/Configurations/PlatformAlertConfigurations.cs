using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Infrastructure.Persistence.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BackupPlatform.Infrastructure.Persistence.Configurations;

internal sealed class PlatformAlertConditionConfiguration : IEntityTypeConfiguration<PlatformAlertCondition>
{
    public void Configure(EntityTypeBuilder<PlatformAlertCondition> builder)
    {
        builder.ToTable("platform_alert_conditions", table =>
        {
            table.HasCheckConstraint("ck_platform_alert_conditions_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_platform_alert_conditions_key", $"length(\"Key\") BETWEEN 1 AND {PlatformAlertCondition.MaximumKeyLength}");
            table.HasCheckConstraint("ck_platform_alert_conditions_kind", "\"Kind\" IN ('AreaCapacity','SilentAgents','CertificateExpiry')");
            table.HasCheckConstraint("ck_platform_alert_conditions_state", "\"State\" IN ('Active','Resolved')");
            table.HasCheckConstraint("ck_platform_alert_conditions_severity", $"\"Severity\" IN ({NotificationMapping.Severities}) AND \"NotifiedSeverity\" IN ({NotificationMapping.Severities})");
            table.HasCheckConstraint("ck_platform_alert_conditions_activations", "\"Activations\" >= 0 AND \"Sequence\" >= 0 AND \"SuppressedCount\" >= 0");
        });
        builder.HasKey(condition => condition.Id);
        builder.Property(condition => condition.Id).ValueGeneratedNever();
        builder.Property<uint>("xmin").IsRowVersion();
        builder.Property(condition => condition.Key).HasMaxLength(PlatformAlertCondition.MaximumKeyLength).IsRequired();
        builder.Property(condition => condition.Kind).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(condition => condition.SubjectKind).HasMaxLength(32).IsRequired();
        builder.Property(condition => condition.SubjectName).HasMaxLength(PlatformAlertCondition.MaximumSubjectLength).IsRequired();
        builder.Property(condition => condition.Severity).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(condition => condition.NotifiedSeverity).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(condition => condition.State).HasConversion<string>().HasMaxLength(16).IsRequired();
        foreach (var name in new[] { nameof(PlatformAlertCondition.FirstSeenAt), nameof(PlatformAlertCondition.LastObservedAt),
                     nameof(PlatformAlertCondition.LastNotifiedAt), nameof(PlatformAlertCondition.ResolvedAt) })
            builder.Property(name).HasColumnType("timestamp with time zone");
        builder.HasIndex(condition => condition.Key).IsUnique().HasDatabaseName("ux_platform_alert_conditions_key");
        builder.HasIndex(condition => new { condition.Kind, condition.State }).HasDatabaseName("ix_platform_alert_conditions_state");
        builder.HasIndex(condition => condition.ResolvedAt).HasDatabaseName("ix_platform_alert_conditions_resolved");
    }
}

internal sealed class PlatformAlertDeliveryConfiguration : IEntityTypeConfiguration<PlatformAlertDelivery>
{
    public void Configure(EntityTypeBuilder<PlatformAlertDelivery> builder)
    {
        builder.ToTable("platform_alert_deliveries", table =>
        {
            table.HasCheckConstraint("ck_platform_alert_deliveries_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("ck_platform_alert_deliveries_status", $"\"Status\" IN ({NotificationMapping.Statuses})");
            table.HasCheckConstraint("ck_platform_alert_deliveries_severity", $"\"Severity\" IN ({NotificationMapping.Severities})");
            table.HasCheckConstraint("ck_platform_alert_deliveries_transport", "\"Transport\" IN ('email','webhook')");
            table.HasCheckConstraint("ck_platform_alert_deliveries_attempts", "\"AttemptCount\" >= 0");
            table.HasCheckConstraint("ck_platform_alert_deliveries_state",
                "(\"Status\" = 'Pending' AND \"NextAttemptAt\" IS NOT NULL AND \"LeaseOwner\" IS NULL AND \"CompletedAt\" IS NULL) OR " +
                "(\"Status\" = 'InProgress' AND \"LeaseOwner\" IS NOT NULL AND \"LeaseExpiresAt\" IS NOT NULL AND \"CompletedAt\" IS NULL) OR " +
                "(\"Status\" IN ('Sent','Failed','Suppressed','Cancelled') AND \"NextAttemptAt\" IS NULL AND \"LeaseOwner\" IS NULL AND \"CompletedAt\" IS NOT NULL)");
        });
        builder.HasKey(delivery => delivery.Id);
        builder.Property(delivery => delivery.Id).ValueGeneratedNever();
        builder.Property<uint>("xmin").IsRowVersion();
        builder.Property(delivery => delivery.ConditionKey).HasMaxLength(PlatformAlertCondition.MaximumKeyLength).IsRequired();
        builder.Property(delivery => delivery.EventKey).HasMaxLength(PlatformAlertCondition.MaximumKeyLength + 40).IsRequired();
        builder.Property(delivery => delivery.Recipient).HasMaxLength(PlatformAlertDelivery.MaximumRecipientLength).IsRequired();
        builder.Property(delivery => delivery.Transport).HasMaxLength(16).IsRequired();
        builder.Property(delivery => delivery.IdempotencyKey).HasMaxLength(PlatformAlertDelivery.MaximumIdempotencyKeyLength).IsRequired();
        builder.Property(delivery => delivery.Title).HasMaxLength(PlatformAlertDelivery.MaximumSubjectLength).IsRequired();
        builder.Property(delivery => delivery.Body).HasMaxLength(PlatformAlertDelivery.MaximumBodyLength).IsRequired();
        builder.Property(delivery => delivery.Severity).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(delivery => delivery.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(delivery => delivery.ErrorCode).HasMaxLength(64);
        builder.Property(delivery => delivery.LeaseOwner).HasMaxLength(128);
        foreach (var name in new[] { nameof(PlatformAlertDelivery.NextAttemptAt), nameof(PlatformAlertDelivery.LeaseExpiresAt),
                     nameof(PlatformAlertDelivery.LastAttemptAt), nameof(PlatformAlertDelivery.SentAt),
                     nameof(PlatformAlertDelivery.CompletedAt), nameof(PlatformAlertDelivery.CreatedAt), nameof(PlatformAlertDelivery.UpdatedAt) })
            builder.Property(name).HasColumnType("timestamp with time zone");
        builder.HasIndex(delivery => delivery.IdempotencyKey).IsUnique().HasDatabaseName("ux_platform_alert_deliveries_key");
        builder.HasIndex(delivery => delivery.NextAttemptAt).HasDatabaseName("ix_platform_alert_deliveries_due").HasFilter("\"Status\" = 'Pending'");
        builder.HasIndex(delivery => delivery.LeaseExpiresAt).HasDatabaseName("ix_platform_alert_deliveries_lease").HasFilter("\"Status\" = 'InProgress'");
        builder.HasIndex(delivery => new { delivery.Transport, delivery.CreatedAt }).HasDatabaseName("ix_platform_alert_deliveries_cap");
        builder.HasIndex(delivery => delivery.CreatedAt).HasDatabaseName("ix_platform_alert_deliveries_created");
    }
}

internal sealed class PlatformAlertSettingsConfiguration : IEntityTypeConfiguration<PlatformAlertSettings>
{
    public void Configure(EntityTypeBuilder<PlatformAlertSettings> builder)
    {
        builder.ToTable("platform_alert_settings", table =>
        {
            table.HasCheckConstraint("ck_platform_alert_settings_singleton", "\"Id\" = 1");
            table.HasCheckConstraint("ck_platform_alert_settings_ranges",
                $"\"ReminderHours\" BETWEEN {PlatformAlertSettings.MinimumReminderHours} AND {PlatformAlertSettings.MaximumReminderHours} AND " +
                $"\"HourlyCap\" BETWEEN {PlatformAlertSettings.MinimumHourlyCap} AND {PlatformAlertSettings.MaximumHourlyCap}");
        });
        builder.HasKey(settings => settings.Id);
        builder.Property(settings => settings.Id).ValueGeneratedNever();
        builder.Property(settings => settings.ReminderHours).IsRequired();
        builder.Property(settings => settings.HourlyCap).IsRequired();
        builder.Property(settings => settings.RecoveryNotificationsEnabled).IsRequired();
        builder.Property(settings => settings.UpdatedBy).HasConversion<UserIdConverter>().HasColumnType("uuid").IsRequired();
        builder.Property(settings => settings.UpdatedAt).HasColumnType("timestamp with time zone").IsRequired();
    }
}

internal sealed class PlatformFailedRunDigestStateConfiguration : IEntityTypeConfiguration<PlatformFailedRunDigestState>
{
    public void Configure(EntityTypeBuilder<PlatformFailedRunDigestState> builder)
    {
        builder.ToTable("platform_failed_run_digest_state", table => table.HasCheckConstraint("ck_platform_failed_run_digest_state_singleton", "\"Id\" = 1"));
        builder.HasKey(state => state.Id);
        builder.Property(state => state.Id).ValueGeneratedNever();
        builder.Property(state => state.WatermarkAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(state => state.LastDigestAt).HasColumnType("timestamp with time zone");
    }
}

internal sealed class PlatformFailedRunDigestEntryConfiguration : IEntityTypeConfiguration<PlatformFailedRunDigestEntry>
{
    public void Configure(EntityTypeBuilder<PlatformFailedRunDigestEntry> builder)
    {
        builder.ToTable("platform_failed_run_digest_entries");
        builder.HasKey(entry => new { entry.RunId, entry.TerminalStatus });
        builder.Property(entry => entry.RunId).ValueGeneratedNever();
        builder.Property(entry => entry.TerminalStatus).HasConversion<int>();
        builder.Property(entry => entry.CompletedAt).HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(entry => entry.DigestKey).HasMaxLength(PlatformFailedRunDigestEntry.MaximumDigestKeyLength).IsRequired();
        builder.HasIndex(entry => entry.CompletedAt).HasDatabaseName("ix_platform_failed_run_digest_entries_completed");
        builder.HasIndex(entry => entry.DigestKey).HasDatabaseName("ix_platform_failed_run_digest_entries_digest");
    }
}
