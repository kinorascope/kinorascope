using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LibrarySizeHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "library_file_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    library_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    old_item_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    new_item_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: false),
                    old_paths = table.Column<string>(type: "TEXT", nullable: false),
                    new_paths = table.Column<string>(type: "TEXT", nullable: false),
                    old_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    new_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    old_codec = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    new_codec = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    detected_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_library_file_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_library_file_changes_libraries_library_id",
                        column: x => x.library_id,
                        principalTable: "libraries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_library_file_changes_media_items_new_item_id",
                        column: x => x.new_item_id,
                        principalTable: "media_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_library_file_changes_media_items_old_item_id",
                        column: x => x.old_item_id,
                        principalTable: "media_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "library_size_snapshots",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    library_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    taken_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    source = table.Column<string>(type: "TEXT", nullable: false),
                    present_items = table.Column<int>(type: "INTEGER", nullable: false),
                    files = table.Column<int>(type: "INTEGER", nullable: false),
                    bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    missing_items = table.Column<int>(type: "INTEGER", nullable: false),
                    drive_root = table.Column<string>(type: "TEXT", maxLength: 260, nullable: true),
                    drive_total_bytes = table.Column<long>(type: "INTEGER", nullable: true),
                    drive_free_bytes = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_library_size_snapshots", x => x.id);
                    table.ForeignKey(
                        name: "fk_library_size_snapshots_libraries_library_id",
                        column: x => x.library_id,
                        principalTable: "libraries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_library_file_changes_detected_at_utc",
                table: "library_file_changes",
                column: "detected_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_library_file_changes_library_id",
                table: "library_file_changes",
                column: "library_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_file_changes_new_item_id",
                table: "library_file_changes",
                column: "new_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_file_changes_old_item_id",
                table: "library_file_changes",
                column: "old_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_size_snapshots_library_id_taken_at_utc",
                table: "library_size_snapshots",
                columns: new[] { "library_id", "taken_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "library_file_changes");

            migrationBuilder.DropTable(
                name: "library_size_snapshots");
        }
    }
}
