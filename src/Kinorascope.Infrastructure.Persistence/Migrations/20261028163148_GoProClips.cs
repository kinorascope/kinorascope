using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <summary>What a queue entry's source is — a film or a GoPro clip; every earlier entry is a film.</summary>
    public partial class GoProClips : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "transcode_entries",
                type: "TEXT",
                maxLength: 10,
                nullable: false,
                defaultValue: "Film");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "kind",
                table: "transcode_entries");
        }
    }
}
