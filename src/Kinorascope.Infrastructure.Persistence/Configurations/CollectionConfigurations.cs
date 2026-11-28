using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="TrackedShow"/> (series completeness): reference episodes, candidates and ignores as JSON columns.</summary>
internal sealed class TrackedShowConfiguration : IEntityTypeConfiguration<TrackedShow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TrackedShow> builder)
    {
        builder.ToTable("tracked_shows");
        builder.HasKey(s => s.Id);
        builder.Ignore(s => s.DomainEvents);
        builder.Ignore(s => s.IsLinked);
        builder.Ignore(s => s.IsOwnerDecision);
        builder.Ignore(s => s.HoldsTmdbData);
        builder.Ignore(s => s.TmdbDataObtainedAtUtc);
        builder.HasOne<Library>().WithMany().HasForeignKey(s => s.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.LibraryId, s.ShowTitle, s.ShowYear }).IsUnique();
        builder.Property(s => s.ShowTitle).IsRequired().HasMaxLength(500);
        builder.Property(s => s.ExternalName).HasMaxLength(500);
        builder.Property(s => s.ImdbId).HasMaxLength(20);
        builder.Property(s => s.LastError).HasMaxLength(2000);
        builder.Property(s => s.IgnoreNote).HasMaxLength(2000);
        builder.Property(s => s.NextEpisode)
            .HasConversion((ValueConverter)new JsonValueConverter<NextEpisodeInfo>(), JsonValueConverter<NextEpisodeInfo>.Comparer)
            .HasColumnName("next_episode");
        Json<ReferenceEpisode>(builder, "_episodes", "episodes");
        builder.Ignore(s => s.Episodes);
        Json<ShowCandidate>(builder, "_candidates", "candidates");
        builder.Ignore(s => s.Candidates);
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
