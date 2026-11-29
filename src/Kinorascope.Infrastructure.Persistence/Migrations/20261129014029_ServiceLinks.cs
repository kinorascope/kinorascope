using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Online services as plug-ins, step 1 of 2: the links of the tracked shows and films to every service get their own tables,
    /// and today's TMDB-shaped data moves into them — every show and film keeps its TMDB match, candidates, facts, times and the user's
    /// decisions as a <c>tmdb</c> link, a film's Plex key becomes a <c>plex</c> link, a film series' ids become text. Nothing is dropped
    /// here; <c>ServiceLinksCleanup</c> drops the old columns afterwards (two migrations, so the data is moved before any table is rebuilt).
    /// Written by hand — it has no target model of its own (no table is rebuilt in it).
    /// </summary>
    [DbContext(typeof(KinorascopeDbContext))]
    [Migration("20261129014029_ServiceLinks")]
    public partial class ServiceLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tracked_film_links",
                columns: table => new
                {
                    service = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    tracked_film_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    facts = table.Column<string>(type: "TEXT", nullable: true),
                    candidates = table.Column<string>(type: "TEXT", nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    source = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    external_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    similarity = table.Column<double>(type: "REAL", nullable: true),
                    searched_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    checked_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    data_removed_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tracked_film_links", x => new { x.tracked_film_id, x.service });
                    table.ForeignKey(
                        name: "fk_tracked_film_links_tracked_films_tracked_film_id",
                        column: x => x.tracked_film_id,
                        principalTable: "tracked_films",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tracked_show_links",
                columns: table => new
                {
                    service = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    tracked_show_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    facts = table.Column<string>(type: "TEXT", nullable: true),
                    candidates = table.Column<string>(type: "TEXT", nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    source = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    external_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    similarity = table.Column<double>(type: "REAL", nullable: true),
                    searched_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    checked_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    data_removed_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tracked_show_links", x => new { x.tracked_show_id, x.service });
                    table.ForeignKey(
                        name: "fk_tracked_show_links_tracked_shows_tracked_show_id",
                        column: x => x.tracked_show_id,
                        principalTable: "tracked_shows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddColumn<string>(
                name: "service",
                table: "film_collections",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "tmdb");

            // Every show's TMDB match, candidates (re-keyed: externalId → id as text, firstAirYear → year) and facts (status, dates, next
            // episode, episodes — present exactly when the show was read, i.e. checked_at_utc is set) become its tmdb link. A confirmed or
            // not-listed match is the user's decision (Owner).
            migrationBuilder.Sql("""
                INSERT INTO tracked_show_links (tracked_show_id, service, state, source, external_id, name, similarity, candidates, facts,
                    searched_at_utc, checked_at_utc, last_error, data_removed_at_utc, created_at_utc, updated_at_utc)
                SELECT s.id, 'tmdb', s.match_state,
                    CASE WHEN s.match_state IN ('Confirmed', 'NotListed') THEN 'Owner' ELSE 'Search' END,
                    CAST(s.external_id AS TEXT), s.external_name, s.match_similarity,
                    COALESCE((SELECT json_group_array(json_object(
                                  'id', CAST(json_extract(c.value, '$.externalId') AS TEXT),
                                  'name', json_extract(c.value, '$.name'),
                                  'year', json_extract(c.value, '$.firstAirYear'),
                                  'similarity', json_extract(c.value, '$.similarity')) ORDER BY c.key)
                              FROM json_each(s.candidates) AS c), '[]'),
                    CASE WHEN s.checked_at_utc IS NULL THEN NULL ELSE json_object(
                        'imdbId', s.imdb_id,
                        'status', s.status,
                        'firstAirDate', s.first_air_date,
                        'lastAirDate', s.last_air_date,
                        'next', json(s.next_episode),
                        'episodes', json(COALESCE(s.episodes, '[]'))) END,
                    s.searched_at_utc, s.checked_at_utc, s.last_error, s.tmdb_data_removed_at_utc, s.created_at_utc, s.updated_at_utc
                FROM tracked_shows AS s;
                """);

            // Every film's TMDB match (its source kept), candidates (externalId → id as text, title → name) and details (the series' id as
            // text, its name, the runtime) become its tmdb link; its Plex key becomes a plex link.
            migrationBuilder.Sql("""
                INSERT INTO tracked_film_links (tracked_film_id, service, state, source, external_id, name, similarity, candidates, facts,
                    searched_at_utc, checked_at_utc, last_error, data_removed_at_utc, created_at_utc, updated_at_utc)
                SELECT f.id, 'tmdb', f.match_state, f.match_source,
                    CAST(f.external_id AS TEXT), f.external_title, f.match_similarity,
                    COALESCE((SELECT json_group_array(json_object(
                                  'id', CAST(json_extract(c.value, '$.externalId') AS TEXT),
                                  'name', json_extract(c.value, '$.title'),
                                  'year', json_extract(c.value, '$.year'),
                                  'similarity', json_extract(c.value, '$.similarity')) ORDER BY c.key)
                              FROM json_each(f.candidates) AS c), '[]'),
                    CASE WHEN f.collection_id IS NULL AND f.collection_name IS NULL AND f.runtime_minutes IS NULL THEN NULL ELSE json_object(
                        'seriesId', CAST(f.collection_id AS TEXT),
                        'seriesName', f.collection_name,
                        'runtimeMinutes', f.runtime_minutes) END,
                    f.searched_at_utc, f.checked_at_utc, f.last_error, f.tmdb_data_removed_at_utc, f.created_at_utc, f.updated_at_utc
                FROM tracked_films AS f;

                INSERT INTO tracked_film_links (tracked_film_id, service, state, source, external_id, name, similarity, candidates, facts,
                    searched_at_utc, checked_at_utc, last_error, data_removed_at_utc, created_at_utc, updated_at_utc)
                SELECT f.id, 'plex', 'Matched', 'MediaServer', f.media_server_id, NULL, NULL, '[]', NULL,
                    NULL, NULL, NULL, NULL, f.created_at_utc, f.updated_at_utc
                FROM tracked_films AS f
                WHERE f.media_server_id IS NOT NULL;
                """);

            // A film series belongs to TMDB; its films' ids and the ignored films become text.
            migrationBuilder.Sql("""
                UPDATE film_collections SET service = 'tmdb' WHERE service IS NULL OR service = '';
                UPDATE film_collections SET
                    parts = COALESCE((SELECT json_group_array(json_object(
                                          'id', CAST(json_extract(p.value, '$.externalId') AS TEXT),
                                          'title', json_extract(p.value, '$.title'),
                                          'releaseDate', json_extract(p.value, '$.releaseDate')) ORDER BY p.key)
                                      FROM json_each(film_collections.parts) AS p), '[]'),
                    ignored_parts = COALESCE((SELECT json_group_array(CAST(i.value AS TEXT) ORDER BY i.key)
                                              FROM json_each(film_collections.ignored_parts) AS i), '[]');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The old columns come back with ServiceLinksCleanup's Down (empty); the data lives on only in the backup made before the
            // migration (DatabaseInitializer) — a downgrade is never done by the app.
            migrationBuilder.DropTable(name: "tracked_film_links");
            migrationBuilder.DropTable(name: "tracked_show_links");
            migrationBuilder.DropColumn(name: "service", table: "film_collections");
        }
    }
}
