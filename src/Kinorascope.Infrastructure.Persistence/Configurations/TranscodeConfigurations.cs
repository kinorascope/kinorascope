using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="TranscodeEntry"/> (re-encoding queue and history): settings, result, notes and the stored suggestion
///  as JSON columns. The history must outlive the original film, so a removed catalogue item only clears the link.
/// </summary>
internal sealed class TranscodeEntryConfiguration : IEntityTypeConfiguration<TranscodeEntry>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TranscodeEntry> builder)
    {
        builder.ToTable("transcode_entries");
        builder.HasKey(e => e.Id);
        builder.Ignore(e => e.DomainEvents);
        builder.Ignore(e => e.IsFinished);
        builder.Ignore(e => e.SuggestionStatus);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(e => e.MediaItemId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(e => new { e.State, e.Position });
        builder.HasIndex(e => e.MediaItemId);
        builder.Property(e => e.Kind).HasMaxLength(10).HasDefaultValue(EncodeSourceKind.Film).HasSentinel((EncodeSourceKind)(-1));
        builder.Property(e => e.Title).IsRequired().HasMaxLength(500);
        builder.Property(e => e.SourcePath).IsRequired().HasMaxLength(1000);
        builder.Property(e => e.SourceSummary).HasMaxLength(500);
        builder.Property(e => e.OutputPath).IsRequired().HasMaxLength(1000);
        builder.Property(e => e.Error).HasMaxLength(2000);
        builder.Property(e => e.LogPath).HasMaxLength(1000);
        builder.Property(e => e.Settings)
            .HasConversion((ValueConverter)new JsonValueConverter<TranscodeSettings>(), JsonValueConverter<TranscodeSettings>.Comparer)
            .HasColumnName("settings");
        builder.Property(e => e.Result)
            .HasConversion((ValueConverter)new JsonValueConverter<TranscodeResult>(), JsonValueConverter<TranscodeResult>.Comparer)
            .HasColumnName("result");
        builder.Property(e => e.Suggestion)
            .HasConversion((ValueConverter)new JsonValueConverter<TranscodeSuggestion>(), JsonValueConverter<TranscodeSuggestion>.Comparer)
            .HasColumnName("suggestion");
        builder.Property<List<string>>("_notes")
            .HasField("_notes")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("notes")
            .HasConversion(new JsonValueConverter<List<string>>(), JsonValueConverter<List<string>>.Comparer);
        builder.Ignore(e => e.Notes);

        // What the last plan does with every track (the queue row's sound and subtitles); null for an entry planned before it was kept.
        builder.Property<List<PlannedTrack>?>("_plannedTracks")
            .HasField("_plannedTracks")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("planned_tracks")
            .HasConversion((ValueConverter)new JsonValueConverter<List<PlannedTrack>>(), JsonValueConverter<List<PlannedTrack>>.Comparer);
        builder.Ignore(e => e.PlannedTracks);
    }
}
