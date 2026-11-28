using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Kinorascope.Domain.Catalog;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="Library"/> to <c>libraries</c>.</summary>
internal sealed class LibraryConfiguration : IEntityTypeConfiguration<Library>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Library> builder)
    {
        builder.ToTable("libraries");
        builder.HasKey(l => l.Id);
        builder.Ignore(l => l.DomainEvents);
        builder.Property(l => l.Name).IsRequired().HasMaxLength(200);
        builder.Property(l => l.RootPath).IsRequired().HasMaxLength(1024);
        builder.HasIndex(l => l.RootPath).IsUnique();

        builder.OwnsOne(l => l.ScanOptions, scan =>
        {
            scan.Property(s => s.VideoExtensions).HasConversion(new StringListConverter(), StringListConverter.Comparer).HasColumnName("video_extensions");
            scan.Property(s => s.ExcludedFolderNames).HasConversion(new StringListConverter(), StringListConverter.Comparer).HasColumnName("excluded_folder_names");
        });
        builder.Navigation(l => l.ScanOptions).IsRequired();

        builder.OwnsOne(l => l.AnalysisPolicy, policy =>
        {
            policy.Property(p => p.AiMode).HasColumnName("ai_mode");
            policy.Property(p => p.FramesPerItem).HasColumnName("frames_per_item");
            policy.Property(p => p.ModelAlias).HasColumnName("model_alias").HasMaxLength(100);
            policy.Property(p => p.Priority).HasColumnName("priority");
            policy.Property(p => p.SeriesSampling).HasColumnName("series_sampling");
        });
        builder.Navigation(l => l.AnalysisPolicy).IsRequired();

        builder.OwnsOne(l => l.ScoringWeights, weights =>
        {
            weights.Property(w => w.Ai).HasColumnName("weight_ai");
            weights.Property(w => w.Technical).HasColumnName("weight_technical");
            weights.Property(w => w.Metrics).HasColumnName("weight_metrics");
            weights.Property(w => w.ProvisionalTechnical).HasColumnName("weight_provisional_technical");
            weights.Property(w => w.ProvisionalMetrics).HasColumnName("weight_provisional_metrics");
        });
        builder.Navigation(l => l.ScoringWeights).IsRequired();
    }
}

/// <summary>Maps <see cref="MediaItem"/> to <c>media_items</c> with owned <c>media_files</c>.</summary>
internal sealed class MediaItemConfiguration : IEntityTypeConfiguration<MediaItem>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<MediaItem> builder)
    {
        builder.ToTable("media_items");
        builder.HasKey(i => i.Id);
        builder.Ignore(i => i.DomainEvents);
        builder.Ignore(i => i.MainFile);
        builder.Ignore(i => i.NeedsProbe);

        builder.HasOne<Library>().WithMany().HasForeignKey(i => i.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(i => i.ItemKey).IsRequired().HasMaxLength(1024);
        builder.HasIndex(i => new { i.LibraryId, i.ItemKey }).IsUnique();
        builder.Property(i => i.RelativeFolder).IsRequired().HasMaxLength(1024);
        builder.Property(i => i.PosterRelativePath).HasMaxLength(1024);
        builder.Property(i => i.FormatLabel).HasMaxLength(50);
        builder.Property(i => i.VideoCodec).HasMaxLength(50);

        builder.OwnsOne(i => i.Title, title =>
        {
            title.Property(t => t.Title).HasColumnName("title").IsRequired().HasMaxLength(500);
            title.Property(t => t.Year).HasColumnName("year");
            title.Property(t => t.Edition).HasColumnName("edition").HasMaxLength(300);
            title.Property(t => t.CollectionName).HasColumnName("collection_name").HasMaxLength(300);
            title.Property(t => t.RawFolderName).HasColumnName("raw_folder_name").HasMaxLength(500);
            title.Property(t => t.RawFileName).HasColumnName("raw_file_name").HasMaxLength(500);
            title.Property(t => t.IsRecognised).HasColumnName("title_is_recognised");
            title.HasIndex(t => t.Title);
        });
        builder.Navigation(i => i.Title).IsRequired();

        builder.OwnsOne(i => i.Episode, episode =>
        {
            episode.Property(e => e.ShowTitle).HasColumnName("show_title").HasMaxLength(500);
            episode.Property(e => e.ShowYear).HasColumnName("show_year");
            episode.Property(e => e.SeasonNumber).HasColumnName("season_number");
            episode.Property(e => e.EpisodeNumber).HasColumnName("episode_number");
            episode.Property(e => e.EpisodeNumberEnd).HasColumnName("episode_number_end");
            episode.Property(e => e.EpisodeTitle).HasColumnName("episode_title").HasMaxLength(500);
            episode.Property(e => e.IsRecognised).HasColumnName("episode_is_recognised");
        });

        builder.OwnsOne(i => i.UserVerdict, verdict =>
        {
            verdict.Property(v => v.Kind).HasColumnName("user_verdict");
            verdict.Property(v => v.Note).HasColumnName("user_verdict_note").HasMaxLength(2000);
            verdict.Property(v => v.DecidedAtUtc).HasColumnName("user_verdict_at_utc");
        });

        builder.OwnsOne(i => i.Quality, quality =>
        {
            quality.Property(q => q.AnalysisId).HasColumnName("quality_analysis_id");
            quality.Property(q => q.FinalScore).HasColumnName("final_score");
            quality.Property(q => q.Tier).HasColumnName("tier");
            quality.Property(q => q.IsProvisional).HasColumnName("is_provisional");
            quality.Property(q => q.MetricsScore).HasColumnName("metrics_score");
            quality.Property(q => q.AiScore).HasColumnName("ai_score");
            quality.Property(q => q.SourceType).HasColumnName("source_type");
            quality.Property(q => q.AiConfidence).HasColumnName("ai_confidence");
            quality.Property(q => q.Flags).HasColumnName("flags");
            quality.Property(q => q.IsCamSuspect).HasColumnName("is_cam_suspect");
            quality.Property(q => q.ThumbnailPath).HasColumnName("thumbnail_path").HasMaxLength(1024);
            quality.Property(q => q.ScoredAtUtc).HasColumnName("scored_at_utc");
            quality.Property(q => q.LumaMinimumLowest).HasColumnName("luma_minimum_lowest");
            quality.Property(q => q.DynamicRangeMean).HasColumnName("dynamic_range_mean");
            quality.HasIndex(q => q.FinalScore);
        });

        builder.Property<List<SubtitleFile>>("_subtitles")
            .HasField("_subtitles")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("subtitles")
            .HasConversion(new JsonValueConverter<List<SubtitleFile>>(), JsonValueConverter<List<SubtitleFile>>.Comparer);
        builder.Ignore(i => i.Subtitles);

        builder.OwnsMany(i => i.Files, file =>
        {
            file.ToTable("media_files");
            file.WithOwner().HasForeignKey("media_item_id");
            file.HasKey(f => f.Id);
            file.Property(f => f.Id).ValueGeneratedNever();
            file.Property(f => f.RelativePath).IsRequired().HasMaxLength(1024);
            file.Property(f => f.ProbeError).HasMaxLength(2000);
            file.Property(f => f.TechnicalProfile)
                .HasConversion((ValueConverter)new JsonValueConverter<TechnicalProfile>(), JsonValueConverter<TechnicalProfile>.Comparer)
                .HasColumnName("technical_profile");
            file.Ignore(f => f.NeedsProbe);
        });
        builder.Navigation(i => i.Files).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
