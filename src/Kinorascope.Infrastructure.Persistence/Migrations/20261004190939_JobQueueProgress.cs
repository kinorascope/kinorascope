using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobQueueProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_queue_entries_analysis_job_id",
                table: "queue_entries");

            migrationBuilder.AddColumn<int>(
                name: "completed_stages",
                table: "queue_entries",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "outcome",
                table: "queue_entries",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_queue_entries_analysis_job_id_state",
                table: "queue_entries",
                columns: new[] { "analysis_job_id", "state" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_queue_entries_analysis_job_id_state",
                table: "queue_entries");

            migrationBuilder.DropColumn(
                name: "completed_stages",
                table: "queue_entries");

            migrationBuilder.DropColumn(
                name: "outcome",
                table: "queue_entries");

            migrationBuilder.CreateIndex(
                name: "ix_queue_entries_analysis_job_id",
                table: "queue_entries",
                column: "analysis_job_id");
        }
    }
}
