using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Kinorascope.Domain.Health;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="FileHealthRecord"/> to <c>file_health</c>: one row per media file (unique), the findings and the
/// user's ignores as JSON. No foreign key — media files are owned by their item; a row of a file gone is simply not shown.
/// </summary>
internal sealed class FileHealthRecordConfiguration : IEntityTypeConfiguration<FileHealthRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<FileHealthRecord> builder)
    {
        builder.ToTable("file_health");
        builder.HasKey(r => r.Id);
        builder.Ignore(r => r.DomainEvents);
        builder.Ignore(r => r.Open);
        builder.Ignore(r => r.Verdict);
        builder.HasIndex(r => r.FileId).IsUnique();
        builder.HasIndex(r => r.ItemId);
        builder.Property(r => r.Level).HasMaxLength(10);
        builder.Property(r => r.LastError).HasMaxLength(2000);
        builder.Property<List<HealthFinding>>("_findings")
            .HasField("_findings")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("findings")
            .HasConversion(new JsonValueConverter<List<HealthFinding>>(), JsonValueConverter<List<HealthFinding>>.Comparer);
        builder.Ignore(r => r.Findings);
        builder.Property<List<HealthFindingKind>>("_ignored")
            .HasField("_ignored")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("ignored")
            .HasConversion(new JsonValueConverter<List<HealthFindingKind>>(), JsonValueConverter<List<HealthFindingKind>>.Comparer);
        builder.Ignore(r => r.Ignored);
    }
}
