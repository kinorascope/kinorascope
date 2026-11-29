using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Usage;

namespace Kinorascope.Infrastructure.AnthropicApi;

/// <summary>Registers Claude through the user's own Anthropic API key (both editions).</summary>
public static class DependencyInjection
{
    /// <summary>Adds the API's <see cref="IVisionQualityAssessor"/> beside the other providers', its key test and its plug-in.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeAnthropicApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<AnthropicApiClients>();
        services.AddSingleton<IVisionQualityAssessor, AnthropicApiVisionAssessor>();
        services.AddSingleton<IApiKeyTester, AnthropicApiKeyTester>();
        services.AddSingleton(KnownServices.AnthropicApi);
        return services;
    }
}
