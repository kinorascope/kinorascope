using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Kinorascope.Domain.Collection;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="TrackedFilm"/> to <c>tracked_films</c> (one row per film key) and its links to the services to
/// <c>tracked_film_links</c> — one row per film and service, the match, the candidates and the service's facts as JSON.
/// </summary>
internal sealed class TrackedFilmConfiguration : IEntityTypeConfiguration<TrackedFilm>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TrackedFilm> builder)
    {
        builder.ToTable("tracked_films");
        builder.HasKey(f => f.Id);
        builder.Ignore(f => f.DomainEvents);
        builder.Ignore(f => f.ServerKey);
        builder.HasIndex(f => f.FilmKey).IsUnique();
        builder.Property(f => f.FilmKey).IsRequired().HasMaxLength(600);
        builder.Property(f => f.Title).IsRequired().HasMaxLength(500);
        builder.OwnsMany(f => f.Links, link =>
        {
            link.ToTable("tracked_film_links");
            link.WithOwner().HasForeignKey("tracked_film_id");
            link.HasKey("tracked_film_id", nameof(FilmLink.Service));
            ServiceLinkMapping.Map(link);
            link.Property(l => l.Facts)
                .HasConversion((ValueConverter)new JsonValueConverter<FilmFacts>(), JsonValueConverter<FilmFacts>.Comparer)
                .HasColumnName("facts");
            link.Ignore(l => l.SeriesId);
            link.Ignore(l => l.SeriesName);
            link.Ignore(l => l.RuntimeMinutes);
        });
        builder.Navigation(f => f.Links).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>
/// Maps <see cref="FilmCollection"/> to <c>film_collections</c> (a film series of one service): its films and the user's ignores as JSON;
/// unique per service and id.
/// </summary>
internal sealed class FilmCollectionConfiguration : IEntityTypeConfiguration<FilmCollection>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<FilmCollection> builder)
    {
        builder.ToTable("film_collections");
        builder.HasKey(c => c.Id);
        builder.Ignore(c => c.DomainEvents);
        builder.Ignore(c => c.HoldsData);
        builder.Ignore(c => c.DataObtainedAtUtc);
        builder.Property(c => c.Service).IsRequired().HasMaxLength(32);
        builder.Property(c => c.ExternalId).IsRequired().HasMaxLength(64);
        builder.HasIndex(c => new { c.Service, c.ExternalId }).IsUnique();
        builder.Property(c => c.Name).IsRequired().HasMaxLength(500);
        builder.Property<List<SeriesPart>>("_parts")
            .HasField("_parts")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("parts")
            .HasConversion(new JsonValueConverter<List<SeriesPart>>(), JsonValueConverter<List<SeriesPart>>.Comparer);
        builder.Ignore(c => c.Parts);
        builder.Property<List<string>>("_ignoredParts")
            .HasField("_ignoredParts")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("ignored_parts")
            .HasConversion(new JsonValueConverter<List<string>>(), JsonValueConverter<List<string>>.Comparer);
        builder.Ignore(c => c.IgnoredParts);
    }
}

/// <summary>The columns every link to a service has (<see cref="ServiceLink"/>), shared by the show and the film links.</summary>
internal static class ServiceLinkMapping
{
    /// <summary>Maps the shared columns of a link.</summary>
    /// <typeparam name="TOwner">The owning aggregate (a tracked show or film).</typeparam>
    /// <typeparam name="TLink">The link type.</typeparam>
    /// <param name="link">The owned collection's builder.</param>
    public static void Map<TOwner, TLink>(OwnedNavigationBuilder<TOwner, TLink> link)
        where TOwner : class
        where TLink : ServiceLink
    {
        link.Property(l => l.Service).IsRequired().HasMaxLength(32);
        link.Property(l => l.State).IsRequired().HasMaxLength(20);
        link.Property(l => l.Source).IsRequired().HasMaxLength(20);
        link.Property(l => l.ExternalId).HasMaxLength(64);
        link.Property(l => l.Name).HasMaxLength(500);
        link.Property(l => l.LastError).HasMaxLength(2000);
        link.Property<List<LinkCandidate>>("_candidates")
            .HasField("_candidates")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("candidates")
            .HasConversion(new JsonValueConverter<List<LinkCandidate>>(), JsonValueConverter<List<LinkCandidate>>.Comparer);
        link.Ignore(l => l.Candidates);
        link.Ignore(l => l.IsLinked);
        link.Ignore(l => l.IsOwnerDecision);
        link.Ignore(l => l.HoldsData);
        link.Ignore(l => l.DataObtainedAtUtc);
    }
}
