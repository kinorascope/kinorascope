using Kinorascope.Application.OnlineServices;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>
/// The reference databases the edition built in, as the user set them: for a capability the ones turned on, in the
/// user's order. Every adapter registers its <see cref="ISeriesMetadataSource"/> / <see cref="IFilmMetadataSource"/> beside the others;
/// the handlers ask here instead of taking one source, so a service turned off is never called and the next one in the order answers.
/// Where no service is on (or the edition has none) the first source is <see cref="UnavailableMetadataSource.Instance"/>.
/// </summary>
/// <param name="shows">Every built-in source for shows.</param>
/// <param name="films">Every built-in source for films.</param>
/// <param name="registry">The services, their switches and their order.</param>
public sealed class MetadataSources(IEnumerable<ISeriesMetadataSource> shows, IEnumerable<IFilmMetadataSource> films, OnlineServiceRegistry registry)
{
    /// <summary>Error code: no service that could do it is turned on.</summary>
    public const string NoServiceCode = "Collection.NoService";

    private readonly IReadOnlyList<ISeriesMetadataSource> _shows = [.. shows];
    private readonly IReadOnlyList<IFilmMetadataSource> _films = [.. films];

    /// <summary>Returns the show sources turned on that supply a capability, in the user's order.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The sources (empty when none is on).</returns>
    public IReadOnlyList<ISeriesMetadataSource> ShowSources(ServiceCapability capability) =>
        [.. registry.Order(capability).Select(service => _shows.FirstOrDefault(source => source.Service == service)).OfType<ISeriesMetadataSource>()];

    /// <summary>Returns the film sources turned on that supply a capability, in the user's order.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The sources (empty when none is on).</returns>
    public IReadOnlyList<IFilmMetadataSource> FilmSources(ServiceCapability capability) =>
        [.. registry.Order(capability).Select(service => _films.FirstOrDefault(source => source.Service == service)).OfType<IFilmMetadataSource>()];

    /// <summary>Returns the first show source turned on for a capability.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The source, or the placeholder.</returns>
    public ISeriesMetadataSource FirstShowSource(ServiceCapability capability) => ShowSources(capability).FirstOrDefault() ?? UnavailableMetadataSource.Instance;

    /// <summary>Returns the first film source turned on for a capability.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The source, or the placeholder.</returns>
    public IFilmMetadataSource FirstFilmSource(ServiceCapability capability) => FilmSources(capability).FirstOrDefault() ?? UnavailableMetadataSource.Instance;

    /// <summary>Returns one service's show source when it is built in and turned on (the refresh of that service's own data).</summary>
    /// <param name="service">The service.</param>
    /// <returns>The source, or the placeholder.</returns>
    public ISeriesMetadataSource ShowSourceIfOn(ServiceId service) =>
        registry.IsOn(service) ? BuiltInShowSource(service) : UnavailableMetadataSource.Instance;

    /// <summary>Returns one service's film source when it is built in and turned on (the refresh of that service's own data).</summary>
    /// <param name="service">The service.</param>
    /// <returns>The source, or the placeholder.</returns>
    public IFilmMetadataSource FilmSourceIfOn(ServiceId service) =>
        registry.IsOn(service) ? _films.FirstOrDefault(source => source.Service == service) ?? UnavailableMetadataSource.Instance : UnavailableMetadataSource.Instance;

    /// <summary>Returns one service's show source whether it is on or not — Settings' key test.</summary>
    /// <param name="service">The service.</param>
    /// <returns>The source, or the placeholder when the edition has none.</returns>
    public ISeriesMetadataSource BuiltInShowSource(ServiceId service) => _shows.FirstOrDefault(source => source.Service == service) ?? UnavailableMetadataSource.Instance;

    /// <summary>Returns whether a source is the placeholder (no service on).</summary>
    /// <param name="source">The source.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsNone(ISeriesMetadataSource source) => ReferenceEquals(source, UnavailableMetadataSource.Instance);

    /// <summary>Returns whether a source is the placeholder (no service on).</summary>
    /// <param name="source">The source.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsNone(IFilmMetadataSource source) => ReferenceEquals(source, UnavailableMetadataSource.Instance);
}
