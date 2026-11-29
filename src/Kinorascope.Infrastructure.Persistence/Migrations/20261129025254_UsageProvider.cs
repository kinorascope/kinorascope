using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UsageProvider : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "provider",
                table: "ai_usage_records",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "claude-code");

            migrationBuilder.CreateIndex(
                name: "ix_ai_usage_records_provider_started_at_utc",
                table: "ai_usage_records",
                columns: new[] { "provider", "started_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_ai_usage_records_provider_started_at_utc",
                table: "ai_usage_records");

            migrationBuilder.DropColumn(
                name: "provider",
                table: "ai_usage_records");
        }
    }
}
