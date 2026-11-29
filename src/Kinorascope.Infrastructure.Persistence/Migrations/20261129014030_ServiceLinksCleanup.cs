using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Online services as plug-ins, step 2 of 2: after <c>ServiceLinks</c> moved the data into the link tables, the old TMDB
    /// columns of <c>tracked_shows</c> and <c>tracked_films</c> go, a film series is unique per service and id, and its id becomes text.
    /// </summary>
    public partial class ServiceLinksCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tracked_films_collection_id",
                table: "tracked_films");

            migrationBuilder.DropIndex(
                name: "ix_film_collections_external_id",
                table: "film_collections");

            migrationBuilder.DropColumn(
                name: "candidates",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "checked_at_utc",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "episodes",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "external_id",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "external_name",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "first_air_date",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "imdb_id",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "last_air_date",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "last_error",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "match_similarity",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "match_state",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "next_episode",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "searched_at_utc",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "status",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "tmdb_data_removed_at_utc",
                table: "tracked_shows");

            migrationBuilder.DropColumn(
                name: "candidates",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "checked_at_utc",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "collection_id",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "collection_name",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "external_id",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "external_title",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "last_error",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "match_similarity",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "match_source",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "match_state",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "media_server_id",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "runtime_minutes",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "searched_at_utc",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "tmdb_data_removed_at_utc",
                table: "tracked_films");

            migrationBuilder.RenameColumn(
                name: "tmdb_data_removed_at_utc",
                table: "film_collections",
                newName: "data_removed_at_utc");

            migrationBuilder.AlterColumn<string>(
                name: "external_id",
                table: "film_collections",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(int),
                oldType: "INTEGER");

            migrationBuilder.CreateIndex(
                name: "ix_film_collections_service_external_id",
                table: "film_collections",
                columns: new[] { "service", "external_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_film_collections_service_external_id",
                table: "film_collections");

            migrationBuilder.RenameColumn(
                name: "data_removed_at_utc",
                table: "film_collections",
                newName: "tmdb_data_removed_at_utc");

            migrationBuilder.AddColumn<string>(
                name: "candidates",
                table: "tracked_shows",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "checked_at_utc",
                table: "tracked_shows",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "episodes",
                table: "tracked_shows",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "external_id",
                table: "tracked_shows",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_name",
                table: "tracked_shows",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "first_air_date",
                table: "tracked_shows",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "imdb_id",
                table: "tracked_shows",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "last_air_date",
                table: "tracked_shows",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_error",
                table: "tracked_shows",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "match_similarity",
                table: "tracked_shows",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "match_state",
                table: "tracked_shows",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "next_episode",
                table: "tracked_shows",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "searched_at_utc",
                table: "tracked_shows",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "tracked_shows",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "tmdb_data_removed_at_utc",
                table: "tracked_shows",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "candidates",
                table: "tracked_films",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "checked_at_utc",
                table: "tracked_films",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "collection_id",
                table: "tracked_films",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "collection_name",
                table: "tracked_films",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "external_id",
                table: "tracked_films",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_title",
                table: "tracked_films",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_error",
                table: "tracked_films",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "match_similarity",
                table: "tracked_films",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "match_source",
                table: "tracked_films",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "match_state",
                table: "tracked_films",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "media_server_id",
                table: "tracked_films",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "runtime_minutes",
                table: "tracked_films",
                type: "INTEGER",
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

            migrationBuilder.AlterColumn<int>(
                name: "external_id",
                table: "film_collections",
                type: "INTEGER",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 64);

            migrationBuilder.CreateIndex(
                name: "ix_tracked_films_collection_id",
                table: "tracked_films",
                column: "collection_id");

            migrationBuilder.CreateIndex(
                name: "ix_film_collections_external_id",
                table: "film_collections",
                column: "external_id",
                unique: true);
        }
    }
}
