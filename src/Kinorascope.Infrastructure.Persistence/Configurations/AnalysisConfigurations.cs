using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="QualityAnalysis"/> to <c>quality_analyses</c> with owned <c>frame_samples</c> and <c>ai_verdicts</c>.</summary>
internal sealed class QualityAnalysisConfiguration : IEntityTypeConfiguration<QualityAnalysis>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<QualityAnalysis> builder)
    {
        builder.ToTable("quality_analyses");
        builder.HasKey(a => a.Id);
        builder.Ignore(a => a.DomainEvents);
        builder.Ignore(a => a.SampledFrames);
        builder.Ignore(a => a.EffectiveVerdict);
        builder.Ignore(a => a.EffectiveVerdictGroup);
        builder.Ignore(a => a.EffectiveAiScore);
        builder.Ignore(a => a.NativeCrops);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(a => a.MediaItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => new { a.MediaItemId, a.CreatedAtUtc });
        builder.Property(a => a.FailureReason).HasMaxLength(2000);
        builder.Property(a => a.MetricsEvaluation)
            .HasConversion((ValueConverter)new JsonValueConverter<MetricsEvaluation>(), JsonValueConverter<MetricsEvaluation>.Comparer)
            .HasColumnName("metrics_evaluation");
        builder.Property<List<FrameRejection>>("_captureRejections")
            .HasField("_captureRejections")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("capture_rejections")
            .HasConversion(new JsonValueConverter<List<FrameRejection>>(), JsonValueConverter<List<FrameRejection>>.Comparer);
        builder.Ignore(a => a.CaptureRejections);
        builder.Property(a => a.ScoreBreakdown)
            .HasConversion((ValueConverter)new JsonValueConverter<ScoreBreakdown>(), JsonValueConverter<ScoreBreakdown>.Comparer)
            .HasColumnName("score_breakdown");

        builder.OwnsMany(a => a.Frames, frame =>
        {
            frame.ToTable("frame_samples");
            frame.WithOwner().HasForeignKey("quality_analysis_id");
            frame.HasKey(f => f.Id);
            frame.Property(f => f.Id).ValueGeneratedNever();
            frame.Property(f => f.ImagePath).IsRequired().HasMaxLength(1024);
            frame.Property(f => f.AiImagePath).HasMaxLength(1024);
            frame.Property(f => f.ThumbnailPath).IsRequired().HasMaxLength(1024);
            frame.Ignore(f => f.ImageForAi);
            frame.Property(f => f.SeekMode).HasMaxLength(20).HasDefaultValue(FrameSeekMode.Fast).HasSentinel((FrameSeekMode)(-1));
            frame.OwnsOne(f => f.Metrics, metrics =>
            {
                metrics.Property(m => m.LumaAverage).HasColumnName("luma_average");
                metrics.Property(m => m.LumaMinimum).HasColumnName("luma_minimum");
                metrics.Property(m => m.LumaMaximum).HasColumnName("luma_maximum");
                metrics.Property(m => m.SaturationAverage).HasColumnName("saturation_average");
                metrics.Property(m => m.Blur).HasColumnName("blur");
                metrics.Property(m => m.Blockiness).HasColumnName("blockiness");
            });
            frame.Navigation(f => f.Metrics).IsRequired();
        });
        builder.Navigation(a => a.Frames).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsMany(a => a.AiVerdicts, verdict =>
        {
            verdict.ToTable("ai_verdicts");
            verdict.WithOwner().HasForeignKey("quality_analysis_id");
            verdict.HasKey(v => v.Id);
            verdict.Property(v => v.Id).ValueGeneratedNever();
            verdict.Property(v => v.Reason).HasMaxLength(4000);
            verdict.Property(v => v.ModelId).IsRequired().HasMaxLength(100);
            verdict.Property(v => v.PromptVersion).IsRequired().HasMaxLength(50);
            verdict.Property(v => v.FrameNotes)
                .HasConversion(new JsonValueConverter<IReadOnlyList<FrameNote>>(), JsonValueConverter<IReadOnlyList<FrameNote>>.Comparer)
                .HasColumnName("frame_notes");
            verdict.Ignore(v => v.ModelRank);
        });
        builder.Navigation(a => a.AiVerdicts).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>Maps <see cref="AnalysisJob"/> to <c>analysis_jobs</c> with owned <c>queue_entries</c>.</summary>
internal sealed class AnalysisJobConfiguration : IEntityTypeConfiguration<AnalysisJob>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AnalysisJob> builder)
    {
        builder.ToTable("analysis_jobs");
        builder.HasKey(j => j.Id);
        builder.Ignore(j => j.DomainEvents);
        builder.Ignore(j => j.FinishedCount);
        builder.Property(j => j.Name).IsRequired().HasMaxLength(300);
        builder.Property(j => j.StatusReason).HasMaxLength(2000);
        builder.OwnsOne(j => j.Options, options =>
        {
            options.Property(o => o.SkipAlreadyAssessed).HasColumnName("skip_already_assessed");
            options.Property(o => o.ForceReanalysis).HasColumnName("force_reanalysis");
            options.Property(o => o.PreciseMode).HasColumnName("precise_mode");
            options.Property(o => o.ModelOverride).HasColumnName("model_override").HasMaxLength(100);
        });
        builder.Navigation(j => j.Options).IsRequired();

        builder.OwnsMany(j => j.Entries, entry =>
        {
            entry.ToTable("queue_entries");
            entry.WithOwner().HasForeignKey("analysis_job_id");
            entry.HasKey(e => e.Id);
            entry.Property(e => e.Id).ValueGeneratedNever();
            entry.Property(e => e.LastError).HasMaxLength(2000);
            entry.Property(e => e.Outcome).HasMaxLength(300);
            entry.HasIndex("analysis_job_id", nameof(QueueEntry.State));
        });
        builder.Navigation(j => j.Entries).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>Maps <see cref="AiUsageRecord"/> to <c>ai_usage_records</c>.</summary>
internal sealed class AiUsageRecordConfiguration : IEntityTypeConfiguration<AiUsageRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AiUsageRecord> builder)
    {
        builder.ToTable("ai_usage_records");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Model).IsRequired().HasMaxLength(100);
        builder.Property(r => r.PromptVersion).HasMaxLength(50);
        builder.Property(r => r.ErrorMessage).HasMaxLength(2000);
        builder.Ignore(r => r.ContextUsedFraction);
        builder.HasIndex(r => r.StartedAtUtc);
        builder.HasIndex(r => r.MediaItemId);

        // The provider of the call: Claude Code for every earlier call; the API's spending limits sum by it.
        builder.Property(r => r.Provider).IsRequired().HasMaxLength(32).HasDefaultValue(ServiceId.ClaudeCode);
        builder.HasIndex(r => new { r.Provider, r.StartedAtUtc });
        builder.Property(r => r.Trace)
            .HasConversion((ValueConverter)new JsonValueConverter<AiCallTrace>(), JsonValueConverter<AiCallTrace>.Comparer)
            .HasColumnName("trace");

        builder.OwnsOne(r => r.Tokens, tokens =>
        {
            tokens.Property(t => t.InputTokens).HasColumnName("input_tokens");
            tokens.Property(t => t.CacheReadTokens).HasColumnName("cache_read_tokens");
            tokens.Property(t => t.CacheWriteTokens).HasColumnName("cache_write_tokens");
            tokens.Property(t => t.OutputTokens).HasColumnName("output_tokens");
            tokens.Property(t => t.ThinkingTokens).HasColumnName("thinking_tokens");
            tokens.Ignore(t => t.ContextTokens);
            tokens.Ignore(t => t.TotalTokens);
        });
        builder.Navigation(r => r.Tokens).IsRequired();

        builder.OwnsOne(r => r.FiveHourAtStart, window =>
        {
            window.Property(w => w.Utilization).HasColumnName("five_hour_utilization");
            window.Property(w => w.ResetsAtUtc).HasColumnName("five_hour_resets_at_utc");
            window.Ignore(w => w.Percent);
        });
        builder.OwnsOne(r => r.SevenDayAtStart, window =>
        {
            window.Property(w => w.Utilization).HasColumnName("seven_day_utilization");
            window.Property(w => w.ResetsAtUtc).HasColumnName("seven_day_resets_at_utc");
            window.Ignore(w => w.Percent);
        });
    }
}

/// <summary>Maps <see cref="QuotaSnapshot"/> to <c>quota_snapshots</c>.</summary>
internal sealed class QuotaSnapshotConfiguration : IEntityTypeConfiguration<QuotaSnapshot>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<QuotaSnapshot> builder)
    {
        builder.ToTable("quota_snapshots");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Status).HasMaxLength(100);
        builder.Property(s => s.RateLimitType).HasMaxLength(100);
        builder.HasIndex(s => s.CapturedAtUtc);

        builder.OwnsOne(s => s.FiveHour, window =>
        {
            window.Property(w => w.Utilization).HasColumnName("five_hour_utilization");
            window.Property(w => w.ResetsAtUtc).HasColumnName("five_hour_resets_at_utc");
            window.Ignore(w => w.Percent);
        });
        builder.OwnsOne(s => s.SevenDay, window =>
        {
            window.Property(w => w.Utilization).HasColumnName("seven_day_utilization");
            window.Property(w => w.ResetsAtUtc).HasColumnName("seven_day_resets_at_utc");
            window.Ignore(w => w.Percent);
        });
    }
}
