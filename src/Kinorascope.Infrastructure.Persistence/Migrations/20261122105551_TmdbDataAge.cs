using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TmdbDataAge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "searched_at_utc",
                table: "tracked_shows",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "tmdb_data_removed_at_utc",
                table: "tracked_shows",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "searched_at_utc",
                table: "tracked_films",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "tmdb_data_removed_at_utc",
                table: "tracked_films",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "tmdb_data_removed_at_utc",
                table: "film_collections",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "searched_at_utc",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "tmdb_data_removed_at_utc",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "searched_at_utc",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "tmdb_data_removed_at_utc",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "tmdb_data_removed_at_utc",
                table: "film_collections");
        }
    }
}
