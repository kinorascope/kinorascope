using System.Globalization;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.OnlineServices;

/// <summary>The public web pages of a service's entries (to open in the browser), or <see langword="null"/> where the service has none.</summary>
public static class ServicePages
{
    /// <summary>Returns a film's page.</summary>
    /// <param name="service">The service.</param>
    /// <param name="id">The film's id there.</param>
    /// <returns>The page, or <see langword="null"/>.</returns>
    public static Uri? Film(ServiceId service, string? id) => Page(service, id, "https://www.themoviedb.org/movie/{0}", null);

    /// <summary>Returns a show's page.</summary>
    /// <param name="service">The service.</param>
    /// <param name="id">The show's id there.</param>
    /// <returns>The page, or <see langword="null"/>.</returns>
    public static Uri? Show(ServiceId service, string? id) => Page(service, id, "https://www.themoviedb.org/tv/{0}", "https://www.tvmaze.com/shows/{0}");

    /// <summary>Returns a film series' page.</summary>
    /// <param name="service">The service.</param>
    /// <param name="id">The series' id there.</param>
    /// <returns>The page, or <see langword="null"/>.</returns>
    public static Uri? Series(ServiceId service, string? id) => Page(service, id, "https://www.themoviedb.org/collection/{0}", null);

    private static Uri? Page(ServiceId service, string? id, string tmdb, string? tvMaze)
    {
        if (string.IsNullOrWhiteSpace(id) || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return null;
        }

        var pattern = service == ServiceId.Tmdb ? tmdb
            : service == ServiceId.TvMaze ? tvMaze
            : service == ServiceId.Wikidata ? "https://www.wikidata.org/wiki/{0}"
            : service == ServiceId.Imdb ? "https://www.imdb.com/title/{0}/"
            : null;
        return pattern is null ? null : new Uri(string.Format(CultureInfo.InvariantCulture, pattern, id));
    }
}
