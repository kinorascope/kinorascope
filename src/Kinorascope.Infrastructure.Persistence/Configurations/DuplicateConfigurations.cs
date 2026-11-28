using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="DuplicateIgnore"/> to <c>duplicate_ignores</c> (duplicate groups kept as they are).</summary>
internal sealed class DuplicateIgnoreConfiguration : IEntityTypeConfiguration<DuplicateIgnore>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<DuplicateIgnore> builder)
    {
        builder.ToTable("duplicate_ignores");
        builder.HasKey(i => i.Id);
        builder.HasIndex(i => i.GroupKey);
        builder.Property(i => i.GroupKey).IsRequired().HasMaxLength(600);
        builder.Property(i => i.ItemsKey).IsRequired();
    }
}
