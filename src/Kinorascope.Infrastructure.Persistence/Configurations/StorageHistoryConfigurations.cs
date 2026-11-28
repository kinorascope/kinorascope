using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Kinorascope.Domain.Catalog;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="LibrarySizeSnapshot"/> to <c>library_size_snapshots</c> (size history).</summary>
internal sealed class LibrarySizeSnapshotConfiguration : IEntityTypeConfiguration<LibrarySizeSnapshot>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<LibrarySizeSnapshot> builder)
    {
        builder.ToTable("library_size_snapshots");
        builder.HasKey(s => s.Id);
        builder.Ignore(s => s.Drive);
        builder.HasOne<Library>().WithMany().HasForeignKey(s => s.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.LibraryId, s.TakenAtUtc });
        builder.Property(s => s.DriveRoot).HasMaxLength(260);
    }
}

/// <summary>
/// Maps <see cref="LibraryFileChange"/> to <c>library_file_changes</c> (replaced films): the paths as JSON; a removed
/// catalogue item only clears the link, the record and its title stay.
/// </summary>
internal sealed class LibraryFileChangeConfiguration : IEntityTypeConfiguration<LibraryFileChange>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<LibraryFileChange> builder)
    {
        builder.ToTable("library_file_changes");
        builder.HasKey(c => c.Id);
        builder.Ignore(c => c.SavedBytes);
        builder.HasOne<Library>().WithMany().HasForeignKey(c => c.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(c => c.OldItemId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(c => c.NewItemId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(c => c.DetectedAtUtc);
        builder.Property(c => c.Title).IsRequired().HasMaxLength(500);
        builder.Property(c => c.OldCodec).HasMaxLength(50);
        builder.Property(c => c.NewCodec).HasMaxLength(50);
        builder.Property(c => c.OldPaths).IsRequired()
            .HasConversion(new JsonValueConverter<IReadOnlyList<string>>(), JsonValueConverter<IReadOnlyList<string>>.Comparer);
        builder.Property(c => c.NewPaths).IsRequired()
            .HasConversion(new JsonValueConverter<IReadOnlyList<string>>(), JsonValueConverter<IReadOnlyList<string>>.Comparer);
    }
}
