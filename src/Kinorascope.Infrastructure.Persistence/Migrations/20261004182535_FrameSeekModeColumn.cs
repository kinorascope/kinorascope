using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FrameSeekModeColumn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "seek_mode",
                table: "frame_samples",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Fast");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "seek_mode",
                table: "frame_samples");
        }
    }
}
