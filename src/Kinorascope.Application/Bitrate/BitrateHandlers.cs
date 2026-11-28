using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Health;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Bitrate;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Bitrate;

/// <summary>Builds graph targets and reads a file's state on disk.</summary>
public static class BitrateTargets
{
    /// <summary>Returns the target of a catalogue file (a part's number appended).</summary>
    /// <param name="file">The file.</param>
    /// <returns>The target.</returns>
    public static BitrateTarget Of(HealthFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new BitrateTarget(file.FileId, file.ItemId, file.Path, file.ProgressTitle, file.PartNumber, file.PartCount);
    }

    /// <summary>Returns the target of a file outside the catalogue (an encode's output).</summary>
    /// <param name="path">Absolute path.</param>
    /// <returns>The target.</returns>
    public static BitrateTarget Outside(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new BitrateTarget(null, null, path, Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>Reads a file's size and last write, or <see langword="null"/> when it is gone.</summary>
    /// <param name="path">Absolute path.</param>
    /// <returns>Size and last write (UTC).</returns>
    public static (long Size, DateTime LastWriteUtc)? Stat(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
    }

    /// <summary>Returns the view of one file from its profiles and its state on disk (a changed file makes the graph outdated).</summary>
    /// <param name="target">The file.</param>
    /// <param name="profiles">Its profiles (any role).</param>
    /// <returns>The view.</returns>
    public static BitrateFileView View(BitrateTarget target, IEnumerable<BitrateProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(profiles);
        var all = profiles.ToList();
        var current = all.Where(p => p.Role == BitrateProfileRole.Current).MaxBy(p => p.MeasuredAtUtc);
        var earlier = all.Where(p => p.Role == BitrateProfileRole.Earlier).MaxBy(p => p.MeasuredAtUtc);
        var stat = Stat(target.Path);
        var state = stat is not { } now ? BitrateState.Missing
            : current is null ? BitrateState.NotMeasured
            : current.IsCurrentFor(now.Size, now.LastWriteUtc) ? BitrateState.Current
            : BitrateState.Outdated;
        return new BitrateFileView(target, state, current, earlier, stat?.Size, stat?.LastWriteUtc);
    }
}

/// <summary>
/// The graph view of a catalogue item: each of its files in part order with its latest profile, the earlier file's and the
/// state checked on disk — a file changed since it was measured makes the graph outdated ("da mi kaže da je
/// graf zastareo"). Profiles of files the catalogue no longer has are shown as missing.
/// </summary>
/// <param name="files">The catalogue's present files.</param>
/// <param name="profiles">Profiles.</param>
public sealed class GetBitrateViewHandler(IHealthFileReadModel files, IBitrateProfileRepository profiles)
{
    /// <summary>Loads the view of an item.</summary>
    /// <param name="item">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Its files.</returns>
    public async Task<IReadOnlyList<BitrateFileView>> HandleAsync(MediaItemId item, CancellationToken cancellationToken)
    {
        var present = (await files.GetFilesAsync(cancellationToken, item).ConfigureAwait(false)).OrderBy(file => file.PartNumber).ToList();
        var stored = (await profiles.GetForItemAsync(item, cancellationToken).ConfigureAwait(false)).Where(p => p.FileId is not null).ToList();
        var views = present.Select(file => BitrateTargets.View(BitrateTargets.Of(file), stored.Where(p => p.FileId == file.FileId))).ToList();
        var known = present.Select(file => file.FileId).ToHashSet();
        var former = stored.Where(p => !known.Contains(p.FileId!.Value)).ToList();
        if (views.Count == 1 && former.Count > 0)
        {
            // The film's file was replaced by one under another name (or a replaced film's graphs moved here): the former file's latest
            // graph is the earlier file's — the comparison is kept.
            var earlier = (views[0].Earlier is { } kept ? former.Append(kept) : former).MaxBy(p => p.MeasuredAtUtc);
            views[0] = views[0] with { Earlier = earlier };
            return views;
        }

        foreach (var gone in former.GroupBy(p => p.FileId))
        {
            var latest = gone.MaxBy(p => p.MeasuredAtUtc)!;
            views.Add(BitrateTargets.View(new BitrateTarget(latest.FileId, latest.ItemId, latest.Path, latest.Title), gone));
        }

        return views;
    }

    /// <summary>Loads the view of one file (a file outside the catalogue by its path).</summary>
    /// <param name="target">The file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Its view.</returns>
    public async Task<BitrateFileView> HandleAsync(BitrateTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var stored = target.FileId is { } file
            ? await profiles.GetForFilesAsync([file], cancellationToken).ConfigureAwait(false)
            : await profiles.GetForPathAsync(target.Path, cancellationToken).ConfigureAwait(false);
        return BitrateTargets.View(target, stored);
    }
}

/// <summary>Measure a file (or more of its audio tracks).</summary>
/// <param name="Target">The file.</param>
/// <param name="Detail">How fine the video is kept, or <see langword="null"/> for the setting.</param>
/// <param name="AudioIndexes">The tracks to measure, or <see langword="null"/> for the setting (the default track, or all).</param>
/// <param name="OnlyAudio">Only these tracks' sound, added to the file's current graph (another track on request).</param>
public sealed record MeasureBitrateCommand(BitrateTarget Target, BitrateDetail? Detail = null, IReadOnlyList<int>? AudioIndexes = null, bool OnlyAudio = false);

/// <summary>
/// Measures a file's bitrate and sound: reads what the file is, measures the video and the chosen tracks in one read
/// (through the disk limiter), stores the profile. The file's previous graph is replaced when the file did not change (a new detail or
/// more tracks — the tracks measured before are kept), otherwise it stays as the earlier file's. <c>OnlyAudio</c> adds tracks to
/// a current graph without reading the video again.
/// </summary>
/// <param name="profiler">The measurement.</param>
/// <param name="profiles">Profiles.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="settings">Settings (detail, tracks).</param>
/// <param name="disks">Disk limiter.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class MeasureBitrateHandler(
    IBitrateProfiler profiler,
    IBitrateProfileRepository profiles,
    IUnitOfWork unitOfWork,
    ISettingsStore settings,
    IDiskConcurrencyLimiter disks,
    IClock clock,
    ILogger<MeasureBitrateHandler> logger)
{
    /// <summary>Measures.</summary>
    /// <param name="command">What.</param>
    /// <param name="progress">Share done (0–1).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The file's current profile.</returns>
    /// <exception cref="FileNotFoundException">The file is gone.</exception>
    public async Task<BitrateProfile> HandleAsync(MeasureBitrateCommand command, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var target = command.Target;
        var stat = BitrateTargets.Stat(target.Path) ?? throw new FileNotFoundException("The file is gone — run Sync libraries.", target.Path);
        var options = settings.Current.Bitrate;
        var stored = target.FileId is { } file
            ? await profiles.GetForFilesAsync([file], cancellationToken).ConfigureAwait(false)
            : await profiles.GetForPathAsync(target.Path, cancellationToken).ConfigureAwait(false);
        var previous = stored.Where(p => p.Role == BitrateProfileRole.Current).MaxBy(p => p.MeasuredAtUtc);
        var unchanged = previous is not null && previous.IsCurrentFor(stat.Size, stat.LastWriteUtc);

        var facts = await profiler.ReadFactsAsync(target.Path, cancellationToken).ConfigureAwait(false);
        var tracks = command.AudioIndexes
            ?? (options.AllAudioTracks ? [.. facts.AudioTracks.Select(track => track.AudioIndex)] : facts.DefaultTrack is { } track ? [track.AudioIndex] : []);
        tracks = [.. tracks.Where(index => facts.AudioTracks.Any(track => track.AudioIndex == index)).Distinct()];
        var detail = command.Detail ?? options.Detail;

        if (!command.OnlyAudio && target.FileId is not null && !unchanged &&
            await MovedEncodeGraphAsync(stat.Size, stat.LastWriteUtc, detail, tracks, cancellationToken).ConfigureAwait(false) is { } moved)
        {
            // The user put an encode measured in the encode folder into a library unchanged: its graph becomes the file's — no second read.
            var from = moved.Path;
            moved.AttachTo(new BitrateSubject(target.FileId, target.ItemId, target.Path, target.Title, stat.Size, stat.LastWriteUtc));
            previous?.MarkEarlier();
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Bitrate graph of {Title} taken over from {From}: the same file (size and last write) put into the library, not measured again{Earlier}",
                target.Title, from, previous is null ? string.Empty : " (the earlier file's graph is kept)");
            return moved;
        }

        if (command.OnlyAudio && unchanged && previous is not null)
        {
            using (await disks.AcquireAsync(target.Path, cancellationToken).ConfigureAwait(false))
            {
                var sound = await profiler.MeasureAsync(new BitrateMeasureRequest(target.Path, facts, Video: false, tracks), progress, cancellationToken).ConfigureAwait(false);
                previous.AddLoudness(sound.Loudness, sound.Took);
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                logger.LogInformation("Bitrate graph of {Title}: sound of track(s) {Tracks} added in {Took}", target.Title, string.Join(", ", tracks), sound.Took);
                return previous;
            }
        }

        BitrateMeasurement measurement;
        using (await disks.AcquireAsync(target.Path, cancellationToken).ConfigureAwait(false))
        {
            measurement = await profiler.MeasureAsync(new BitrateMeasureRequest(target.Path, facts, Video: true, tracks), progress, cancellationToken).ConfigureAwait(false);
        }

        var subject = new BitrateSubject(target.FileId, target.ItemId, target.Path, target.Title, stat.Size, stat.LastWriteUtc);
        var profile = BitrateProfile.Record(subject, facts, measurement.Frames, measurement.Loudness, detail, clock.UtcNow, measurement.Took);
        if (previous is not null)
        {
            if (unchanged)
            {
                var kept = previous.Loudness().Where(old => measurement.Loudness.All(now => now.AudioIndex != old.AudioIndex)).ToList();
                if (kept.Count > 0)
                {
                    profile.AddLoudness(kept, TimeSpan.Zero);
                }

                profiles.Remove(previous);
            }
            else
            {
                previous.MarkEarlier();
            }
        }

        profiles.Add(profile);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation(
            "Bitrate graph of {Title} measured in {Took}: {Frames} frames, {Kbps:0} kbit/s average, {Detail}, sound of track(s) {Tracks}, {Stored} bytes stored{Earlier}",
            target.Title, measurement.Took, profile.FrameCount, profile.AverageKbps, detail, tracks.Count == 0 ? "-" : string.Join(", ", tracks), profile.StoredBytes,
            previous is null ? string.Empty : unchanged ? " (replaces the earlier measurement of the same file)" : " (the earlier file's graph is kept)");
        return profile;
    }

    /// <summary>
    /// Finds the graph of a file measured outside the catalogue whose file is gone and that had exactly this size and last write — an encode
    /// moved from the encode folder into a library — when it is at least as fine as asked and holds every track asked for.
    /// </summary>
    private async Task<BitrateProfile?> MovedEncodeGraphAsync(long size, DateTime lastWriteUtc, BitrateDetail detail, IReadOnlyList<int> tracks, CancellationToken cancellationToken)
    {
        var candidates = (await profiles.GetSummariesAsync(cancellationToken).ConfigureAwait(false))
            .Where(s => s.FileId is null && s.Role == BitrateProfileRole.Current && s.MeasuredSizeBytes == size && s.MeasuredLastWriteUtc == lastWriteUtc &&
                        (s.Detail == detail || s.Detail == BitrateDetail.PerFrame) && BitrateTargets.Stat(s.Path) is null)
            .Select(s => s.Id)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        var loaded = await profiles.GetAsync(candidates, cancellationToken).ConfigureAwait(false);
        return loaded.OrderByDescending(p => p.MeasuredAtUtc)
            .FirstOrDefault(p => tracks.All(index => p.Tracks.Any(track => track.AudioIndex == index && track.IsMeasured)));
    }
}

/// <summary>Read the frames of a range from the file of a profile kept per second.</summary>
/// <param name="Path">Absolute path.</param>
/// <param name="SizeBytes">The size the profile measured.</param>
/// <param name="LastWriteUtc">The last write the profile measured.</param>
/// <param name="VideoStreamIndex">The video stream.</param>
/// <param name="StartSeconds">The first frame's time in the file.</param>
/// <param name="From">Range start.</param>
/// <param name="To">Range end.</param>
/// <param name="FirstNumber">The number of the first frame at or after the start.</param>
public sealed record ReadBitrateFramesCommand(string Path, long SizeBytes, DateTime LastWriteUtc, int VideoStreamIndex, double StartSeconds, double From, double To, long FirstNumber);

/// <summary>Reads the frames of a short range from the file — only while the file is still the one measured.</summary>
/// <param name="profiler">The measurement.</param>
/// <param name="disks">Disk limiter.</param>
public sealed class ReadBitrateFramesHandler(IBitrateProfiler profiler, IDiskConcurrencyLimiter disks)
{
    /// <summary>The longest range read at once (seconds).</summary>
    public const double MaximumSpan = 180;

    /// <summary>Reads.</summary>
    /// <param name="command">The range.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The frames, or <see langword="null"/> when the file changed or is gone.</returns>
    public async Task<FrameWindow?> HandleAsync(ReadBitrateFramesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (BitrateTargets.Stat(command.Path) is not { } now || now.Size != command.SizeBytes || now.LastWriteUtc != command.LastWriteUtc)
        {
            return null;
        }

        var to = Math.Min(command.To, command.From + MaximumSpan);
        using (await disks.AcquireAsync(command.Path, cancellationToken).ConfigureAwait(false))
        {
            return await profiler.ReadFramesAsync(
                new BitrateFrameRequest(command.Path, command.VideoStreamIndex, command.StartSeconds, command.From, to, command.FirstNumber), cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Grabs the small picture of a moment for the graph's hover.</summary>
/// <param name="profiler">The measurement.</param>
public sealed class GrabBitratePictureHandler(IBitrateProfiler profiler)
{
    /// <summary>Grabs.</summary>
    /// <param name="request">The moment.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The picture's path, or <see langword="null"/>.</returns>
    public Task<string?> HandleAsync(BitratePictureRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return File.Exists(request.Path) ? profiler.GrabPictureAsync(request, cancellationToken) : Task.FromResult<string?>(null);
    }
}

/// <summary>One row of the page <i>Bitrate</i>: a catalogue item (a film in parts is one row) or a file outside the catalogue.</summary>
/// <param name="ItemId">The item, or <see langword="null"/> for a file outside the catalogue.</param>
/// <param name="Title">The title.</param>
/// <param name="LibraryName">Its library, or <see langword="null"/>.</param>
/// <param name="Kind">Film or episode, or <see langword="null"/>.</param>
/// <param name="FileCount">Its files.</param>
/// <param name="State">Where its graph stands (judged by the catalogue's size and last write; the view checks the disk).</param>
/// <param name="MeasuredAtUtc">The latest measurement, if any.</param>
/// <param name="StoredBytes">Stored size of its graphs.</param>
/// <param name="AverageKbps">Average video bitrate of the measured files, if any.</param>
/// <param name="HighestKbps">The highest second of the measured files (the page's <i>Max</i>), if any.</param>
/// <param name="WeakestMinuteKbps">The weakest minute of the measured files (the page's <i>Min</i>), if any.</param>
/// <param name="Detail">How fine the latest measurement is kept, if any.</param>
/// <param name="Path">The (first) file's path.</param>
/// <param name="Target">The file, for a row outside the catalogue.</param>
public sealed record BitrateOverviewRow(
    MediaItemId? ItemId,
    string Title,
    string? LibraryName,
    MediaItemKind? Kind,
    int FileCount,
    BitrateState State,
    DateTime? MeasuredAtUtc,
    long StoredBytes,
    double? AverageKbps,
    double? HighestKbps,
    double? WeakestMinuteKbps,
    BitrateDetail? Detail,
    string Path,
    BitrateTarget? Target);

/// <summary>What the graphs take (Settings → Storage, the page's summary).</summary>
/// <param name="Profiles">Every stored graph.</param>
/// <param name="StoredBytes">Their size.</param>
/// <param name="Removable">Graphs that no longer show a file as it is (outdated, of an earlier file, or of a file gone).</param>
/// <param name="RemovableBytes">Their size.</param>
public sealed record BitrateStorage(int Profiles, long StoredBytes, int Removable, long RemovableBytes);

/// <summary>The page <i>Bitrate</i>'s list.</summary>
/// <param name="Rows">Every catalogue item and every measured file outside the catalogue.</param>
/// <param name="Storage">The graphs' storage.</param>
public sealed record BitrateOverview(IReadOnlyList<BitrateOverviewRow> Rows, BitrateStorage Storage);

/// <summary>Why a graph may go — a film in no library any more, or a second graph of a file measured again in its library.</summary>
public enum BitrateRemovalReason
{
    /// <summary>The film (or the film it replaced) is in no library any more and its file is gone.</summary>
    FilmGone = 0,

    /// <summary>A file outside the catalogue that is gone and is no encode of a film in the libraries.</summary>
    FileGone = 1,

    /// <summary>
    /// An encode measured in the encode folder and then put into a library unchanged: the same file (size and last write) was measured
    /// again there, so this graph is a second copy of the library file's.
    /// </summary>
    SameFileInLibrary = 2,
}

/// <summary>A graph that may go, as the user sees it before removing.</summary>
/// <param name="Id">The profile.</param>
/// <param name="Title">Its title.</param>
/// <param name="Path">The file it measured.</param>
/// <param name="Reason">Why it may go.</param>
/// <param name="StoredBytes">Its size.</param>
/// <param name="MeasuredAtUtc">When it was measured.</param>
public sealed record BitrateRemovable(BitrateProfileId Id, string Title, string Path, BitrateRemovalReason Reason, long StoredBytes, DateTime MeasuredAtUtc);

/// <summary>
/// Lists the page's rows and the graphs' storage. A profile stored by an earlier version, before its highest second and
/// weakest minute were kept, gets them once here, read from its stored video.
/// </summary>
/// <param name="files">The catalogue's present files.</param>
/// <param name="profiles">Profiles.</param>
/// <param name="unitOfWork">Saves the peaks computed once.</param>
/// <param name="logger">Logger.</param>
/// <param name="links">The links between graphs and films (what may go).</param>
public sealed class GetBitrateOverviewHandler(
    IHealthFileReadModel files, IBitrateProfileRepository profiles, IUnitOfWork unitOfWork, ILogger<GetBitrateOverviewHandler> logger, BitrateFilmLinksReader links)
{
    /// <summary>Loads.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The overview.</returns>
    public async Task<BitrateOverview> HandleAsync(CancellationToken cancellationToken)
    {
        var present = await files.GetFilesAsync(cancellationToken).ConfigureAwait(false);
        var summaries = await profiles.GetSummariesAsync(cancellationToken).ConfigureAwait(false);
        if (summaries.Any(s => s.HighestKbps is null))
        {
            summaries = await KeepPeaksAsync(summaries, cancellationToken).ConfigureAwait(false);
        }

        var byFile = summaries.Where(s => s.FileId is not null && s.Role == BitrateProfileRole.Current).GroupBy(s => s.FileId!.Value)
            .ToDictionary(group => group.Key, group => group.MaxBy(s => s.MeasuredAtUtc)!);
        var rows = new List<BitrateOverviewRow>();
        foreach (var item in present.GroupBy(file => file.ItemId))
        {
            var parts = item.OrderBy(file => file.PartNumber).ToList();
            var measured = parts.Select(file => (File: file, Profile: byFile.GetValueOrDefault(file.FileId))).ToList();
            var withProfile = measured.Where(m => m.Profile is not null).ToList();
            var state = withProfile.Count == 0 ? BitrateState.NotMeasured
                : withProfile.Any(m => !BitrateRemovals.MatchesFile(m.Profile!, m.File)) ? BitrateState.Outdated
                : withProfile.Count == parts.Count ? BitrateState.Current
                : BitrateState.NotMeasured;
            var first = parts[0];
            var stored = summaries.Where(s => s.ItemId == item.Key).Sum(s => s.StoredBytes);
            double? average = withProfile.Count == 0 ? null
                : withProfile.Sum(m => m.Profile!.VideoBytes) * 8 / 1000.0 / Math.Max(1, withProfile.Sum(m => m.Profile!.DurationSeconds));

            // A film in parts: its highest second of any part, its weakest minute of any part.
            var highest = withProfile.Max(m => m.Profile!.HighestKbps);
            var weakest = withProfile.Min(m => m.Profile!.WeakestMinuteKbps);
            rows.Add(new BitrateOverviewRow(item.Key, first.DisplayTitle, first.LibraryName, first.Kind, parts.Count, state,
                withProfile.Count == 0 ? null : withProfile.Max(m => m.Profile!.MeasuredAtUtc), stored, average, highest, weakest,
                withProfile.Count == 0 ? null : withProfile.MaxBy(m => m.Profile!.MeasuredAtUtc).Profile!.Detail, first.Path, null));
        }

        var presentItems = present.Select(file => file.ItemId).ToHashSet();
        foreach (var gone in summaries.Where(s => s.ItemId is { } item && !presentItems.Contains(item)).GroupBy(s => s.ItemId!.Value))
        {
            var latest = gone.MaxBy(s => s.MeasuredAtUtc)!;
            rows.Add(new BitrateOverviewRow(gone.Key, latest.Title, null, null, gone.Select(s => s.FileId).Distinct().Count(), BitrateState.Missing,
                latest.MeasuredAtUtc, gone.Sum(s => s.StoredBytes), latest.AverageKbps, latest.HighestKbps, latest.WeakestMinuteKbps, latest.Detail, latest.Path, null));
        }

        foreach (var outside in summaries.Where(s => s.FileId is null && s.Role == BitrateProfileRole.Current).GroupBy(s => s.Path, StringComparer.OrdinalIgnoreCase))
        {
            var latest = outside.MaxBy(s => s.MeasuredAtUtc)!;
            var stat = BitrateTargets.Stat(latest.Path);
            var state = stat is not { } now ? BitrateState.Missing
                : now.Size == latest.MeasuredSizeBytes && now.LastWriteUtc == latest.MeasuredLastWriteUtc ? BitrateState.Current : BitrateState.Outdated;
            rows.Add(new BitrateOverviewRow(null, latest.Title, null, null, 1, state, latest.MeasuredAtUtc,
                summaries.Where(s => s.FileId is null && string.Equals(s.Path, latest.Path, StringComparison.OrdinalIgnoreCase)).Sum(s => s.StoredBytes),
                latest.AverageKbps, latest.HighestKbps, latest.WeakestMinuteKbps, latest.Detail, latest.Path, BitrateTargets.Outside(latest.Path)));
        }

        var removable = BitrateRemovals.Removable(summaries, present, await links.ReadAsync(cancellationToken).ConfigureAwait(false));
        return new BitrateOverview(rows, new BitrateStorage(summaries.Count, summaries.Sum(s => s.StoredBytes), removable.Count, removable.Sum(r => r.StoredBytes)));
    }

    private async Task<IReadOnlyList<BitrateProfileSummary>> KeepPeaksAsync(IReadOnlyList<BitrateProfileSummary> summaries, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var ids = summaries.Where(s => s.HighestKbps is null).Select(s => s.Id).ToList();
        var count = 0;
        foreach (var batch in ids.Chunk(50))
        {
            foreach (var profile in await profiles.GetAsync(batch, cancellationToken).ConfigureAwait(false))
            {
                profile.KeepPeaks();
                count++;
            }

            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        logger.LogInformation("Kept the highest second and the weakest minute of {Count} bitrate graph(s) stored before they were kept ({Ms} ms)", count, started.ElapsedMilliseconds);
        return await profiles.GetSummariesAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Which graphs no longer show a file as it is (pure apart from the disk check of files outside the catalogue).</summary>
public static class BitrateRemovals
{
    /// <summary>
    /// Returns the graphs that may go: those of a film that is in no library any more and whose file is gone, and the graph of a file
    /// outside the catalogue that is gone while the same file (size and last write) has its own graph in a library — an encode moved over
    /// its original and measured again there. An outdated graph, an earlier file's, a replaced original's and an encode's stay while their
    /// film is in a library — they are the comparison of what was there and what was encoded. A file still on disk never makes its graph go.
    /// </summary>
    /// <param name="summaries">Every graph.</param>
    /// <param name="present">The catalogue's present files.</param>
    /// <param name="links">Encodes and replacements (which film a graph belongs to).</param>
    /// <returns>The graphs, oldest first.</returns>
    public static IReadOnlyList<BitrateRemovable> Removable(IReadOnlyList<BitrateProfileSummary> summaries, IReadOnlyList<HealthFile> present, BitrateFilmLinks links)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        ArgumentNullException.ThrowIfNull(present);
        ArgumentNullException.ThrowIfNull(links);
        var presentItems = present.Select(file => file.ItemId).ToHashSet();
        var inLibraries = summaries.Where(s => s.FileId is not null && s.Role == BitrateProfileRole.Current)
            .Select(s => (s.MeasuredSizeBytes, s.MeasuredLastWriteUtc)).ToHashSet();
        var removable = new List<BitrateRemovable>();
        foreach (var summary in summaries)
        {
            if (summary.FileId is null && summary.Role == BitrateProfileRole.Current &&
                inLibraries.Contains((summary.MeasuredSizeBytes, summary.MeasuredLastWriteUtc)) && BitrateTargets.Stat(summary.Path) is null)
            {
                removable.Add(new BitrateRemovable(summary.Id, summary.Title, summary.Path, BitrateRemovalReason.SameFileInLibrary, summary.StoredBytes, summary.MeasuredAtUtc));
                continue;
            }

            var film = summary.ItemId is { } item ? item : links.EncodeItem(summary.Path);
            if ((film is { } id && links.PresentFilm(id, presentItems) is not null) || BitrateTargets.Stat(summary.Path) is not null)
            {
                continue;
            }

            var why = summary.ItemId is null && film is null ? BitrateRemovalReason.FileGone : BitrateRemovalReason.FilmGone;
            removable.Add(new BitrateRemovable(summary.Id, summary.Title, summary.Path, why, summary.StoredBytes, summary.MeasuredAtUtc));
        }

        return [.. removable.OrderBy(r => r.MeasuredAtUtc)];
    }

    /// <summary>
    /// Returns whether a graph shows its catalogue file as it is: the catalogue's size and last write match — or, when the catalogue lags
    /// (a file replaced since the last <i>Sync libraries</i>), the file on disk does. A graph that matches the disk is never outdated.
    /// </summary>
    /// <param name="summary">The graph.</param>
    /// <param name="file">The catalogue's file.</param>
    /// <returns><see langword="true"/> when the graph is the file's.</returns>
    public static bool MatchesFile(BitrateProfileSummary summary, HealthFile file)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(file);
        return (file.SizeBytes == summary.MeasuredSizeBytes && file.LastWriteUtc == summary.MeasuredLastWriteUtc) || OnDisk(summary, file.Path) == true;
    }

    private static bool? OnDisk(BitrateProfileSummary summary, string path) =>
        BitrateTargets.Stat(path) is { } now ? now.Size == summary.MeasuredSizeBytes && now.LastWriteUtc == summary.MeasuredLastWriteUtc : null;
}

/// <summary>Lists the graphs that may go — what the user sees before <i>Remove unneeded graphs…</i>.</summary>
/// <param name="files">The catalogue's present files.</param>
/// <param name="profiles">Profiles.</param>
/// <param name="links">The links between graphs and films.</param>
public sealed class ListRemovableBitrateProfilesHandler(IHealthFileReadModel files, IBitrateProfileRepository profiles, BitrateFilmLinksReader links)
{
    /// <summary>Lists.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The graphs.</returns>
    public async Task<IReadOnlyList<BitrateRemovable>> HandleAsync(CancellationToken cancellationToken)
    {
        var present = await files.GetFilesAsync(cancellationToken).ConfigureAwait(false);
        var summaries = await profiles.GetSummariesAsync(cancellationToken).ConfigureAwait(false);
        return BitrateRemovals.Removable(summaries, present, await links.ReadAsync(cancellationToken).ConfigureAwait(false));
    }
}

/// <summary>Removes exactly the listed graphs the user confirmed, if they still may go.</summary>
/// <param name="files">The catalogue's present files.</param>
/// <param name="profiles">Profiles.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="logger">Logger.</param>
/// <param name="links">The links between graphs and films.</param>
public sealed class RemoveBitrateProfilesHandler(
    IHealthFileReadModel files, IBitrateProfileRepository profiles, IUnitOfWork unitOfWork, ILogger<RemoveBitrateProfilesHandler> logger, BitrateFilmLinksReader links)
{
    /// <summary>Removes.</summary>
    /// <param name="ids">The confirmed graphs.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number removed and the bytes freed.</returns>
    public async Task<(int Removed, long Bytes)> HandleAsync(IReadOnlyCollection<BitrateProfileId> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var present = await files.GetFilesAsync(cancellationToken).ConfigureAwait(false);
        var summaries = await profiles.GetSummariesAsync(cancellationToken).ConfigureAwait(false);
        var allowed = BitrateRemovals.Removable(summaries, present, await links.ReadAsync(cancellationToken).ConfigureAwait(false))
            .Where(r => ids.Contains(r.Id)).ToDictionary(r => r.Id);
        var loaded = await profiles.GetAsync([.. allowed.Keys], cancellationToken).ConfigureAwait(false);
        foreach (var profile in loaded)
        {
            profiles.Remove(profile);
            logger.LogInformation("Removed the bitrate graph of {Title} ({Reason}, {Path}, measured {At:u}) on the user's confirmation",
                profile.Title, allowed[profile.Id].Reason, profile.Path, profile.MeasuredAtUtc);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (loaded.Count, loaded.Sum(p => p.StoredBytes));
    }
}

/// <summary>The files of an episode's season (<i>Measure the whole season</i>).</summary>
/// <param name="files">The catalogue's present files.</param>
/// <param name="profiles">Profiles (to leave out the episodes measured as they are).</param>
public sealed class GetSeasonTargetsHandler(IHealthFileReadModel files, IBitrateProfileRepository profiles)
{
    /// <summary>Loads.</summary>
    /// <param name="item">An episode.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="onlyUnmeasured">Leave out the files whose current graph matches the catalogue's file.</param>
    /// <returns>The season's files in episode order (empty for a film).</returns>
    public async Task<IReadOnlyList<BitrateTarget>> HandleAsync(MediaItemId item, CancellationToken cancellationToken, bool onlyUnmeasured = false)
    {
        var all = await files.GetFilesAsync(cancellationToken).ConfigureAwait(false);
        var episode = all.FirstOrDefault(file => file.ItemId == item);
        if (episode is not { Kind: MediaItemKind.Episode, Season: { } season })
        {
            return [];
        }

        var seasonFiles = all.Where(file => file.Kind == MediaItemKind.Episode && file.LibraryId == episode.LibraryId && file.Season == season
                                             && string.Equals(file.Title, episode.Title, StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.Episode ?? int.MaxValue).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (onlyUnmeasured)
        {
            var measured = (await profiles.GetSummariesAsync(cancellationToken).ConfigureAwait(false))
                .Where(s => s.Role == BitrateProfileRole.Current && s.FileId is not null).ToLookup(s => s.FileId!.Value);
            seasonFiles = [.. seasonFiles.Where(file => !measured[file.FileId].Any(s => s.MeasuredSizeBytes == file.SizeBytes && s.MeasuredLastWriteUtc == file.LastWriteUtc))];
        }

        return [.. seasonFiles.Select(BitrateTargets.Of)];
    }
}

/// <summary>An encode and its original for <i>Compare bitrate with the original</i>.</summary>
/// <param name="Title">The film.</param>
/// <param name="Encode">The encode's file.</param>
/// <param name="Original">The original's file.</param>
/// <param name="OriginalReplaced">Whether the original's place holds another file now (the user replaced it) — its graph can only come from before.</param>
public sealed record BitrateCompareTargets(string Title, BitrateFileView Encode, BitrateFileView Original, bool OriginalReplaced);

/// <summary>
/// Finds an encode's two files: the output (outside the catalogue) and the source (its catalogue file when the entry has an
/// item). When the source's place holds another file now, the original's graph is the one measured at the size the entry recorded.
/// </summary>
/// <param name="entries">Encode entries.</param>
/// <param name="files">The catalogue's present files.</param>
/// <param name="profiles">Profiles.</param>
public sealed class GetBitrateCompareHandler(ITranscodeEntryRepository entries, IHealthFileReadModel files, IBitrateProfileRepository profiles)
{
    /// <summary>Loads.</summary>
    /// <param name="entry">The encode.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The two files, or <see langword="null"/> when the entry is gone or has no output.</returns>
    public async Task<BitrateCompareTargets?> HandleAsync(TranscodeEntryId entry, CancellationToken cancellationToken)
    {
        var found = await entries.GetAsync(entry, cancellationToken).ConfigureAwait(false);
        if (found is null || string.IsNullOrWhiteSpace(found.OutputPath))
        {
            return null;
        }

        var output = BitrateTargets.Outside(found.OutputPath);
        var encode = BitrateTargets.View(output, await profiles.GetForPathAsync(output.Path, cancellationToken).ConfigureAwait(false));
        BitrateTarget source = BitrateTargets.Outside(found.SourcePath) with { Title = found.Title };
        if (found.MediaItemId is { } item)
        {
            var itemFiles = await files.GetFilesAsync(cancellationToken, item).ConfigureAwait(false);
            if (itemFiles.FirstOrDefault(file => string.Equals(file.Path, found.SourcePath, StringComparison.OrdinalIgnoreCase)) is { } file)
            {
                source = BitrateTargets.Of(file);
            }
        }

        var stored = source.FileId is { } id
            ? await profiles.GetForFilesAsync([id], cancellationToken).ConfigureAwait(false)
            : await profiles.GetForPathAsync(source.Path, cancellationToken).ConfigureAwait(false);
        var original = BitrateTargets.View(source, stored);
        var replaced = original.SizeNow is { } size && (size != found.SourceSizeBytes || original.LastWriteNow != found.SourceLastWriteUtc);
        if (encode is { State: BitrateState.Missing, Profile: { } measured } && original.SizeNow == measured.MeasuredSizeBytes)
        {
            // The user put this encode in the original's place: the encode is not gone, it is the file there now.
            encode = encode with { State = BitrateState.Current };
        }
        else if (encode is { State: BitrateState.Missing, Profile: null } && replaced && found.Result is { } result && original.SizeNow == result.OutputBytes)
        {
            // The encode was put in the original's place and its graph went with it (the library file took it over, or measured it):
            // the file there now is the encode.
            encode = original with { Target = source with { Title = output.Title }, Earlier = null };
        }

        if (replaced)
        {
            var before = stored.Where(p => p.MeasuredSizeBytes == found.SourceSizeBytes).MaxBy(p => p.MeasuredAtUtc);
            original = original with { State = before is null ? BitrateState.NotMeasured : BitrateState.Outdated, Profile = before, Earlier = null };
        }

        return new BitrateCompareTargets(found.Title, encode, original, replaced);
    }
}

/// <summary>One row of a graph's CSV (a second, a bucket or a frame).</summary>
/// <param name="Start">Start (seconds).</param>
/// <param name="End">End (seconds).</param>
/// <param name="Frame">The frame's number (frames only).</param>
/// <param name="Value">kbit/s of the bucket, or the frame's size in KB.</param>
/// <param name="Low">The lowest second's kbit/s.</param>
/// <param name="High">The highest second's kbit/s.</param>
/// <param name="IsKey">Whether the frame is a key frame.</param>
/// <param name="Lufs">The loudness, or <see langword="null"/> for silence.</param>
/// <param name="Other">The second file's value, if shown.</param>
public sealed record BitrateCsvRow(double Start, double End, long? Frame, double Value, double Low, double High, bool IsKey, double? Lufs, double? Other);

/// <summary>Export the values of a graph's view.</summary>
/// <param name="Title">The file's title.</param>
/// <param name="Frames">Whether the rows are frames (KB) or buckets (kbit/s).</param>
/// <param name="Rows">The rows.</param>
/// <param name="Format">Separator and numbers (the user's list separator, as the other exports), or the invariant format.</param>
public sealed record ExportBitrateCsvCommand(string Title, bool Frames, IReadOnlyList<BitrateCsvRow> Rows, Analysis.Dataset.CsvFormat? Format = null);

/// <summary>Writes a graph's view as CSV into the data folder's exports.</summary>
/// <param name="writer">Export writer.</param>
/// <param name="clock">Clock.</param>
public sealed class ExportBitrateCsvHandler(Analysis.Dataset.IExportWriter writer, IClock clock)
{
    /// <summary>The file name.</summary>
    public const string FileName = "bitrate.csv";

    /// <summary>Writes.</summary>
    /// <param name="command">What.</param>
    /// <returns>The file written.</returns>
    public string Handle(ExportBitrateCsvCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var folder = writer.CreateFolder($"bitrate-{clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}");
        using (var csv = folder.CreateText(FileName, byteOrderMark: true))
        {
            var format = command.Format ?? Analysis.Dataset.CsvFormat.Invariant;
            var c = format.Culture;
            csv.WriteLine("# " + command.Title.Replace('\n', ' '));
            csv.WriteLine(command.Frames
                ? Analysis.Dataset.Csv.Line(format, "start_s", "end_s", "frame", "size_kb", "key", "loudness_lufs", "other_kb")
                : Analysis.Dataset.Csv.Line(format, "start_s", "end_s", "kbps", "lowest_second_kbps", "highest_second_kbps", "loudness_lufs", "other_kbps"));
            foreach (var row in command.Rows)
            {
                csv.WriteLine(command.Frames
                    ? Analysis.Dataset.Csv.Line(format, row.Start.ToString("0.000", c), row.End.ToString("0.000", c), row.Frame?.ToString(c),
                        row.Value.ToString("0.00", c), row.IsKey ? "1" : "0", row.Lufs?.ToString("0.0", c), row.Other?.ToString("0.00", c))
                    : Analysis.Dataset.Csv.Line(format, row.Start.ToString("0.###", c), row.End.ToString("0.###", c), row.Value.ToString("0", c),
                        row.Low.ToString("0", c), row.High.ToString("0", c), row.Lufs?.ToString("0.0", c), row.Other?.ToString("0", c)));
            }
        }

        return Path.Combine(folder.AbsolutePath, FileName);
    }
}
