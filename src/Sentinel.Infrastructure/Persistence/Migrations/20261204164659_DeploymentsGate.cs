using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeploymentsGate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DeploymentVerifications_DeploymentId",
                table: "DeploymentVerifications");

            migrationBuilder.AddColumn<long>(
                name: "ExternalRunId",
                table: "Deployments",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RemediationId",
                table: "Deployments",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeploymentVerifications_DeploymentId_Verdict",
                table: "DeploymentVerifications",
                column: "DeploymentId",
                unique: true,
                filter: "\"Result\" <> 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_ExternalRunId_EnvironmentId",
                table: "Deployments",
                columns: new[] { "ExternalRunId", "EnvironmentId" },
                unique: true,
                filter: "\"ExternalRunId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_RemediationId",
                table: "Deployments",
                column: "RemediationId");

            migrationBuilder.AddForeignKey(
                name: "FK_Deployments_Remediations_RemediationId",
                table: "Deployments",
                column: "RemediationId",
                principalTable: "Remediations",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Deployments_Remediations_RemediationId",
                table: "Deployments");

            migrationBuilder.DropIndex(
                name: "IX_DeploymentVerifications_DeploymentId_Verdict",
                table: "DeploymentVerifications");

            migrationBuilder.DropIndex(
                name: "IX_Deployments_ExternalRunId_EnvironmentId",
                table: "Deployments");

            migrationBuilder.DropIndex(
                name: "IX_Deployments_RemediationId",
                table: "Deployments");

            migrationBuilder.DropColumn(
                name: "ExternalRunId",
                table: "Deployments");

            migrationBuilder.DropColumn(
                name: "RemediationId",
                table: "Deployments");

            migrationBuilder.CreateIndex(
                name: "IX_DeploymentVerifications_DeploymentId",
                table: "DeploymentVerifications",
                column: "DeploymentId");
        }
    }
}
