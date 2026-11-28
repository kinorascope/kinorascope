using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Kinorascope.Domain.Bitrate;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="BitrateProfile"/> to <c>bitrate_profiles</c>: one row per measurement — the two compressed blocks as BLOBs,
/// the audio tracks as JSON. No foreign key: a catalogue file's graph outlives the file (outdated / earlier / missing) until the user
/// removes it; lists read the row without its blocks.
/// </summary>
internal sealed class BitrateProfileConfiguration : IEntityTypeConfiguration<BitrateProfile>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<BitrateProfile> builder)
    {
        builder.ToTable("bitrate_profiles");
        builder.HasKey(p => p.Id);
        builder.Ignore(p => p.DomainEvents);
        builder.Ignore(p => p.AverageKbps);
        builder.Ignore(p => p.HasPeaks);
        builder.HasIndex(p => p.FileId);
        builder.HasIndex(p => p.ItemId);
        builder.HasIndex(p => p.Path);
        builder.Property(p => p.Path).HasMaxLength(1024);
        builder.Property(p => p.Title).HasMaxLength(512);
        builder.Property(p => p.Role).HasMaxLength(10);
        builder.Property(p => p.Detail).HasMaxLength(10);
        builder.Property(p => p.VideoCodec).HasMaxLength(40);
        builder.Property(p => p.Video).HasColumnName("video");
        builder.Property(p => p.Audio).HasColumnName("audio");
        builder.Property<List<AudioTrackInfo>>("_tracks")
            .HasField("_tracks")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("tracks")
            .HasConversion(new JsonValueConverter<List<AudioTrackInfo>>(), JsonValueConverter<List<AudioTrackInfo>>.Comparer);
        builder.Ignore(p => p.Tracks);
    }
}
