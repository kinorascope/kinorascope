using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CaptureRejections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing analyses: an empty JSON list (an empty string would not deserialize).
            migrationBuilder.AddColumn<string>(
                name: "capture_rejections",
                table: "quality_analyses",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            // Frames captured before the keyframe check existed were fast-seeked without verifying the index: mark them
            // Unknown instead of Fast so they never read as "index healthy".
            migrationBuilder.Sql(
                "UPDATE frame_samples SET seek_mode = 'Unknown' WHERE seek_mode = 'Fast' AND captured_at_utc < '2026-10-04 18:27:00';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE frame_samples SET seek_mode = 'Fast' WHERE seek_mode = 'Unknown';");

            migrationBuilder.DropColumn(
                name: "capture_rejections",
                table: "quality_analyses");
        }
    }
}
