using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Assessment;
using Kinorascope.Infrastructure.ClaudeCli.Discovery;
using Kinorascope.Infrastructure.ClaudeCli.Execution;
using Kinorascope.Infrastructure.ClaudeCli.Usage;
using Kinorascope.Domain.Common;

namespace Kinorascope.Infrastructure.ClaudeCli;

/// <summary>Registers the Claude Code CLI adapter.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Adds the CLI's <see cref="IVisionQualityAssessor"/> beside the other providers' and its <see cref="IAiQuotaProbe"/> and
    /// <see cref="IAiProviderHealthCheck"/> (they replace the <c>UnavailableAiProvider</c> placeholders).
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeClaudeCli(this IServiceCollection services)
    {
        services.AddSingleton<ClaudeExecutableLocator>();
        services.AddSingleton<ClaudeCliRunner>();
        services.AddSingleton<IVisionQualityAssessor, ClaudeCliVisionAssessor>();
        services.Replace(ServiceDescriptor.Singleton<IAiQuotaProbe, ClaudeCliQuotaProbe>());
        services.Replace(ServiceDescriptor.Singleton<IAiProviderHealthCheck, ClaudeCliHealthCheck>());
        services.AddSingleton(KnownServices.ClaudeCode);
        return services;
    }
}
