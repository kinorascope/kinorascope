using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BitrateProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bitrate_profiles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    file_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    item_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    role = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    measured_size_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    measured_last_write_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    measured_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    took = table.Column<long>(type: "INTEGER", nullable: false),
                    detail = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    video_stream_index = table.Column<int>(type: "INTEGER", nullable: false),
                    start_seconds = table.Column<double>(type: "REAL", nullable: false),
                    video_codec = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    width = table.Column<int>(type: "INTEGER", nullable: false),
                    height = table.Column<int>(type: "INTEGER", nullable: false),
                    is_hdr = table.Column<bool>(type: "INTEGER", nullable: false),
                    frame_rate = table.Column<double>(type: "REAL", nullable: false),
                    frame_count = table.Column<long>(type: "INTEGER", nullable: false),
                    key_frames = table.Column<long>(type: "INTEGER", nullable: false),
                    duration_seconds = table.Column<double>(type: "REAL", nullable: false),
                    video_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    video = table.Column<byte[]>(type: "BLOB", nullable: false),
                    audio = table.Column<byte[]>(type: "BLOB", nullable: false),
                    stored_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    tracks = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bitrate_profiles", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bitrate_profiles_file_id",
                table: "bitrate_profiles",
                column: "file_id");

            migrationBuilder.CreateIndex(
                name: "ix_bitrate_profiles_item_id",
                table: "bitrate_profiles",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_bitrate_profiles_path",
                table: "bitrate_profiles",
                column: "path");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bitrate_profiles");
        }
    }
}
