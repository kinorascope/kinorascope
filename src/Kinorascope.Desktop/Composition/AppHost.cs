using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Kinorascope.Application;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Settings;
using Kinorascope.Infrastructure;
using Kinorascope.Infrastructure.AnthropicApi;
using Kinorascope.Infrastructure.TvMaze;
using Kinorascope.Infrastructure.Wikidata;
#if KINORASCOPE_FULL
using Kinorascope.Infrastructure.ClaudeCli;
using Kinorascope.Infrastructure.Tmdb;
#endif
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Logging;
using Kinorascope.Infrastructure.Media;
using Kinorascope.Infrastructure.Persistence;
using Kinorascope.Desktop.Services;
using Kinorascope.Desktop.ViewModels;
using Kinorascope.Desktop.Views;

namespace Kinorascope.Desktop.Composition;

/// <summary>Composition root of the WPF application (Generic Host, DI, NLog).</summary>
public static class AppHost
{
    /// <summary>Gets the edition this build is — the build's <c>KINORASCOPE_FULL</c> constant decides it.</summary>
#if KINORASCOPE_FULL
    public static AppEdition Edition => AppEdition.Full;
#else
    public static AppEdition Edition => AppEdition.Store;
#endif

    /// <summary>Builds the host for a data folder.</summary>
    /// <param name="layout">The data folder layout.</param>
    /// <returns>The host (not started).</returns>
    public static IHost Build(DataFolderLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddKinorascopeLogging(layout.LogsRoot, "Info");
        builder.Services
            .AddKinorascopeInfrastructure(layout)
            .AddKinorascopePersistence()
            .AddKinorascopeMedia()
            .AddKinorascopeApplication()
            .AddKinorascopeEditionServices()
            .AddKinorascopeWpf();
        return builder.Build();
    }

    /// <summary>Creates folders, migrates the database, protects the libraries and validates the data folder.</summary>
    /// <param name="host">The host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    /// <exception cref="InvalidOperationException">The data folder lies inside a library (the libraries are only read).</exception>
    public static async Task InitializeAsync(IHost host, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        var services = host.Services;
        var layout = services.GetRequiredService<DataFolderLayout>();
        Infrastructure.DependencyInjection.EnsureDataFolder(layout, services.GetRequiredService<GuardedFileSystem>());
        LoggingSetup.ChangeMinimumLevel(services.GetRequiredService<ISettingsStore>().Current.General.LogLevel);

        using (var scope = services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync(cancellationToken).ConfigureAwait(true);
            await scope.ServiceProvider.GetRequiredService<LibraryRootsSynchronizer>().SynchronizeAsync(cancellationToken).ConfigureAwait(true);
        }

        // The size history starts once from the catalogue as it stands, dated each library's last scan.
        using (var scope = services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<RecordStorageBaselineHandler>().HandleAsync(cancellationToken).ConfigureAwait(true);
        }

        if (services.GetRequiredService<IReadOnlyLibraryGuard>().IsInsideLibrary(layout.Root))
        {
            throw new InvalidOperationException($"The data folder '{layout.Root}' is inside a library — the libraries are only read.");
        }

        var edition = services.GetRequiredService<EditionInfo>();
        services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AppHost)).LogInformation(
            "Kinorascope {Version} ({Edition} edition: {Services}) started with data folder {DataFolder}", typeof(AppHost).Assembly.GetName().Version,
            edition.Edition, string.Join(", ", edition.Services.Select(service => service.Id)), layout.Root);
    }

    /// <summary>
    /// Adds the online services: the Anthropic API, TVmaze and Wikidata in both editions, and what only the Full edition builds in (TMDB, Claude Code) — the
    /// only place that decides it — then the edition's <see cref="EditionInfo"/> from the plug-ins every adapter registered.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeEditionServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddKinorascopeAnthropicApi().AddKinorascopeTvMaze().AddKinorascopeWikidata();
#if KINORASCOPE_FULL
        services.AddKinorascopeClaudeCli().AddKinorascopeTmdb();
#endif
        services.AddSingleton(provider => new EditionInfo(Edition, provider.GetServices<ServicePlugin>()));
        return services;
    }

    /// <summary>Adds the WPF services, view models and the main window.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeWpf(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<UseCaseRunner>();
        services.AddSingleton<ToastService>();
        services.AddSingleton<DataChangeHub>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<AiCapability>();
        services.AddSingleton<SyncFollowUps>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<MissingItemsRemoval>();
        services.AddSingleton<Navigator>();
        services.AddSingleton<QuotaWidgetViewModel>();
        services.AddSingleton<ActivityBoard>();
        services.AddSingleton<FfmpegForEncoding>();
        services.AddSingleton<TrayStatusViewModel>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<CatalogViewModel>();
        services.AddSingleton<LibrariesViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<ClaudeUsageViewModel>();
        services.AddSingleton<AnalysisViewModel>();
        services.AddSingleton<ReviewViewModel>();
        services.AddSingleton<CompletenessViewModel>();
        services.AddSingleton<DuplicatesViewModel>();
        services.AddSingleton<FilmSeriesViewModel>();
        services.AddSingleton<HealthViewModel>();
        services.AddSingleton<BitratePageViewModel>();
        services.AddTransient<BitrateViewModel>();
        services.AddSingleton<BitrateRemoval>();
        services.AddSingleton<EncodeViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddTransient<ItemDetailViewModel>();
        services.AddSingleton<MainWindow>();

        // Resumes interrupted / quota-paused jobs and stops the pipeline cleanly on exit.
        services.AddHostedService<JobRunnerHostedService>();

        // Re-queues an encode interrupted by the last exit and stops the encode queue on exit.
        services.AddHostedService<TranscodeQueueHostedService>();

        // A finished encode gets its graphs measured; the measurement line stops on exit.
        services.AddHostedService<BitrateHostedService>();

        // TMDB data no older than six months: refreshed in the background, removed when it cannot be (TMDB's terms).
        services.AddHostedService<TmdbDataAgeHostedService>();
        return services;
    }
}
