using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountsAndServiceRepository : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DisabledAt",
                table: "Users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MustChangePassword",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "TokenVersion",
                table: "Users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "RepositoryId",
                table: "Services",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Services_RepositoryId",
                table: "Services",
                column: "RepositoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_Services_Repositories_RepositoryId",
                table: "Services",
                column: "RepositoryId",
                principalTable: "Repositories",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // Services registered before this version were never given detection rules, so nothing watched them.
            migrationBuilder.Sql(
                """
                INSERT INTO "DetectionRules" ("Id", "ServiceId", "Kind", "Threshold", "MinRequests", "Windows", "Enabled")
                SELECT gen_random_uuid(), s."Id", d.kind, d.threshold, d.min_requests, 2, true
                FROM "Services" s
                CROSS JOIN (VALUES ('ErrorRate', 0.10::double precision, 100), ('LatencyP95', 2000, 0), ('PoolUsage', 0.90, 0)) AS d(kind, threshold, min_requests)
                WHERE NOT EXISTS (SELECT 1 FROM "DetectionRules" r WHERE r."ServiceId" = s."Id");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Services_Repositories_RepositoryId",
                table: "Services");

            migrationBuilder.DropIndex(
                name: "IX_Services_RepositoryId",
                table: "Services");

            migrationBuilder.DropColumn(
                name: "DisabledAt",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "MustChangePassword",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "TokenVersion",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "RepositoryId",
                table: "Services");
        }
    }
}
