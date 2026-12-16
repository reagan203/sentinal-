using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ServiceDeliveryAndFailedRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Delivery_CdWorkflow",
                table: "Services",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Delivery_CiWorkflow",
                table: "Services",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Delivery_CodePath",
                table: "Services",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Delivery_DatabaseConnectionName",
                table: "Services",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<List<string>>(
                name: "Delivery_PatchFolders",
                table: "Services",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<string>(
                name: "Delivery_RollbackWorkflow",
                table: "Services",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Delivery_SandboxImage",
                table: "Services",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BaseSha",
                table: "Remediations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Attempt",
                table: "PipelineRuns",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "Repository",
                table: "PipelineRuns",
                type: "character varying(201)",
                maxLength: 201,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FailedDeliveryState",
                table: "Incidents",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            // Until this version these values were built in and meant for the demo service alone.
            migrationBuilder.Sql(
                """
                UPDATE "Services" SET
                    "Delivery_CodePath" = 'demo/PaymentsApi', "Delivery_PatchFolders" = ARRAY['src', 'tests'],
                    "Delivery_SandboxImage" = 'sentinel-sandbox-payments:current', "Delivery_DatabaseConnectionName" = 'Payments',
                    "Delivery_CiWorkflow" = 'payments-ci', "Delivery_CdWorkflow" = 'payments-cd', "Delivery_RollbackWorkflow" = 'rollback.yml'
                WHERE "Name" = 'payments-api';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Delivery_CdWorkflow",
                table: "Services");

            migrationBuilder.DropColumn(
                name: "Delivery_CiWorkflow",
                table: "Services");

            migrationBuilder.DropColumn(
                name: "Delivery_CodePath",
                table: "Services");

            migrationBuilder.DropColumn(
                name: "Delivery_DatabaseConnectionName",
                table: "Services");

            migrationBuilder.DropColumn(
                name: "Delivery_PatchFolders",
                table: "Services");

            migrationBuilder.DropColumn(
                name: "Delivery_RollbackWorkflow",
                table: "Services");

            migrationBuilder.DropColumn(
                name: "Delivery_SandboxImage",
                table: "Services");

            migrationBuilder.DropColumn(
                name: "BaseSha",
                table: "Remediations");

            migrationBuilder.DropColumn(
                name: "Attempt",
                table: "PipelineRuns");

            migrationBuilder.DropColumn(
                name: "Repository",
                table: "PipelineRuns");

            migrationBuilder.DropColumn(
                name: "FailedDeliveryState",
                table: "Incidents");
        }
    }
}
