using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sentinel.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The incident concurrency token moves from the xmin system column to an explicit "Version" column (PL-04 fix).
    /// xmin also changed when the event publisher bumped LastSequence, so the orchestrator's own events made its
    /// loaded copy stale. xmin is a system column: it is not renamed or dropped, only no longer mapped.
    /// </summary>
    public partial class IncidentVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "Incidents",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Version",
                table: "Incidents");
        }
    }
}
