using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;

namespace Kinorascope.Infrastructure.Tmdb;

/// <summary>Registers the TMDB adapter (Full edition only).</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Adds <see cref="TmdbMetadataSource"/> as an <see cref="ISeriesMetadataSource"/> and an <see cref="IFilmMetadataSource"/> beside the
    /// other services' (one singleton, one pace for both); the handlers take it through <c>MetadataSources</c> while TMDB is turned on.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeTmdb(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<TmdbMetadataSource>();
        services.AddSingleton<ISeriesMetadataSource>(provider => provider.GetRequiredService<TmdbMetadataSource>());
        services.AddSingleton<IFilmMetadataSource>(provider => provider.GetRequiredService<TmdbMetadataSource>());
        services.AddSingleton(KnownServices.Tmdb);
        return services;
    }
}
