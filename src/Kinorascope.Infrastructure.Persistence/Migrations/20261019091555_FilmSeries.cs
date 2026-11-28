using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FilmSeries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "film_collections",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    external_id = table.Column<int>(type: "INTEGER", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    read_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    is_ignored = table.Column<bool>(type: "INTEGER", nullable: false),
                    ignored_parts = table.Column<string>(type: "TEXT", nullable: false),
                    parts = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_film_collections", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tracked_films",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    film_key = table.Column<string>(type: "TEXT", maxLength: 600, nullable: false),
                    title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    year = table.Column<int>(type: "INTEGER", nullable: true),
                    match_state = table.Column<string>(type: "TEXT", nullable: false),
                    external_id = table.Column<int>(type: "INTEGER", nullable: true),
                    external_title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    match_similarity = table.Column<double>(type: "REAL", nullable: true),
                    collection_id = table.Column<int>(type: "INTEGER", nullable: true),
                    collection_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    checked_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    candidates = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tracked_films", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_film_collections_external_id",
                table: "film_collections",
                column: "external_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tracked_films_collection_id",
                table: "tracked_films",
                column: "collection_id");

            migrationBuilder.CreateIndex(
                name: "ix_tracked_films_film_key",
                table: "tracked_films",
                column: "film_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "film_collections");

            migrationBuilder.DropTable(
                name: "tracked_films");
        }
    }
}
