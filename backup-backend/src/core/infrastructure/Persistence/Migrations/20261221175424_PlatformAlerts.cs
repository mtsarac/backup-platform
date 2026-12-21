using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "platform_alert_conditions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SubjectKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubjectName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Activations = table.Column<int>(type: "integer", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Notified = table.Column<bool>(type: "boolean", nullable: false),
                    NotifiedSeverity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastNotifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SuppressedCount = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_alert_conditions", x => x.Id);
                    table.CheckConstraint("ck_platform_alert_conditions_activations", "\"Activations\" >= 0 AND \"Sequence\" >= 0 AND \"SuppressedCount\" >= 0");
                    table.CheckConstraint("ck_platform_alert_conditions_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_platform_alert_conditions_key", "length(\"Key\") BETWEEN 1 AND 200");
                    table.CheckConstraint("ck_platform_alert_conditions_kind", "\"Kind\" IN ('AreaCapacity','SilentAgents')");
                    table.CheckConstraint("ck_platform_alert_conditions_severity", "\"Severity\" IN ('Info','Warning','Critical') AND \"NotifiedSeverity\" IN ('Info','Warning','Critical')");
                    table.CheckConstraint("ck_platform_alert_conditions_state", "\"State\" IN ('Active','Resolved')");
                });

            migrationBuilder.CreateTable(
                name: "platform_alert_deliveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConditionKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EventKey = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    Recipient = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Transport = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Body = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LeaseOwner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    LeaseExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_alert_deliveries", x => x.Id);
                    table.CheckConstraint("ck_platform_alert_deliveries_attempts", "\"AttemptCount\" >= 0");
                    table.CheckConstraint("ck_platform_alert_deliveries_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_platform_alert_deliveries_severity", "\"Severity\" IN ('Info','Warning','Critical')");
                    table.CheckConstraint("ck_platform_alert_deliveries_state", "(\"Status\" = 'Pending' AND \"NextAttemptAt\" IS NOT NULL AND \"LeaseOwner\" IS NULL AND \"CompletedAt\" IS NULL) OR (\"Status\" = 'InProgress' AND \"LeaseOwner\" IS NOT NULL AND \"LeaseExpiresAt\" IS NOT NULL AND \"CompletedAt\" IS NULL) OR (\"Status\" IN ('Sent','Failed','Suppressed','Cancelled') AND \"NextAttemptAt\" IS NULL AND \"LeaseOwner\" IS NULL AND \"CompletedAt\" IS NOT NULL)");
                    table.CheckConstraint("ck_platform_alert_deliveries_status", "\"Status\" IN ('Pending','InProgress','Sent','Failed','Suppressed','Cancelled')");
                    table.CheckConstraint("ck_platform_alert_deliveries_transport", "\"Transport\" IN ('email')");
                });

            migrationBuilder.CreateTable(
                name: "platform_alert_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    ReminderHours = table.Column<int>(type: "integer", nullable: false),
                    HourlyCap = table.Column<int>(type: "integer", nullable: false),
                    RecoveryNotificationsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_alert_settings", x => x.Id);
                    table.CheckConstraint("ck_platform_alert_settings_ranges", "\"ReminderHours\" BETWEEN 0 AND 168 AND \"HourlyCap\" BETWEEN 1 AND 200");
                    table.CheckConstraint("ck_platform_alert_settings_singleton", "\"Id\" = 1");
                });

            migrationBuilder.CreateIndex(
                name: "ix_platform_alert_conditions_resolved",
                table: "platform_alert_conditions",
                column: "ResolvedAt");

            migrationBuilder.CreateIndex(
                name: "ix_platform_alert_conditions_state",
                table: "platform_alert_conditions",
                columns: new[] { "Kind", "State" });

            migrationBuilder.CreateIndex(
                name: "ux_platform_alert_conditions_key",
                table: "platform_alert_conditions",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_platform_alert_deliveries_cap",
                table: "platform_alert_deliveries",
                columns: new[] { "Transport", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "ix_platform_alert_deliveries_created",
                table: "platform_alert_deliveries",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "ix_platform_alert_deliveries_due",
                table: "platform_alert_deliveries",
                column: "NextAttemptAt",
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_platform_alert_deliveries_lease",
                table: "platform_alert_deliveries",
                column: "LeaseExpiresAt",
                filter: "\"Status\" = 'InProgress'");

            migrationBuilder.CreateIndex(
                name: "ux_platform_alert_deliveries_key",
                table: "platform_alert_deliveries",
                column: "IdempotencyKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "platform_alert_conditions");

            migrationBuilder.DropTable(
                name: "platform_alert_deliveries");

            migrationBuilder.DropTable(
                name: "platform_alert_settings");
        }
    }
}
