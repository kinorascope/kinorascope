using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;

namespace Kinorascope.Infrastructure.Wikidata;

/// <summary>Registers Wikidata (both editions).</summary>
public static class DependencyInjection
{
    /// <summary>Adds <see cref="WikidataFilmSource"/> as an <see cref="IFilmCrosswalkSource"/> and its plug-in.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeWikidata(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<WikidataFilmSource>();
        services.AddSingleton<IFilmCrosswalkSource>(provider => provider.GetRequiredService<WikidataFilmSource>());
        services.AddSingleton(KnownServices.Wikidata);
        return services;
    }
}
