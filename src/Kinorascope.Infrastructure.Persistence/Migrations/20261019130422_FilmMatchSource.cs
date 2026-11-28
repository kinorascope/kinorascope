using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <summary>Stores where a film's TMDB match came from (search / Plex / the user) and Plex's id it was matched from or tried with.</summary>
    public partial class FilmMatchSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "match_source",
                table: "tracked_films",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Search");

            migrationBuilder.AddColumn<string>(
                name: "media_server_id",
                table: "tracked_films",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            // The user's decisions so far (confirmed, not on TMDB) are the user's.
            migrationBuilder.Sql("UPDATE tracked_films SET match_source = 'Owner' WHERE match_state IN ('Confirmed', 'NotListed');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "match_source",
                table: "tracked_films");

            migrationBuilder.DropColumn(
                name: "media_server_id",
                table: "tracked_films");
        }
    }
}
