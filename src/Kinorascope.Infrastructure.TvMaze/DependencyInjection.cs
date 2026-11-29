using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;

namespace Kinorascope.Infrastructure.TvMaze;

/// <summary>Registers TVmaze (both editions).</summary>
public static class DependencyInjection
{
    /// <summary>Adds <see cref="TvMazeSeriesSource"/> as an <see cref="ISeriesMetadataSource"/> beside the other services' and its plug-in.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeTvMaze(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<TvMazeSeriesSource>();
        services.AddSingleton<ISeriesMetadataSource>(provider => provider.GetRequiredService<TvMazeSeriesSource>());
        services.AddSingleton(KnownServices.TvMaze);
        return services;
    }
}
