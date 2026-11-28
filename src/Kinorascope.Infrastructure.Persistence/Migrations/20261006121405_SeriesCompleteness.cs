using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeriesCompleteness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tracked_shows",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    library_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    show_title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    show_year = table.Column<int>(type: "INTEGER", nullable: true),
                    match_state = table.Column<string>(type: "TEXT", nullable: false),
                    external_id = table.Column<int>(type: "INTEGER", nullable: true),
                    external_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    imdb_id = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    match_similarity = table.Column<double>(type: "REAL", nullable: true),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    first_air_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    last_air_date = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    next_episode = table.Column<string>(type: "TEXT", nullable: true),
                    checked_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    is_ignored = table.Column<bool>(type: "INTEGER", nullable: false),
                    ignore_note = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    candidates = table.Column<string>(type: "TEXT", nullable: false),
                    episodes = table.Column<string>(type: "TEXT", nullable: false),
                    ignores = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tracked_shows", x => x.id);
                    table.ForeignKey(
                        name: "fk_tracked_shows_libraries_library_id",
                        column: x => x.library_id,
                        principalTable: "libraries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_tracked_shows_library_id_show_title_show_year",
                table: "tracked_shows",
                columns: new[] { "library_id", "show_title", "show_year" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tracked_shows");
        }
    }
}
