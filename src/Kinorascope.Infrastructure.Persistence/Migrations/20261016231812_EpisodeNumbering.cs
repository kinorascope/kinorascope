using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EpisodeNumbering : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing shows keep comparing by the numbers in the file names, with an empty season table.
            migrationBuilder.AddColumn<string>(
                name: "numbering_mode",
                table: "tracked_shows",
                type: "TEXT",
                nullable: false,
                defaultValue: "FileNumbers");

            migrationBuilder.AddColumn<string>(
                name: "owner_imdb_id",
                table: "tracked_shows",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "season_table",
                table: "tracked_shows",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "numbering_mode",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "owner_imdb_id",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "season_table",
                table: "tracked_shows");
        }
    }
}
