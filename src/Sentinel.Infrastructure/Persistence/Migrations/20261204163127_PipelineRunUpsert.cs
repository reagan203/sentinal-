using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sentinel.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PipelineRunUpsert : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PipelineRuns_ExternalRunId",
                table: "PipelineRuns");

            migrationBuilder.AddColumn<string>(
                name: "MergeCommitSha",
                table: "Remediations",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Remediations_BranchName",
                table: "Remediations",
                column: "BranchName");

            migrationBuilder.CreateIndex(
                name: "IX_Remediations_MergeCommitSha",
                table: "Remediations",
                column: "MergeCommitSha");

            migrationBuilder.CreateIndex(
                name: "IX_PipelineRuns_ExternalRunId_Job",
                table: "PipelineRuns",
                columns: new[] { "ExternalRunId", "Job" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_PipelineRuns_Status",
                table: "PipelineRuns",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Remediations_BranchName",
                table: "Remediations");

            migrationBuilder.DropIndex(
                name: "IX_Remediations_MergeCommitSha",
                table: "Remediations");

            migrationBuilder.DropIndex(
                name: "IX_PipelineRuns_ExternalRunId_Job",
                table: "PipelineRuns");

            migrationBuilder.DropIndex(
                name: "IX_PipelineRuns_Status",
                table: "PipelineRuns");

            migrationBuilder.DropColumn(
                name: "MergeCommitSha",
                table: "Remediations");

            migrationBuilder.CreateIndex(
                name: "IX_PipelineRuns_ExternalRunId",
                table: "PipelineRuns",
                column: "ExternalRunId");
        }
    }
}
