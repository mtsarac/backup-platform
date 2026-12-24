using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentCertificateExpiry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CertificateExpiresAt",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CertificateRecordedAt",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_agents_certificate_expiry",
                table: "agents",
                sql: "(\"CertificateExpiresAt\" IS NULL) = (\"CertificateRecordedAt\" IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_agents_certificate_expiry",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "CertificateExpiresAt",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "CertificateRecordedAt",
                table: "agents");
        }
    }
}
