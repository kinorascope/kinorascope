using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AnalysisRecordsAndProvisionalWeights : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "metrics_evaluation",
                table: "quality_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "score_breakdown",
                table: "quality_analyses",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "dynamic_range_mean",
                table: "media_items",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "luma_minimum_lowest",
                table: "media_items",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "trace",
                table: "ai_usage_records",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_ai_usage_records_media_item_id",
                table: "ai_usage_records",
                column: "media_item_id");

            // SD provisional weights 0.70/0.30 -> 0.85/0.15 (the local metrics agree less with the AI than assumed). Only libraries that still use the old
            // default are changed; custom weights stay. Scores are recomputed afterwards with `Kinorascope.Probe rescore all`.
            migrationBuilder.Sql(
                "UPDATE libraries SET weight_provisional_technical = 0.85, weight_provisional_metrics = 0.15 " +
                "WHERE abs(weight_provisional_technical - 0.70) < 0.0001 AND abs(weight_provisional_metrics - 0.30) < 0.0001;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE libraries SET weight_provisional_technical = 0.70, weight_provisional_metrics = 0.30 " +
                "WHERE abs(weight_provisional_technical - 0.85) < 0.0001 AND abs(weight_provisional_metrics - 0.15) < 0.0001 " +
                "AND abs(weight_ai - 0.70) < 0.0001;");

            migrationBuilder.DropIndex(
                name: "ix_ai_usage_records_media_item_id",
                table: "ai_usage_records");

            migrationBuilder.DropColumn(
                name: "metrics_evaluation",
                table: "quality_analyses");

            migrationBuilder.DropColumn(
                name: "score_breakdown",
                table: "quality_analyses");

            migrationBuilder.DropColumn(
                name: "dynamic_range_mean",
                table: "media_items");

            migrationBuilder.DropColumn(
                name: "luma_minimum_lowest",
                table: "media_items");

            migrationBuilder.DropColumn(
                name: "trace",
                table: "ai_usage_records");
        }
    }
}
