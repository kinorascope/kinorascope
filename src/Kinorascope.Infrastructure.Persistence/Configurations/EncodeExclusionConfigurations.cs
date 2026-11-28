using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="EncodeExclusion"/> to <c>encode_exclusions</c> (films left out of the encode candidates; the analysis's figures as JSON). No
/// foreign key to the item: an exclusion holds for a file by its path and size, and a removed item leaves it to the user.
/// </summary>
internal sealed class EncodeExclusionConfiguration : IEntityTypeConfiguration<EncodeExclusion>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<EncodeExclusion> builder)
    {
        builder.ToTable("encode_exclusions");
        builder.HasKey(e => e.Id);
        builder.HasIndex(e => e.Path);
        builder.Property(e => e.Title).IsRequired().HasMaxLength(500);
        builder.Property(e => e.Path).IsRequired().HasMaxLength(1000);
        builder.Property(e => e.Reason).HasMaxLength(20);
        builder.Property(e => e.Finding)
            .HasConversion((ValueConverter)new JsonValueConverter<ExclusionFinding>(), JsonValueConverter<ExclusionFinding>.Comparer)
            .HasColumnName("finding");
    }
}
