using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Reports;
using Kinorascope.Application.Transcoding;
using Kinorascope.Application.Usage;
using Kinorascope.Infrastructure.Persistence.ReadModels;
using Kinorascope.Infrastructure.Persistence.Repositories;

namespace Kinorascope.Infrastructure.Persistence;

/// <summary>Registers the persistence layer.</summary>
public static class DependencyInjection
{
    /// <summary>Adds the EF Core context (scoped, SQLite <c>catalog.db3</c> in the data folder), repositories and read model.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopePersistence(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddDbContext<KinorascopeDbContext>((provider, options) =>
        {
            var dataFolder = provider.GetRequiredService<IDataFolder>();
            // Aggregates load at most two small owned collections (≈ 6 frames × ≈ 2 verdicts): one query is cheaper than splitting.
            options.UseSqlite(BuildConnectionString(dataFolder.DatabasePath), sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery))
                .UseSnakeCaseNamingConvention();
        });

        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<KinorascopeDbContext>());
        services.AddScoped<ILibraryRepository, LibraryRepository>();
        services.AddScoped<IMediaItemRepository, MediaItemRepository>();
        services.AddScoped<IQualityAnalysisRepository, QualityAnalysisRepository>();
        services.AddScoped<IUsageRepository, UsageRepository>();
        services.AddScoped<ICatalogReadModel, CatalogReadModel>();
        services.AddScoped<IAnalysisDatasetSource, AnalysisDatasetSource>();
        services.AddScoped<IAnalysisJobRepository, AnalysisJobRepository>();
        services.AddScoped<IJobReadModel, JobReadModel>();
        services.AddScoped<IReportReadModel, ReportReadModel>();
        services.AddScoped<ITrackedShowRepository, TrackedShowRepository>();
        services.AddScoped<ITranscodeEntryRepository, TranscodeEntryRepository>();
        services.AddScoped<ILibraryHistoryRepository, LibraryHistoryRepository>();
        services.AddScoped<IDuplicateIgnoreRepository, DuplicateIgnoreRepository>();
        services.AddScoped<IEncodeExclusionRepository, EncodeExclusionRepository>();
        services.AddScoped<ITrackedFilmRepository, TrackedFilmRepository>();
        services.AddScoped<IFilmCollectionRepository, FilmCollectionRepository>();
        services.AddSingleton<IMediaServerLibrary, MediaServers.PlexLibraryReader>();
        services.AddScoped<Application.Health.IFileHealthRepository, FileHealthRepository>();
        services.AddScoped<Application.Health.IHealthFileReadModel, HealthFileReadModel>();
        services.AddScoped<Application.Bitrate.IBitrateProfileRepository, BitrateProfileRepository>();
        services.AddScoped<IOwnedEpisodeReadModel, OwnedEpisodeReadModel>();
        services.AddScoped<DatabaseInitializer>();
        return services;
    }

    /// <summary>Builds the SQLite connection string.</summary>
    /// <param name="databasePath">Absolute database path.</param>
    /// <returns>The connection string.</returns>
    public static string BuildConnectionString(string databasePath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Pooling = true,
        }.ToString();
}

/// <summary>Applies migrations and switches the database to WAL mode at startup.</summary>
/// <param name="db">The context.</param>
public sealed class DatabaseInitializer(KinorascopeDbContext db)
{
    /// <summary>Creates or upgrades the database.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
    }
}
