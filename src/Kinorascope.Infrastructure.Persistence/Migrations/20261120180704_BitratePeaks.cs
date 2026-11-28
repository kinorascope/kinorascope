using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BitratePeaks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "highest_kbps",
                table: "bitrate_profiles",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "weakest_minute_kbps",
                table: "bitrate_profiles",
                type: "REAL",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "highest_kbps",
                table: "bitrate_profiles");

            migrationBuilder.DropColumn(
                name: "weakest_minute_kbps",
                table: "bitrate_profiles");
        }
    }
}
