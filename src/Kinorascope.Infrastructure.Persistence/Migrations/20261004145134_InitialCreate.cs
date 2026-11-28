using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_usage_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    purpose = table.Column<string>(type: "TEXT", nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    prompt_version = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    media_item_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    input_tokens = table.Column<long>(type: "INTEGER", nullable: false),
                    cache_read_tokens = table.Column<long>(type: "INTEGER", nullable: false),
                    cache_write_tokens = table.Column<long>(type: "INTEGER", nullable: false),
                    output_tokens = table.Column<long>(type: "INTEGER", nullable: false),
                    thinking_tokens = table.Column<long>(type: "INTEGER", nullable: false),
                    context_window = table.Column<long>(type: "INTEGER", nullable: true),
                    list_cost_usd = table.Column<double>(type: "REAL", nullable: true),
                    duration_ms = table.Column<long>(type: "INTEGER", nullable: false),
                    turns = table.Column<int>(type: "INTEGER", nullable: false),
                    succeeded = table.Column<bool>(type: "INTEGER", nullable: false),
                    error_message = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    five_hour_utilization = table.Column<double>(type: "REAL", nullable: true),
                    five_hour_resets_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    seven_day_utilization = table.Column<double>(type: "REAL", nullable: true),
                    seven_day_resets_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_usage_records", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "analysis_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    stages = table.Column<int>(type: "INTEGER", nullable: false),
                    skip_already_assessed = table.Column<bool>(type: "INTEGER", nullable: false),
                    force_reanalysis = table.Column<bool>(type: "INTEGER", nullable: false),
                    precise_mode = table.Column<bool>(type: "INTEGER", nullable: false),
                    model_override = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    finished_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    resume_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    status_reason = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_analysis_jobs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "libraries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    root_path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: false),
                    scoring_profile = table.Column<string>(type: "TEXT", nullable: false),
                    is_enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    video_extensions = table.Column<string>(type: "TEXT", nullable: false),
                    excluded_folder_names = table.Column<string>(type: "TEXT", nullable: false),
                    ai_mode = table.Column<string>(type: "TEXT", nullable: false),
                    frames_per_item = table.Column<int>(type: "INTEGER", nullable: false),
                    model_alias = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    priority = table.Column<string>(type: "TEXT", nullable: false),
                    series_sampling = table.Column<string>(type: "TEXT", nullable: false),
                    weight_ai = table.Column<double>(type: "REAL", nullable: false),
                    weight_technical = table.Column<double>(type: "REAL", nullable: false),
                    weight_metrics = table.Column<double>(type: "REAL", nullable: false),
                    weight_provisional_technical = table.Column<double>(type: "REAL", nullable: false),
                    weight_provisional_metrics = table.Column<double>(type: "REAL", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    last_scanned_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_libraries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "quota_snapshots",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    captured_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    five_hour_utilization = table.Column<double>(type: "REAL", nullable: true),
                    five_hour_resets_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    seven_day_utilization = table.Column<double>(type: "REAL", nullable: true),
                    seven_day_resets_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    status = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    rate_limit_type = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    source = table.Column<string>(type: "TEXT", nullable: false),
                    is_limit_reached = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quota_snapshots", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "queue_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    media_item_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    priority = table.Column<int>(type: "INTEGER", nullable: false),
                    state = table.Column<string>(type: "TEXT", nullable: false),
                    attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    last_error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    analysis_job_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_queue_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_queue_entries_analysis_jobs_analysis_job_id",
                        column: x => x.analysis_job_id,
                        principalTable: "analysis_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "media_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    library_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: false),
                    item_key = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    relative_folder = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    year = table.Column<int>(type: "INTEGER", nullable: true),
                    edition = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    collection_name = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    raw_folder_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    raw_file_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    title_is_recognised = table.Column<bool>(type: "INTEGER", nullable: false),
                    show_title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    show_year = table.Column<int>(type: "INTEGER", nullable: true),
                    season_number = table.Column<int>(type: "INTEGER", nullable: true),
                    episode_number = table.Column<int>(type: "INTEGER", nullable: true),
                    episode_number_end = table.Column<int>(type: "INTEGER", nullable: true),
                    episode_title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    episode_is_recognised = table.Column<bool>(type: "INTEGER", nullable: true),
                    poster_relative_path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    presence = table.Column<string>(type: "TEXT", nullable: false),
                    user_verdict = table.Column<string>(type: "TEXT", nullable: true),
                    user_verdict_note = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    user_verdict_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    technical_score = table.Column<int>(type: "INTEGER", nullable: true),
                    resolution_class = table.Column<string>(type: "TEXT", nullable: true),
                    hdr_format = table.Column<string>(type: "TEXT", nullable: true),
                    format_label = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    video_codec = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    width = table.Column<int>(type: "INTEGER", nullable: true),
                    height = table.Column<int>(type: "INTEGER", nullable: true),
                    overall_bitrate = table.Column<long>(type: "INTEGER", nullable: true),
                    bits_per_pixel = table.Column<double>(type: "REAL", nullable: true),
                    duration_seconds = table.Column<double>(type: "REAL", nullable: true),
                    total_size_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    has_probe_error = table.Column<bool>(type: "INTEGER", nullable: false),
                    quality_analysis_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    final_score = table.Column<int>(type: "INTEGER", nullable: true),
                    tier = table.Column<string>(type: "TEXT", nullable: true),
                    is_provisional = table.Column<bool>(type: "INTEGER", nullable: true),
                    metrics_score = table.Column<int>(type: "INTEGER", nullable: true),
                    ai_score = table.Column<int>(type: "INTEGER", nullable: true),
                    source_type = table.Column<string>(type: "TEXT", nullable: true),
                    ai_confidence = table.Column<double>(type: "REAL", nullable: true),
                    flags = table.Column<int>(type: "INTEGER", nullable: true),
                    is_cam_suspect = table.Column<bool>(type: "INTEGER", nullable: true),
                    thumbnail_path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    scored_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    discovered_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    last_seen_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    subtitles = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_media_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_media_items_libraries_library_id",
                        column: x => x.library_id,
                        principalTable: "libraries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "media_files",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    relative_path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    part_number = table.Column<int>(type: "INTEGER", nullable: false),
                    size_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    last_write_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    technical_profile = table.Column<string>(type: "TEXT", nullable: true),
                    probed_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    probe_error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    media_item_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_media_files", x => x.id);
                    table.ForeignKey(
                        name: "fk_media_files_media_items_media_item_id",
                        column: x => x.media_item_id,
                        principalTable: "media_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "quality_analyses",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    media_item_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    frame_roll = table.Column<int>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    technical_score = table.Column<int>(type: "INTEGER", nullable: true),
                    metrics_score = table.Column<int>(type: "INTEGER", nullable: true),
                    final_score = table.Column<int>(type: "INTEGER", nullable: true),
                    tier = table.Column<string>(type: "TEXT", nullable: true),
                    is_provisional = table.Column<bool>(type: "INTEGER", nullable: false),
                    is_cam_suspect = table.Column<bool>(type: "INTEGER", nullable: false),
                    failure_reason = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quality_analyses", x => x.id);
                    table.ForeignKey(
                        name: "fk_quality_analyses_media_items_media_item_id",
                        column: x => x.media_item_id,
                        principalTable: "media_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ai_verdicts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    score = table.Column<int>(type: "INTEGER", nullable: false),
                    source_type = table.Column<string>(type: "TEXT", nullable: false),
                    confidence = table.Column<double>(type: "REAL", nullable: false),
                    flags = table.Column<int>(type: "INTEGER", nullable: false),
                    reason = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    frame_notes = table.Column<string>(type: "TEXT", nullable: false),
                    model_id = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    prompt_version = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    is_second_opinion = table.Column<bool>(type: "INTEGER", nullable: false),
                    usage_record_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    assessed_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    quality_analysis_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_verdicts", x => x.id);
                    table.ForeignKey(
                        name: "fk_ai_verdicts_quality_analyses_quality_analysis_id",
                        column: x => x.quality_analysis_id,
                        principalTable: "quality_analyses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "frame_samples",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: false),
                    index = table.Column<int>(type: "INTEGER", nullable: false),
                    media_file_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    part_number = table.Column<int>(type: "INTEGER", nullable: false),
                    timestamp = table.Column<long>(type: "INTEGER", nullable: false),
                    image_path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    ai_image_path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    thumbnail_path = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    width = table.Column<int>(type: "INTEGER", nullable: false),
                    height = table.Column<int>(type: "INTEGER", nullable: false),
                    luma_average = table.Column<double>(type: "REAL", nullable: false),
                    luma_minimum = table.Column<double>(type: "REAL", nullable: false),
                    luma_maximum = table.Column<double>(type: "REAL", nullable: false),
                    saturation_average = table.Column<double>(type: "REAL", nullable: false),
                    blur = table.Column<double>(type: "REAL", nullable: false),
                    blockiness = table.Column<double>(type: "REAL", nullable: false),
                    tonemap_method = table.Column<string>(type: "TEXT", nullable: false),
                    captured_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    quality_analysis_id = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_frame_samples", x => x.id);
                    table.ForeignKey(
                        name: "fk_frame_samples_quality_analyses_quality_analysis_id",
                        column: x => x.quality_analysis_id,
                        principalTable: "quality_analyses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_usage_records_started_at_utc",
                table: "ai_usage_records",
                column: "started_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_ai_verdicts_quality_analysis_id",
                table: "ai_verdicts",
                column: "quality_analysis_id");

            migrationBuilder.CreateIndex(
                name: "ix_frame_samples_quality_analysis_id",
                table: "frame_samples",
                column: "quality_analysis_id");

            migrationBuilder.CreateIndex(
                name: "ix_libraries_root_path",
                table: "libraries",
                column: "root_path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_media_files_media_item_id",
                table: "media_files",
                column: "media_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_media_items_final_score",
                table: "media_items",
                column: "final_score");

            migrationBuilder.CreateIndex(
                name: "ix_media_items_library_id_item_key",
                table: "media_items",
                columns: new[] { "library_id", "item_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_media_items_title",
                table: "media_items",
                column: "title");

            migrationBuilder.CreateIndex(
                name: "ix_quality_analyses_media_item_id_created_at_utc",
                table: "quality_analyses",
                columns: new[] { "media_item_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_queue_entries_analysis_job_id",
                table: "queue_entries",
                column: "analysis_job_id");

            migrationBuilder.CreateIndex(
                name: "ix_quota_snapshots_captured_at_utc",
                table: "quota_snapshots",
                column: "captured_at_utc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_usage_records");

            migrationBuilder.DropTable(
                name: "ai_verdicts");

            migrationBuilder.DropTable(
                name: "frame_samples");

            migrationBuilder.DropTable(
                name: "media_files");

            migrationBuilder.DropTable(
                name: "queue_entries");

            migrationBuilder.DropTable(
                name: "quota_snapshots");

            migrationBuilder.DropTable(
                name: "quality_analyses");

            migrationBuilder.DropTable(
                name: "analysis_jobs");

            migrationBuilder.DropTable(
                name: "media_items");

            migrationBuilder.DropTable(
                name: "libraries");
        }
    }
}
