using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <summary>The media files' health records and TMDB's film runtimes.</summary>
    public partial class FileHealth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "runtime_minutes",
                table: "tracked_films",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "file_health",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    file_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    item_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    checked_size_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    checked_last_write_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    checked_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    level = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    last_error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    findings = table.Column<string>(type: "TEXT", nullable: false),
                    ignored = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_file_health", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_file_health_file_id",
                table: "file_health",
                column: "file_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_file_health_item_id",
                table: "file_health",
                column: "item_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "file_health");

            migrationBuilder.DropColumn(
                name: "runtime_minutes",
                table: "tracked_films");
        }
    }
}
