using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Transcoding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "transcode_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    media_item_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    source_path = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    source_size_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    source_last_write_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    source_summary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    settings = table.Column<string>(type: "TEXT", nullable: false),
                    output_path = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    position = table.Column<int>(type: "INTEGER", nullable: false),
                    state = table.Column<string>(type: "TEXT", nullable: false),
                    queued_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    finished_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    result = table.Column<string>(type: "TEXT", nullable: true),
                    error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    log_path = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    notes = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transcode_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_transcode_entries_media_items_media_item_id",
                        column: x => x.media_item_id,
                        principalTable: "media_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_transcode_entries_media_item_id",
                table: "transcode_entries",
                column: "media_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_transcode_entries_state_position",
                table: "transcode_entries",
                columns: new[] { "state", "position" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "transcode_entries");
        }
    }
}
