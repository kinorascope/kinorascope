using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Catalog;

/// <summary>Keeps the read-only guard's library roots in sync with the database (Rule #1).</summary>
/// <param name="libraries">Library repository.</param>
/// <param name="guard">The read-only guard.</param>
public sealed class LibraryRootsSynchronizer(ILibraryRepository libraries, IReadOnlyLibraryGuard guard)
{
    /// <summary>Loads every library root and hands it to the guard.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task SynchronizeAsync(CancellationToken cancellationToken)
    {
        var all = await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false);
        guard.SetLibraryRoots(all.Select(l => l.RootPath));
    }
}

/// <summary>Registers a library.</summary>
/// <param name="Name">Display name.</param>
/// <param name="RootPath">Absolute root folder.</param>
/// <param name="Kind">Movies or series.</param>
/// <param name="ScoringProfile">SD- or HD-oriented defaults.</param>
public sealed record AddLibraryCommand(string Name, string RootPath, LibraryKind Kind, ScoringProfile ScoringProfile);

/// <summary>Handles <see cref="AddLibraryCommand"/>.</summary>
public sealed class AddLibraryHandler(
    ILibraryRepository libraries,
    IMediaFileScanner scanner,
    IDataFolder dataFolder,
    IUnitOfWork unitOfWork,
    LibraryRootsSynchronizer rootsSynchronizer,
    IClock clock,
    ILogger<AddLibraryHandler> logger)
{
    /// <summary>Validates and registers the library.</summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new library id, or why it was rejected.</returns>
    public async Task<Result<LibraryId>> HandleAsync(AddLibraryCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        string root;
        try
        {
            root = LibraryPathRules.NormalizeRoot(command.RootPath);
        }
        catch (DomainException ex)
        {
            return Result.Failure<LibraryId>(new Error("Library.InvalidPath", ex.Message));
        }

        if (string.IsNullOrWhiteSpace(command.Name))
        {
            return Result.Failure<LibraryId>(new Error("Library.NameRequired", "A library name is required."));
        }

        if (!scanner.FolderExists(root))
        {
            return Result.Failure<LibraryId>(new Error("Library.FolderNotFound", $"Folder '{root}' does not exist or cannot be read."));
        }

        if (LibraryPathRules.Overlaps(root, dataFolder.Root))
        {
            return Result.Failure<LibraryId>(new Error(
                "Library.ContainsDataFolder",
                $"The data folder '{dataFolder.Root}' must not be inside a library (the libraries are only read)."));
        }

        var existing = await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false);
        if (existing.FirstOrDefault(l => LibraryPathRules.Overlaps(l.RootPath, root)) is { } overlapping)
        {
            return Result.Failure<LibraryId>(new Error(
                "Library.Overlaps", $"'{root}' overlaps the existing library '{overlapping.Name}' ({overlapping.RootPath})."));
        }

        var library = Library.Create(command.Name, root, command.Kind, command.ScoringProfile, clock.UtcNow);
        libraries.Add(library);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await rootsSynchronizer.SynchronizeAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Library {LibraryName} added at {RootPath} ({Kind}, {Profile})", library.Name, library.RootPath, library.Kind, library.ScoringProfile);
        return Result.Success(library.Id);
    }
}

/// <summary>Changes a library's settings.</summary>
/// <param name="Id">Library id.</param>
/// <param name="Name">New name.</param>
/// <param name="IsEnabled">Enabled flag.</param>
/// <param name="AiMode">AI mode.</param>
/// <param name="FramesPerItem">Frames per item.</param>
/// <param name="ModelAlias">Model alias, or <see langword="null"/> to follow the default model of the settings.</param>
/// <param name="Priority">Priority.</param>
/// <param name="SeriesSampling">Series sampling mode.</param>
/// <param name="Weights">Scoring weights (Ai, Technical, Metrics, ProvisionalTechnical, ProvisionalMetrics), or <see langword="null"/> to keep.</param>
/// <param name="VideoExtensions">Video extensions, or <see langword="null"/> to keep.</param>
/// <param name="ExcludedFolderNames">Excluded folder names, or <see langword="null"/> to keep.</param>
public sealed record UpdateLibraryCommand(
    LibraryId Id,
    string Name,
    bool IsEnabled,
    AiMode AiMode,
    int FramesPerItem,
    string? ModelAlias,
    LibraryPriority Priority,
    SeriesSamplingMode SeriesSampling,
    double[]? Weights,
    IReadOnlyList<string>? VideoExtensions,
    IReadOnlyList<string>? ExcludedFolderNames);

/// <summary>Handles <see cref="UpdateLibraryCommand"/>.</summary>
public sealed class UpdateLibraryHandler(ILibraryRepository libraries, IUnitOfWork unitOfWork, ILogger<UpdateLibraryHandler> logger)
{
    /// <summary>Applies the changes.</summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success or why the change was rejected.</returns>
    public async Task<Result> HandleAsync(UpdateLibraryCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var library = await libraries.GetAsync(command.Id, cancellationToken).ConfigureAwait(false);
        if (library is null)
        {
            return Result.Failure(new Error("Library.NotFound", $"Library {command.Id} does not exist."));
        }

        try
        {
            library.Rename(command.Name);
            if (command.IsEnabled)
            {
                library.Enable();
            }
            else
            {
                library.Disable();
            }

            library.ChangeAnalysisPolicy(AnalysisPolicy.Create(
                command.AiMode, command.FramesPerItem, command.ModelAlias, command.Priority, command.SeriesSampling));
            if (command.Weights is { Length: 5 } w)
            {
                library.ChangeScoringWeights(ScoringWeights.Create(w[0], w[1], w[2], w[3], w[4]));
            }

            if (command.VideoExtensions is not null || command.ExcludedFolderNames is not null)
            {
                library.ChangeScanOptions(ScanOptions.Create(
                    command.VideoExtensions ?? library.ScanOptions.VideoExtensions,
                    command.ExcludedFolderNames ?? library.ScanOptions.ExcludedFolderNames));
            }
        }
        catch (DomainException ex)
        {
            return Result.Failure(new Error("Library.Invalid", ex.Message));
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Library {LibraryName} updated", library.Name);
        return Result.Success();
    }
}

/// <summary>Removes a library with its catalogue rows and cached frames — never touches the media files.</summary>
/// <param name="Id">Library id.</param>
public sealed record RemoveLibraryCommand(LibraryId Id);

/// <summary>Handles <see cref="RemoveLibraryCommand"/>.</summary>
public sealed class RemoveLibraryHandler(
    ILibraryRepository libraries,
    IMediaItemRepository items,
    IFrameStore frameStore,
    IUnitOfWork unitOfWork,
    LibraryRootsSynchronizer rootsSynchronizer,
    ILogger<RemoveLibraryHandler> logger)
{
    /// <summary>Removes the library.</summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success or why it failed.</returns>
    public async Task<Result> HandleAsync(RemoveLibraryCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var library = await libraries.GetAsync(command.Id, cancellationToken).ConfigureAwait(false);
        if (library is null)
        {
            return Result.Failure(new Error("Library.NotFound", $"Library {command.Id} does not exist."));
        }

        var deleted = await items.DeleteByLibraryAsync(library.Id, cancellationToken).ConfigureAwait(false);
        frameStore.DeleteLibrary(library.Id);
        libraries.Remove(library);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await rootsSynchronizer.SynchronizeAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Library {LibraryName} removed with {ItemCount} catalogue items (media files untouched)", library.Name, deleted);
        return Result.Success();
    }
}

/// <summary>Returns per-library statistics.</summary>
/// <param name="readModel">The catalogue read model.</param>
public sealed class GetLibrarySummariesHandler(ICatalogReadModel readModel)
{
    /// <summary>Loads the summaries.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summaries.</returns>
    public Task<IReadOnlyList<LibrarySummary>> HandleAsync(CancellationToken cancellationToken) =>
        readModel.GetLibrarySummariesAsync(cancellationToken);
}
