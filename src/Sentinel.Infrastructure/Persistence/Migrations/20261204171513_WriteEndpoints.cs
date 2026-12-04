using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WriteEndpoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Approvals_RemediationId",
                table: "Approvals");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RollbackDispatchedAt",
                table: "Remediations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RollbackEnvironment",
                table: "Remediations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RollbackTargetDeploymentId",
                table: "Remediations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Remediations_RollbackTargetDeploymentId",
                table: "Remediations",
                column: "RollbackTargetDeploymentId");

            migrationBuilder.CreateIndex(
                name: "IX_Approvals_RemediationId",
                table: "Approvals",
                column: "RemediationId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Remediations_Deployments_RollbackTargetDeploymentId",
                table: "Remediations",
                column: "RollbackTargetDeploymentId",
                principalTable: "Deployments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Remediations_Deployments_RollbackTargetDeploymentId",
                table: "Remediations");

            migrationBuilder.DropIndex(
                name: "IX_Remediations_RollbackTargetDeploymentId",
                table: "Remediations");

            migrationBuilder.DropIndex(
                name: "IX_Approvals_RemediationId",
                table: "Approvals");

            migrationBuilder.DropColumn(
                name: "RollbackDispatchedAt",
                table: "Remediations");

            migrationBuilder.DropColumn(
                name: "RollbackEnvironment",
                table: "Remediations");

            migrationBuilder.DropColumn(
                name: "RollbackTargetDeploymentId",
                table: "Remediations");

            migrationBuilder.CreateIndex(
                name: "IX_Approvals_RemediationId",
                table: "Approvals",
                column: "RemediationId");
        }
    }
}
