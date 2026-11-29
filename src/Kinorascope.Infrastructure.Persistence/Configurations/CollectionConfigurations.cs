using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="TrackedShow"/> (series completeness) to <c>tracked_shows</c> — the user's ignores, numbering and season table as JSON —
/// and its links to the services to <c>tracked_show_links</c>: one row per show and service, the match, the candidates and the
/// service's facts (status, dates, episodes) as JSON.
/// </summary>
internal sealed class TrackedShowConfiguration : IEntityTypeConfiguration<TrackedShow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TrackedShow> builder)
    {
        builder.ToTable("tracked_shows");
        builder.HasKey(s => s.Id);
        builder.Ignore(s => s.DomainEvents);
        builder.HasOne<Library>().WithMany().HasForeignKey(s => s.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.LibraryId, s.ShowTitle, s.ShowYear }).IsUnique();
        builder.Property(s => s.ShowTitle).IsRequired().HasMaxLength(500);
        builder.Property(s => s.IgnoreNote).HasMaxLength(2000);
        builder.OwnsMany(s => s.Links, link =>
        {
            link.ToTable("tracked_show_links");
            link.WithOwner().HasForeignKey("tracked_show_id");
            link.HasKey("tracked_show_id", nameof(ShowLink.Service));
            ServiceLinkMapping.Map(link);
            link.Property(l => l.Facts)
                .HasConversion((ValueConverter)new JsonValueConverter<ShowFacts>(), JsonValueConverter<ShowFacts>.Comparer)
                .HasColumnName("facts");
            link.Ignore(l => l.Episodes);
            link.Ignore(l => l.Status);
        });
        builder.Navigation(s => s.Links).UsePropertyAccessMode(PropertyAccessMode.Field);
        Json<GapIgnore>(builder, "_ignores", "ignores");
        builder.Ignore(s => s.Ignores);

        // Episode numbering — user decisions; the migration fills existing rows with FileNumbers and [].
        Json<SeasonMapping>(builder, "_seasonTable", "season_table");
        builder.Ignore(s => s.SeasonTable);
        builder.Property(s => s.OwnerImdbId).HasMaxLength(20);
    }

    private static void Json<T>(EntityTypeBuilder<TrackedShow> builder, string field, string column)
        where T : class =>
        builder.Property<List<T>>(field)
            .HasField(field)
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName(column)
            .HasConversion(new JsonValueConverter<List<T>>(), JsonValueConverter<List<T>>.Comparer);
}
