using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PendingAgentCertificateExpiry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PendingCertificateCredentialId",
                table: "agents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PendingCertificateExpiresAt",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PendingCertificateRecordedAt",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_agents_pending_certificate_expiry",
                table: "agents",
                sql: "(\"PendingCertificateExpiresAt\" IS NULL) = (\"PendingCertificateRecordedAt\" IS NULL) AND (\"PendingCertificateExpiresAt\" IS NULL) = (\"PendingCertificateCredentialId\" IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_agents_pending_certificate_expiry",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "PendingCertificateCredentialId",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "PendingCertificateExpiresAt",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "PendingCertificateRecordedAt",
                table: "agents");
        }
    }
}
