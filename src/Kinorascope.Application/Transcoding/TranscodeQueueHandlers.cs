using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>A source to queue: a catalogue item's file or a file outside the catalogue.</summary>
/// <param name="Path">Absolute path.</param>
/// <param name="Title">Display title.</param>
/// <param name="MediaItemId">The catalogue item, or <see langword="null"/>.</param>
/// <param name="LibraryRelativeFolder">Folder relative to the library root (catalogue items), for the output sub-folder.</param>
public sealed record TranscodeSourceRef(string Path, string Title, MediaItemId? MediaItemId, string? LibraryRelativeFolder);

/// <summary>A prepared encode: the probed source, the plan and where it would be written.</summary>
/// <param name="Source">The probed source.</param>
/// <param name="Plan">The plan.</param>
/// <param name="OutputPath">The output path.</param>
public sealed record PreparedTranscode(TranscodeSource Source, TranscodePlan Plan, string OutputPath);

/// <summary>
/// Shared steps of queuing, previewing and starting an encode: the encode folder check (Rule #1), the probe, the plan with the
/// tools' capabilities and the output path.
/// </summary>
/// <param name="probe">Source probe.</param>
/// <param name="tools">Helper tools (HDR capabilities).</param>
/// <param name="settings">Settings (encode folder, suffix, layout).</param>
/// <param name="guard">Read-only library guard.</param>
/// <param name="dataFolder">Data folder.</param>
public sealed class TranscodePreparation(
    ITranscodeSourceProbe probe,
    IHelperToolCatalog tools,
    ISettingsStore settings,
    IReadOnlyLibraryGuard guard,
    IDataFolder dataFolder)
{
    /// <summary>Checks the encode folder chosen by the user: set, absolute, outside every library and the data folder's stores.</summary>
    /// <returns>The folder, or why it cannot be used.</returns>
    public Result<string> EncodeFolder()
    {
        var folder = settings.Current.Encode?.Folder;
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
        {
            return Result.Failure<string>(new Error("Transcode.NoEncodeFolder", "Choose the encode folder first (Settings → Encode)."));
        }

        var full = Path.GetFullPath(folder);
        if (guard.IsInsideLibrary(full) || guard.IsInsideLibrary(Path.Combine(full, "x.mkv")))
        {
            return Result.Failure<string>(new Error("Transcode.FolderInLibrary", "The encode folder lies inside a media library — the libraries are only read."));
        }

        foreach (var store in new[] { dataFolder.FramesRoot, dataFolder.ToolsRoot, dataFolder.TempRoot, dataFolder.LogsRoot })
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(store));
            if (full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure<string>(new Error("Transcode.FolderInDataStore", $"The encode folder cannot lie inside the app's own folder {store}."));
            }
        }

        return Result.Success(full);
    }

    /// <summary>Probes a source and plans it with the given settings.</summary>
    /// <param name="source">The source.</param>
    /// <param name="transcodeSettings">The settings, or <see langword="null"/> for the defaults of the source's resolution.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The prepared encode, or why it cannot run.</returns>
    public async Task<Result<PreparedTranscode>> PrepareAsync(TranscodeSourceRef source, TranscodeSettings? transcodeSettings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var folder = EncodeFolder();
        if (folder.IsFailure)
        {
            return Result.Failure<PreparedTranscode>(folder.Error!);
        }

        var probed = await probe.ProbeAsync(source.Path, cancellationToken).ConfigureAwait(false);
        if (probed.IsFailure)
        {
            return Result.Failure<PreparedTranscode>(probed.Error!);
        }

        var encode = settings.Current.Encode ?? new EncodeSettings();
        var effective = transcodeSettings ?? (probed.Value.Kind == EncodeSourceKind.GoPro
            ? (encode.GoPro ?? new GoProEncodeSettings()).CreateDefaults()
            : encode.CreateDefaults(probed.Value.Resolution));
        var capabilities = await tools.GetHdrCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        var plan = TranscodePlanner.Plan(probed.Value, effective, capabilities);
        if (plan.IsFailure)
        {
            return Result.Failure<PreparedTranscode>(plan.Error!);
        }

        var output = OutputNamingPolicy.OutputPath(folder.Value, source.Path, encode.Layout, OutputNamingPolicy.SuffixFor(effective.Encoder), source.LibraryRelativeFolder);
        if (output.IsFailure)
        {
            return Result.Failure<PreparedTranscode>(output.Error!);
        }

        if (guard.IsInsideLibrary(output.Value))
        {
            return Result.Failure<PreparedTranscode>(new Error("Transcode.FolderInLibrary", "The output would lie inside a media library — the libraries are only read."));
        }

        return Result.Success(new PreparedTranscode(probed.Value, plan.Value, output.Value));
    }

    /// <summary>Plans a probed source again with other settings (another encoder of <em>Analyse &amp; suggest</em>).</summary>
    /// <param name="source">The probed source.</param>
    /// <param name="transcodeSettings">The settings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The plan, or why the encode cannot run.</returns>
    public async Task<Result<TranscodePlan>> ReplanAsync(TranscodeSource source, TranscodeSettings transcodeSettings, CancellationToken cancellationToken)
    {
        var capabilities = await tools.GetHdrCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        return TranscodePlanner.Plan(source, transcodeSettings, capabilities);
    }

    /// <summary>
    /// Builds a one-line description of a source (e.g. <c>1080p H264 · DTS 5.1 eng · 5.9 GB</c>; a GoPro clip starts with its camera and
    /// shows its length: <c>GoPro HERO11 Black · 2160p HEVC 8-bit · AAC 2ch und · 2:19 · 0.78 GB</c>).
    /// </summary>
    /// <param name="source">The source.</param>
    /// <returns>The summary.</returns>
    public static string Summarize(TranscodeSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var audio = source.Audio.FirstOrDefault();
        var audioText = audio is null ? "no audio" : $"{audio.Codec.ToUpperInvariant()} {audio.Channels}ch {audio.LanguageKey}";
        var more = source.Audio.Count() > 1 ? $" +{source.Audio.Count() - 1}" : string.Empty;
        var size = source.SizeBytes / 1e9 < 0.1 ? $"{source.SizeBytes / 1e6:0} MB" : $"{source.SizeBytes / 1e9:0.0#} GB";
        var summary = $"{source.Video.FormatLabel} {source.Video.Codec.ToUpperInvariant()} {source.Video.BitDepth}-bit · {audioText}{more}";
        if (source.GoPro is not { } goPro)
        {
            return $"{summary} · {source.SizeBytes / 1e9:0.0} GB";
        }

        var camera = goPro.Camera?.Model is { Length: > 0 } model ? (model.StartsWith("GoPro", StringComparison.OrdinalIgnoreCase) ? model : "GoPro " + model) : "GoPro";
        var length = source.Duration.TotalHours >= 1 ? source.Duration.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)
            : source.Duration.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
        return $"{camera} · {summary} · {length} · {size}";
    }

    /// <summary>Returns the title of a GoPro clip outside the catalogue: its folder (the trip) and its file name.</summary>
    /// <param name="path">The clip's path.</param>
    /// <returns>E.g. <c>2026-03-13 Lake trip · GX010123</c>.</returns>
    public static string GoProTitle(string path)
    {
        var folder = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrEmpty(folder) ? name : $"{folder} · {name}";
    }
}

/// <summary>Queue catalogue items and / or files.</summary>
/// <param name="Items">Catalogue items (every present file of each item is queued).</param>
/// <param name="Files">Files by path (drag and drop, <em>Add files…</em>); files inside a library are linked to their item.</param>
/// <param name="Settings">Settings for every new entry, or <see langword="null"/> for the defaults.</param>
/// <param name="OnlyGoPro">Queue only GoPro clips (<i>Add GoPro folder…</i>): other files are counted, not queued, and a clip whose encode exists is skipped.</param>
public sealed record AddToTranscodeQueueCommand(IReadOnlyList<MediaItemId> Items, IReadOnlyList<string> Files, TranscodeSettings? Settings = null, bool OnlyGoPro = false);

/// <summary>Outcome of queuing.</summary>
/// <param name="Added">New entries.</param>
/// <param name="Problems">One line per source that was not queued, with the reason.</param>
/// <param name="NotGoPro">Files left out because they are no GoPro clips (<see cref="AddToTranscodeQueueCommand.OnlyGoPro"/>).</param>
/// <param name="AlreadyDone">GoPro clips left out because they are already in the queue or their encode exists.</param>
public sealed record AddToTranscodeQueueResult(IReadOnlyList<TranscodeEntryId> Added, IReadOnlyList<string> Problems, int NotGoPro = 0, int AlreadyDone = 0);

/// <summary>Queues sources; every source is probed and planned first, so an impossible encode is reported at once.</summary>
/// <param name="preparation">Shared preparation.</param>
/// <param name="entries">Queue repository.</param>
/// <param name="items">Catalogue items.</param>
/// <param name="libraries">Libraries.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class AddToTranscodeQueueHandler(
    TranscodePreparation preparation,
    ITranscodeEntryRepository entries,
    IMediaItemRepository items,
    ILibraryRepository libraries,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<AddToTranscodeQueueHandler> logger)
{
    /// <summary>Queues the sources.</summary>
    /// <param name="command">What to queue.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new entries and the problems.</returns>
    public async Task<Result<AddToTranscodeQueueResult>> HandleAsync(AddToTranscodeQueueCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var folder = preparation.EncodeFolder();
        if (folder.IsFailure)
        {
            return Result.Failure<AddToTranscodeQueueResult>(folder.Error!);
        }

        var sources = await ResolveAsync(command, cancellationToken).ConfigureAwait(false);
        var open = await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false);
        var queuedPaths = open.Select(entry => entry.SourcePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var position = await entries.GetLastPositionAsync(cancellationToken).ConfigureAwait(false);
        var added = new List<TranscodeEntryId>();
        var problems = new List<string>(sources.Problems);
        var notGoPro = 0;
        var alreadyDone = 0;
        foreach (var source in sources.Sources)
        {
            if (!queuedPaths.Add(source.Path))
            {
                // Adding the folder of all trips again after a new trip: the clips of the earlier ones are only counted.
                if (command.OnlyGoPro)
                {
                    alreadyDone++;
                }
                else
                {
                    problems.Add($"{source.Title}: already in the queue.");
                }

                continue;
            }

            var prepared = await preparation.PrepareAsync(source, command.Settings, cancellationToken).ConfigureAwait(false);
            if (prepared.IsFailure)
            {
                problems.Add($"{source.Title}: {prepared.Error!.Message}");
                continue;
            }

            var kind = prepared.Value.Source.Kind;
            if (command.OnlyGoPro && kind != EncodeSourceKind.GoPro)
            {
                notGoPro++;
                continue;
            }

            // Encoded, or its video copied into the MKV (named like the source).
            var planned = prepared.Value.Plan.Settings;
            if (command.OnlyGoPro && (File.Exists(prepared.Value.OutputPath) ||
                                      File.Exists(OutputNamingPolicy.ForSettings(prepared.Value.OutputPath, planned, planned with { CopyVideo = true }))))
            {
                alreadyDone++;
                continue;
            }

            // A GoPro clip outside the catalogue is named after its trip (folder) and its file.
            var title = kind == EncodeSourceKind.GoPro && source.MediaItemId is null ? TranscodePreparation.GoProTitle(source.Path) : source.Title;
            var info = new FileInfo(source.Path);
            var entry = TranscodeEntry.Queue(source.MediaItemId, title, source.Path, info.Length, info.LastWriteTimeUtc,
                TranscodePreparation.Summarize(prepared.Value.Source), prepared.Value.Plan.Settings, prepared.Value.OutputPath,
                prepared.Value.Plan.Notes, ++position, clock.UtcNow, kind);
            if (entry.IsFailure)
            {
                problems.Add($"{source.Title}: {entry.Error!.Message}");
                continue;
            }

            entry.Value.RecordPlannedTracks(prepared.Value.Plan.Tracks);
            entries.Add(entry.Value);
            added.Add(entry.Value.Id);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Encode queue: {Added} added, {Problems} not added{GoPro}{Details}", added.Count, problems.Count,
            command.OnlyGoPro ? $" (GoPro clips only: {notGoPro} other file(s) left out, {alreadyDone} clip(s) already queued or encoded)" : string.Empty,
            problems.Count == 0 ? string.Empty : ": " + string.Join(" | ", problems));
        return Result.Success(new AddToTranscodeQueueResult(added, problems, notGoPro, alreadyDone));
    }

    private async Task<(List<TranscodeSourceRef> Sources, List<string> Problems)> ResolveAsync(AddToTranscodeQueueCommand command, CancellationToken cancellationToken)
    {
        var sources = new List<TranscodeSourceRef>();
        var problems = new List<string>();
        var allLibraries = await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false);
        foreach (var itemId in command.Items.Distinct())
        {
            var item = await items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
            var library = item is null ? null : allLibraries.FirstOrDefault(l => l.Id == item.LibraryId);
            if (item is null || library is null)
            {
                problems.Add($"Item {itemId}: not found in the catalogue.");
                continue;
            }

            var files = item.Files;
            for (var i = 0; i < files.Count; i++)
            {
                var title = Title(item) + (files.Count > 1 ? $" (part {i + 1})" : string.Empty);
                var path = library.ToAbsolutePath(files[i].RelativePath);
                if (!File.Exists(path))
                {
                    problems.Add($"{title}: the file is missing ({path}).");
                    continue;
                }

                sources.Add(new TranscodeSourceRef(path, title, item.Id, Path.GetDirectoryName(files[i].RelativePath)));
            }
        }

        // Files dropped from Explorer: a file inside a library is linked to its catalogue item (history per film).
        var loaded = new Dictionary<LibraryId, IReadOnlyList<MediaItem>>();
        foreach (var file in command.Files.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = Path.GetFullPath(file);
            if (!File.Exists(path))
            {
                problems.Add($"{Path.GetFileName(path)}: the file does not exist.");
                continue;
            }

            var library = allLibraries.FirstOrDefault(l => path.StartsWith(Path.TrimEndingDirectorySeparator(l.RootPath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (library is null)
            {
                sources.Add(new TranscodeSourceRef(path, Path.GetFileNameWithoutExtension(path), null, null));
                continue;
            }

            if (!loaded.TryGetValue(library.Id, out var libraryItems))
            {
                libraryItems = await items.GetByLibraryAsync(library.Id, cancellationToken).ConfigureAwait(false);
                loaded[library.Id] = libraryItems;
            }

            var relative = Path.GetRelativePath(library.RootPath, path);
            var item = libraryItems.FirstOrDefault(i => i.Files.Any(f => f.RelativePath.Equals(relative, StringComparison.OrdinalIgnoreCase)));
            sources.Add(new TranscodeSourceRef(path, item is null ? Path.GetFileNameWithoutExtension(path) : Title(item), item?.Id, Path.GetDirectoryName(relative)));
        }

        return (sources, problems);
    }

    private static string Title(MediaItem item) =>
        item.Episode is { } episode ? $"{item.Title.DisplayTitle} {episode.Code}" : item.Title.DisplayTitle;
}

/// <summary>Queue every GoPro clip in a folder and its sub-folders (<i>Add GoPro folder…</i>).</summary>
/// <param name="Folder">The folder (a trip, or the folder of all trips).</param>
public sealed record AddGoProFolderCommand(string Folder);

/// <summary>
/// Queues the GoPro clips of a folder: every MP4 below it is probed, the clips with GoPro telemetry are queued with
/// the GoPro settings, other files are only counted and a clip already in the queue or whose encode exists is skipped — so the folder of
/// all trips can be added again after new trips. The folder is only read.
/// </summary>
/// <param name="add">The queue's add handler.</param>
public sealed class AddGoProFolderHandler(AddToTranscodeQueueHandler add)
{
    /// <summary>Queues the clips.</summary>
    /// <param name="command">The folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new entries, what was left out and the problems.</returns>
    public Task<Result<AddToTranscodeQueueResult>> HandleAsync(AddGoProFolderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Folder) || !Directory.Exists(command.Folder))
        {
            return Task.FromResult(Result.Failure<AddToTranscodeQueueResult>(new Error("Transcode.FolderMissing", $"The folder does not exist: {command.Folder}")));
        }

        var files = Directory.EnumerateFiles(command.Folder, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return add.HandleAsync(new AddToTranscodeQueueCommand([], files, OnlyGoPro: true), cancellationToken);
    }
}

/// <summary>Change the settings of a waiting entry.</summary>
/// <param name="Id">The entry.</param>
/// <param name="Settings">The new settings.</param>
/// <param name="Origin">Who changed them, for the log (e.g. "editor — Apply").</param>
/// <param name="Chosen">The measured point of the analysis the user chose with these settings, if any.</param>
public sealed record UpdateTranscodeEntryCommand(TranscodeEntryId Id, TranscodeSettings Settings, string Origin = "editor — Apply", SuggestPoint? Chosen = null);

/// <summary>
/// Re-plans a waiting entry with new settings (the source is probed again). Every save is logged with who made it and exactly what
/// changed.
/// </summary>
/// <param name="preparation">Shared preparation.</param>
/// <param name="entries">Queue repository.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class UpdateTranscodeEntryHandler(
    TranscodePreparation preparation,
    ITranscodeEntryRepository entries,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<UpdateTranscodeEntryHandler> logger)
{
    /// <summary>Applies the settings.</summary>
    /// <param name="command">The change.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why the settings cannot be used.</returns>
    public async Task<Result> HandleAsync(UpdateTranscodeEntryCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var entry = await entries.GetAsync(command.Id, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return Result.Failure(new Error("Transcode.NotFound", "The queue entry no longer exists."));
        }

        var prepared = await preparation.PrepareAsync(SourceOf(entry), command.Settings, cancellationToken).ConfigureAwait(false);
        if (prepared.IsFailure)
        {
            return Result.Failure(prepared.Error!);
        }

        // The output name depends on the source and the encode folder settings, so the path chosen when queuing stays — only the
        // default suffix follows the encoder ([x265] ⇄ [AV1]).
        var before = entry.Settings;
        var output = OutputNamingPolicy.ForSettings(entry.OutputPath, before, prepared.Value.Plan.Settings);
        var changed = entry.ChangeSettings(prepared.Value.Plan.Settings, output, prepared.Value.Plan.Notes, clock.UtcNow);
        if (changed.IsSuccess)
        {
            changed = entry.RecordPlannedTracks(prepared.Value.Plan.Tracks);
        }

        // Another measured point of the analysis chosen by the user counts as accepted with it.
        if (changed.IsSuccess && command.Chosen is { } chosen)
        {
            changed = entry.ChooseSuggestionPoint(chosen, clock.UtcNow);
        }

        if (changed.IsSuccess)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Settings of {Title} saved ({Origin}): {Changes}", entry.Title, command.Origin, SettingsChanges.Describe(before, entry.Settings));
        }

        return changed;
    }

    /// <summary>Rebuilds the source reference of an entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The source reference.</returns>
    internal static TranscodeSourceRef SourceOf(TranscodeEntry entry) => new(entry.SourcePath, entry.Title, entry.MediaItemId, null);
}

/// <summary>Accept the stored suggestions of waiting entries (one film, or all at once).</summary>
/// <param name="Ids">The entries.</param>
/// <param name="Origin">Who accepted, for the log (e.g. "Accept in the row", "Accept all").</param>
public sealed record AcceptSuggestionsCommand(IReadOnlyList<TranscodeEntryId> Ids, string Origin = "Accept");

/// <summary>Outcome of accepting suggestions.</summary>
/// <param name="Accepted">Entries that now use the suggested quality.</param>
/// <param name="Problems">One line per entry that was not changed, with the reason.</param>
public sealed record AcceptSuggestionsResult(IReadOnlyList<TranscodeEntryId> Accepted, IReadOnlyList<string> Problems);

/// <summary>
/// Applies the stored suggestions: the measured CRF with goal <em>Quality target</em>, every other setting kept; the entry
/// is planned again (the source is probed). A suggestion measured with other video settings is not applied (analyse again).
/// </summary>
/// <param name="preparation">Shared preparation.</param>
/// <param name="entries">Queue repository.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class AcceptSuggestionsHandler(
    TranscodePreparation preparation,
    ITranscodeEntryRepository entries,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<AcceptSuggestionsHandler> logger)
{
    /// <summary>Accepts the suggestions.</summary>
    /// <param name="command">The entries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The accepted entries and the problems.</returns>
    public async Task<AcceptSuggestionsResult> HandleAsync(AcceptSuggestionsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var accepted = new List<TranscodeEntryId>();
        var problems = new List<string>();
        foreach (var id in command.Ids.Distinct())
        {
            var entry = await entries.GetAsync(id, cancellationToken).ConfigureAwait(false);
            if (entry is null)
            {
                continue;
            }

            var problem = entry switch
            {
                { State: not TranscodeState.Queued } => "it is no longer waiting.",
                { SuggestionStatus: SuggestionStatus.None } => "it has no suggestion.",
                { Suggestion.CanAccept: false } => "it does not pay off — the file would not get smaller enough; keep the original.",
                { SuggestionStatus: SuggestionStatus.Outdated } => "the suggestion was measured with other settings — analyse it again.",
                _ => null,
            };
            if (problem is null && entry.SuggestionStatus == SuggestionStatus.Accepted)
            {
                continue;
            }

            if (problem is not null)
            {
                problems.Add($"{entry.Title}: {problem}");
                continue;
            }

            var before = entry.Settings;
            var settings = SuggestionPolicy.Apply(entry.Settings, entry.Suggestion!);
            var prepared = await preparation.PrepareAsync(UpdateTranscodeEntryHandler.SourceOf(entry), settings, cancellationToken).ConfigureAwait(false);
            var changed = prepared.IsFailure
                ? Result.Failure(prepared.Error!)
                : entry.ChangeSettings(prepared.Value.Plan.Settings, OutputNamingPolicy.ForSettings(entry.OutputPath, before, prepared.Value.Plan.Settings), prepared.Value.Plan.Notes, clock.UtcNow);
            if (changed.IsSuccess)
            {
                changed = entry.RecordPlannedTracks(prepared.Value.Plan.Tracks);
            }

            if (changed.IsFailure)
            {
                problems.Add($"{entry.Title}: {changed.Error!.Message}");
                continue;
            }

            accepted.Add(entry.Id);
            logger.LogInformation("Suggestion accepted for {Title} ({Origin}): {Video} (VMAF {Vmaf:0.0} measured); {Changes}", entry.Title, command.Origin,
                settings.CopyVideo
                    ? "the video copied unchanged (re-encoding does not pay off)"
                    : $"{QualityPolicy.EncoderName(settings.Encoder)} CRF {settings.Quality}, preset {settings.Preset}",
                entry.Suggestion!.Best.Vmaf, SettingsChanges.Describe(before, entry.Settings));
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new AcceptSuggestionsResult(accepted, problems);
    }
}

/// <summary>
/// Plans the tracks of the waiting entries queued before the plan's tracks were kept with an entry — once, so that their rows tell what
/// happens to the sound and the subtitles like the others (each source probed again; an entry that cannot be planned keeps the rule).
/// </summary>
/// <param name="preparation">Shared preparation.</param>
/// <param name="entries">Queue repository.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="logger">Logger.</param>
public sealed class PlanWaitingTracksHandler(
    TranscodePreparation preparation,
    ITranscodeEntryRepository entries,
    IUnitOfWork unitOfWork,
    ILogger<PlanWaitingTracksHandler> logger)
{
    /// <summary>Plans the tracks of every waiting entry without them.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many entries were planned.</returns>
    public async Task<int> HandleAsync(CancellationToken cancellationToken)
    {
        var waiting = (await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false))
            .Where(entry => entry.State == TranscodeState.Queued && entry.PlannedTracks is null)
            .ToList();
        if (waiting.Count == 0)
        {
            return 0;
        }

        var planned = 0;
        var problems = new List<string>();
        foreach (var entry in waiting)
        {
            var prepared = await preparation.PrepareAsync(UpdateTranscodeEntryHandler.SourceOf(entry), entry.Settings, cancellationToken).ConfigureAwait(false);
            var recorded = prepared.IsFailure ? Result.Failure(prepared.Error!) : entry.RecordPlannedTracks(prepared.Value.Plan.Tracks);
            if (recorded.IsFailure)
            {
                problems.Add($"{entry.Title}: {recorded.Error!.Message}");
                continue;
            }

            // One at a time: an encode or an accept may change another entry meanwhile.
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            planned++;
        }

        logger.LogInformation("Encode queue: the tracks of {Planned} of {Waiting} waiting film(s) planned for their rows{Problems}", planned, waiting.Count,
            problems.Count == 0 ? string.Empty : " — not planned: " + string.Join(" | ", problems));
        return planned;
    }
}

/// <summary>Remove waiting entries (the user's action; finished entries stay in the history).</summary>
/// <param name="Ids">The entries.</param>
public sealed record RemoveTranscodeEntriesCommand(IReadOnlyList<TranscodeEntryId> Ids);

/// <summary>Removes waiting entries from the queue (with the parts kept from an interrupted attempt — the app's own files).</summary>
/// <param name="entries">Queue repository.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="transcoder">Encoder (kept parts).</param>
/// <param name="dataFolder">Data folder.</param>
/// <param name="logger">Logger.</param>
public sealed class RemoveTranscodeEntriesHandler(
    ITranscodeEntryRepository entries,
    IUnitOfWork unitOfWork,
    ITranscoder transcoder,
    IDataFolder dataFolder,
    ILogger<RemoveTranscodeEntriesHandler> logger)
{
    /// <summary>Removes the entries.</summary>
    /// <param name="command">The entries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number removed (running and finished entries are not removed).</returns>
    public async Task<int> HandleAsync(RemoveTranscodeEntriesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var removed = 0;
        foreach (var id in command.Ids.Distinct())
        {
            if (await entries.GetAsync(id, cancellationToken).ConfigureAwait(false) is { State: TranscodeState.Queued } entry)
            {
                entries.Remove(entry);
                transcoder.DiscardProgress(TranscodeTargetsFactory.WorkFolder(dataFolder, entry.Id.ToString()));
                logger.LogInformation("Removed {Title} ({Source}) from the encode queue", entry.Title, entry.SourcePath);
                removed++;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return removed;
    }
}

/// <summary>Move an entry within the queue.</summary>
/// <param name="Id">The entry.</param>
/// <param name="NewIndex">New 0-based index among the open entries.</param>
public sealed record MoveTranscodeEntryCommand(TranscodeEntryId Id, int NewIndex);

/// <summary>Reorders the queue (drag in the list).</summary>
/// <param name="entries">Queue repository.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
public sealed class MoveTranscodeEntryHandler(ITranscodeEntryRepository entries, IUnitOfWork unitOfWork, IClock clock)
{
    /// <summary>Moves the entry.</summary>
    /// <param name="command">The move.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task HandleAsync(MoveTranscodeEntryCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var open = (await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var entry = open.FirstOrDefault(e => e.Id == command.Id);
        if (entry is null)
        {
            return;
        }

        open.Remove(entry);
        open.Insert(Math.Clamp(command.NewIndex, 0, open.Count), entry);
        for (var i = 0; i < open.Count; i++)
        {
            if (open[i].Position != i + 1)
            {
                open[i].MoveTo(i + 1, clock.UtcNow);
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Put a failed or cancelled entry, or one that did not pass the check, back into the queue.</summary>
/// <param name="Id">The entry.</param>
/// <param name="InOnePiece">One that did not pass the check: its video in one piece this time (<em>Encode again in one piece</em>).</param>
public sealed record RequeueTranscodeEntryCommand(TranscodeEntryId Id, bool InOnePiece = false);

/// <summary>Queues a failed or cancelled entry, or one that did not pass the check, again (at the end of the queue).</summary>
/// <param name="entries">Queue repository.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
public sealed class RequeueTranscodeEntryHandler(ITranscodeEntryRepository entries, IUnitOfWork unitOfWork, IClock clock)
{
    /// <summary>Queues the entry again.</summary>
    /// <param name="command">The entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why not.</returns>
    public async Task<Result> HandleAsync(RequeueTranscodeEntryCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var entry = await entries.GetAsync(command.Id, cancellationToken).ConfigureAwait(false);
        if (entry is not { CanEncodeAgain: true })
        {
            return Result.Failure(new Error("Transcode.NotRetryable", "Only a failed or cancelled entry, or one that did not pass the check, can be queued again."));
        }

        var position = await entries.GetLastPositionAsync(cancellationToken).ConfigureAwait(false) + 1;
        if (command.InOnePiece)
        {
            var again = entry.EncodeAgainInOnePiece(position, clock.UtcNow);
            if (again.IsFailure)
            {
                return again;
            }
        }
        else
        {
            entry.Requeue(position, clock.UtcNow);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }
}

/// <summary>Keep an output that did not pass the check (the user compared it and is happy with it).</summary>
/// <param name="Id">The entry.</param>
public sealed record KeepNotVerifiedCommand(TranscodeEntryId Id);

/// <summary>
/// Keeps an output that did not pass the check: its file gets its plain name back (never over another file) and the entry is no longer
/// marked — why it did not pass stays in its record. Logged.
/// </summary>
/// <param name="entries">Entries.</param>
/// <param name="transcoder">Renames the app's own output.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class KeepNotVerifiedHandler(ITranscodeEntryRepository entries, ITranscoder transcoder, IUnitOfWork unitOfWork, IClock clock, ILogger<KeepNotVerifiedHandler> logger)
{
    /// <summary>Keeps the output.</summary>
    /// <param name="command">The entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why not.</returns>
    public async Task<Result> HandleAsync(KeepNotVerifiedCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var entry = await entries.GetAsync(command.Id, cancellationToken).ConfigureAwait(false);
        if (entry is not { IsNotVerified: true })
        {
            return Result.Failure(new Error("Transcode.NotNotVerified", "Only an encode that did not pass the check can be kept this way."));
        }

        var reasons = string.Join(" | ", entry.Result!.NotVerified);
        var renamed = transcoder.UnmarkNotVerified(entry.OutputPath);
        if (renamed.IsFailure)
        {
            return Result.Failure(renamed.Error!);
        }

        var kept = entry.KeepNotVerified(renamed.Value, clock.UtcNow);
        if (kept.IsFailure)
        {
            return kept;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("{Title}: kept by the user although it did not pass the check ({Reasons}) — {Output}", entry.Title, reasons, entry.OutputPath);
        return Result.Success();
    }
}
