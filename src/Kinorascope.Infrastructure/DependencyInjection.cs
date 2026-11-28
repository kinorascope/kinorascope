using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Metadata;
using Kinorascope.Infrastructure.Processes;
using Kinorascope.Infrastructure.Security;
using Kinorascope.Infrastructure.Storage;

namespace Kinorascope.Infrastructure;

/// <summary>System clock.</summary>
public sealed class SystemClock : IClock
{
    /// <inheritdoc />
    public DateTime UtcNow => DateTime.UtcNow;
}

/// <summary>Registers the shared infrastructure adapters.</summary>
public static class DependencyInjection
{
    /// <summary>Adds the infrastructure services for the given data folder.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="layout">The resolved data folder layout.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeInfrastructure(this IServiceCollection services, DataFolderLayout layout)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(layout);

        services.AddSingleton(layout);
        services.AddSingleton<IDataFolder>(layout);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IReadOnlyLibraryGuard, ReadOnlyLibraryGuard>();
        services.AddSingleton<GuardedFileSystem>();
        services.AddSingleton<Application.Health.ILibraryExtensionChanger, LibraryExtensionChanger>();
        services.AddSingleton<IJobRunnerLock, JobRunnerLock>();
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<PhysicalDiskResolver>();
        services.AddSingleton<IDiskConcurrencyLimiter, DiskConcurrencyLimiter>();
        services.AddSingleton<IMediaFileScanner, FileSystemMediaScanner>();
        services.AddSingleton<IDriveSpaceReader, DriveSpaceReader>();
        services.AddSingleton<IFrameStore, FrameStore>();
        services.AddSingleton<ITempFileStore, TempFileStore>();
        services.AddSingleton<IExportWriter, ExportWriter>();
        services.AddSingleton<ExternalProcessRunner>();
        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.AddSingleton<TmdbMetadataSource>();
        services.AddSingleton<ISeriesMetadataSource>(provider => provider.GetRequiredService<TmdbMetadataSource>());
        services.AddSingleton<IFilmMetadataSource>(provider => provider.GetRequiredService<TmdbMetadataSource>());
        return services;
    }

    /// <summary>Creates the data folder structure through the guarded file system.</summary>
    /// <param name="layout">The layout.</param>
    /// <param name="fileSystem">The guarded file system.</param>
    public static void EnsureDataFolder(DataFolderLayout layout, GuardedFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fileSystem);
        foreach (var folder in layout.RequiredFolders)
        {
            fileSystem.CreateDirectory(folder);
        }
    }
}
