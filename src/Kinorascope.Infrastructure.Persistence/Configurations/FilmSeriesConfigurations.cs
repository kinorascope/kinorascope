using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Kinorascope.Domain.Collection;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="TrackedFilm"/> to <c>tracked_films</c> (a film's TMDB match): one row per film key, candidates as JSON.</summary>
internal sealed class TrackedFilmConfiguration : IEntityTypeConfiguration<TrackedFilm>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TrackedFilm> builder)
    {
        builder.ToTable("tracked_films");
        builder.HasKey(f => f.Id);
        builder.Ignore(f => f.DomainEvents);
        builder.Ignore(f => f.IsLinked);
        builder.Ignore(f => f.IsOwnerDecision);
        builder.Ignore(f => f.HoldsTmdbData);
        builder.Ignore(f => f.TmdbDataObtainedAtUtc);
        builder.HasIndex(f => f.FilmKey).IsUnique();
        builder.HasIndex(f => f.CollectionId);
        builder.Property(f => f.FilmKey).IsRequired().HasMaxLength(600);
        builder.Property(f => f.Title).IsRequired().HasMaxLength(500);
        builder.Property(f => f.ExternalTitle).HasMaxLength(500);
        builder.Property(f => f.CollectionName).HasMaxLength(500);
        builder.Property(f => f.LastError).HasMaxLength(2000);
        builder.Property(f => f.MatchSource).HasMaxLength(20);
        builder.Property(f => f.MediaServerId).HasMaxLength(40);
        builder.Property(f => f.RuntimeMinutes);
        builder.Property<List<FilmCandidate>>("_candidates")
            .HasField("_candidates")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("candidates")
            .HasConversion(new JsonValueConverter<List<FilmCandidate>>(), JsonValueConverter<List<FilmCandidate>>.Comparer);
        builder.Ignore(f => f.Candidates);
    }
}

/// <summary>Maps <see cref="FilmCollection"/> to <c>film_collections</c> (a TMDB film series): its films and the user's ignores as JSON.</summary>
internal sealed class FilmCollectionConfiguration : IEntityTypeConfiguration<FilmCollection>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<FilmCollection> builder)
    {
        builder.ToTable("film_collections");
        builder.HasKey(c => c.Id);
        builder.Ignore(c => c.DomainEvents);
        builder.Ignore(c => c.HoldsTmdbData);
        builder.Ignore(c => c.TmdbDataObtainedAtUtc);
        builder.HasIndex(c => c.ExternalId).IsUnique();
        builder.Property(c => c.Name).IsRequired().HasMaxLength(500);
        builder.Property<List<CollectionPart>>("_parts")
            .HasField("_parts")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("parts")
            .HasConversion(new JsonValueConverter<List<CollectionPart>>(), JsonValueConverter<List<CollectionPart>>.Comparer);
        builder.Ignore(c => c.Parts);
        builder.Property<List<int>>("_ignoredParts")
            .HasField("_ignoredParts")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("ignored_parts")
            .HasConversion(new JsonValueConverter<List<int>>(), JsonValueConverter<List<int>>.Comparer);
        builder.Ignore(c => c.IgnoredParts);
    }
}
