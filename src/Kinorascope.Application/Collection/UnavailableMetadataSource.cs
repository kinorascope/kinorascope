using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>
/// The reference database where none is at hand (<see cref="MetadataSources"/>): no service that could answer is turned on, or the
/// edition has none (the Store edition has no TMDB). It is never configured; every call fails with
/// <see cref="MetadataFailureKind.Unauthorized"/>, which stops a check at once.
/// </summary>
public sealed class UnavailableMetadataSource : ISeriesMetadataSource, IFilmMetadataSource
{
    private const string Message = "No reference database is turned on.";
    private static readonly Uri NoPage = new("about:blank");

    private UnavailableMetadataSource()
    {
    }

    /// <summary>Gets the one placeholder.</summary>
    public static UnavailableMetadataSource Instance { get; } = new();

    /// <inheritdoc cref="ISeriesMetadataSource.Service" />
    public ServiceId Service { get; } = new("none");

    /// <inheritdoc cref="ISeriesMetadataSource.Name" />
    public string Name => "none";

    /// <inheritdoc cref="ISeriesMetadataSource.IsConfigured" />
    public bool IsConfigured => false;

    /// <inheritdoc />
    public Task<IReadOnlyList<ShowSearchHit>> SearchShowsAsync(string title, int? year, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<ShowSearchHit?> FindByImdbIdAsync(string imdbId, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<ShowReference> GetShowAsync(int externalId, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<string> TestConnectionAsync(string? candidateKey, CancellationToken cancellationToken) => Task.FromResult(Message);

    /// <inheritdoc />
    public Uri ShowPage(int externalId) => NoPage;

    /// <inheritdoc />
    public Task<IReadOnlyList<FilmSearchHit>> SearchFilmsAsync(string title, int? year, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<FilmSearchHit?> FindFilmByImdbIdAsync(string imdbId, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<FilmReference> GetFilmAsync(int externalId, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Task<CollectionReference> GetCollectionAsync(int collectionId, CancellationToken cancellationToken) => throw Unavailable();

    /// <inheritdoc />
    public Uri FilmPage(int externalId) => NoPage;

    /// <inheritdoc />
    public Uri CollectionPage(int collectionId) => NoPage;

    private static MetadataSourceException Unavailable() => new(MetadataFailureKind.Unauthorized, Message);
}
