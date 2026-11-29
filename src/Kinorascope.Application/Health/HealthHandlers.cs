using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Reports;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Health;

namespace Kinorascope.Application.Health;

/// <summary>What to check.</summary>
/// <param name="CheckAll">Every file again (otherwise only files never checked or changed since).</param>
/// <param name="Limit">At most this many files (a sample run of the probe), or <see langword="null"/>.</param>
/// <param name="Files">Only these files (a check from the page's detail), or <see langword="null"/>.</param>
/// <param name="Level">Quick, or full (the whole file decoded).</param>
/// <param name="Items">Only the files of these titles (the new and replaced titles of a sync), or <see langword="null"/>.</param>
public sealed record CheckFileHealthCommand(
    bool CheckAll = false, int? Limit = null, IReadOnlyList<MediaFileId>? Files = null, HealthCheckLevel Level = HealthCheckLevel.Quick,
    IReadOnlyCollection<MediaItemId>? Items = null);

/// <summary>Progress of a health check.</summary>
/// <param name="Processed">Files done.</param>
/// <param name="Total">Files to do.</param>
/// <param name="Current">The files being checked right now (one per running worker).</param>
public sealed record HealthCheckProgress(int Processed, int Total, IReadOnlyList<string> Current);

/// <summary>What a health check did.</summary>
/// <param name="Files">Present media files.</param>
/// <param name="Checked">Files checked now.</param>
/// <param name="Problems">Files with a problem (all checked files).</param>
/// <param name="Warnings">Files with a warning as the worst.</param>
/// <param name="Notes">Files with a note as the worst.</param>
/// <param name="Failed">Files whose check could not run now.</param>
/// <param name="Elapsed">How long it took.</param>
public sealed record HealthCheckReport(int Files, int Checked, int Problems, int Warnings, int Notes, int Failed, TimeSpan Elapsed);

/// <summary>
/// The health check: the due files are measured by <see cref="IFileHealthChecker"/> — up to
/// <see cref="Workers"/> at once, the disk limiter keeping the reads per physical disk in bounds (F: and G: at once) — and each file's
/// findings (<see cref="FileHealthPolicy"/>) are saved at once, so a cancelled check keeps what it found. TMDB's runtimes come from the
/// tracked films and the shows' episodes (the file-number numbering only). A film split into several files (CD1, CD2 …) is checked as
/// one: all its parts when one is due, one after another, its length and a missing part on its last part.
/// </summary>
/// <param name="files">The catalogue's media files.</param>
/// <param name="records">Health records.</param>
/// <param name="checker">The checker.</param>
/// <param name="films">Tracked films (runtimes).</param>
/// <param name="shows">Tracked shows (episode runtimes).</param>
/// <param name="services">Which services' runtimes count, in which order (the ones turned on).</param>
/// <param name="disks">Disk read limiter.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="activity">Marks the check as running (the downloaded tools stay while it runs), or <see langword="null"/>.</param>
public sealed class CheckFileHealthHandler(
    IHealthFileReadModel files,
    IFileHealthRepository records,
    IFileHealthChecker checker,
    ITrackedFilmRepository films,
    ITrackedShowRepository shows,
    OnlineServiceRegistry services,
    IDiskConcurrencyLimiter disks,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<CheckFileHealthHandler> logger,
    HealthCheckActivity? activity = null)
{
    /// <summary>Files checked at once (the disk limiter allows two reads per physical disk).</summary>
    public const int Workers = 4;

    /// <summary>Checks.</summary>
    /// <param name="command">What to check.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token (keeps what was checked).</param>
    /// <returns>The report.</returns>
    public async Task<HealthCheckReport> HandleAsync(CheckFileHealthCommand command, IProgress<HealthCheckProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        using var checking = activity?.Begin();
        var stopwatch = Stopwatch.StartNew();
        var all = await files.GetFilesAsync(cancellationToken).ConfigureAwait(false);
        var byFile = (await records.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(record => record.FileId);
        var runtimes = await RuntimesAsync(cancellationToken).ConfigureAwait(false);
        var wanted = command.Files?.ToHashSet();
        var wantedItems = command.Items?.ToHashSet();

        // A film split into several files is checked as one: when one of its parts is due, all are — its length is the
        // parts together, and the finding stays right when one part is replaced.
        // Judged by an earlier version, due once: a part judged as a single file (its length against the whole film, without the parts'
        // count); damage told by a decoder message now known to be harmless (an HEVC seek into an open GOP).
        bool Outdated(HealthFile file) =>
            byFile.TryGetValue(file.FileId, out var record) && record.Findings.Any(finding =>
                (file.IsPart && finding.Kind == HealthFindingKind.LengthDiffers && finding.Detail is null) ||
                (finding.Kind == HealthFindingKind.DecodeErrors && DecodeLogPolicy.IsKnownHarmless(finding.Detail)));
        var films = all
            .GroupBy(file => file.ItemId)
            .Where(film => film.Any(file => wanted is not null || wantedItems is not null
                ? (wanted?.Contains(file.FileId) ?? false) || (wantedItems?.Contains(file.ItemId) ?? false)
                : !byFile.TryGetValue(file.FileId, out var record) || record.IsDue(file.SizeBytes, file.LastWriteUtc, command.CheckAll) || Outdated(file)))
            .Select(film => (IReadOnlyList<HealthFile>)[.. film.OrderBy(file => file.PartNumber)])
            .OrderBy(film => film[0].Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (command.Limit is { } limit)
        {
            var taken = 0;
            films = [.. films.TakeWhile(film =>
            {
                var take = taken < limit;
                taken += film.Count;
                return take;
            })];
        }

        var due = films.Sum(film => film.Count);
        logger.LogInformation("File health check started: {Due} of {Files} files due, {Parted} films in parts (check all: {CheckAll}, level {Level})",
            due, all.Count, films.Count(film => film.Count > 1), command.CheckAll, command.Level);
        var queue = new Queue<IReadOnlyList<HealthFile>>(films);
        var running = new List<string>();
        var gate = new SemaphoreSlim(1, 1);
        int processed = 0, failed = 0;

        void Running(HealthFile file, bool add)
        {
            lock (running)
            {
                if (add)
                {
                    running.Add(file.ProgressTitle);
                }
                else
                {
                    running.Remove(file.ProgressTitle);
                }

                progress?.Report(new HealthCheckProgress(processed, due, [.. running]));
            }
        }

        async Task WorkAsync()
        {
            while (true)
            {
                IReadOnlyList<HealthFile> film;
                lock (queue)
                {
                    if (!queue.TryDequeue(out film!))
                    {
                        return;
                    }
                }

                // The parts one after another (they share a disk); a single file's length is its own, a film in parts is measured whole.
                var expected = runtimes.ExpectedMinutes(film[0]);
                var results = new List<(HealthFile File, HealthMeasurement? Measurement, string? Error)>();
                foreach (var file in film)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    Running(file, add: true);
                    HealthMeasurement? measurement = null;
                    string? error = null;
                    try
                    {
                        using (await disks.AcquireAsync(file.Path, cancellationToken).ConfigureAwait(false))
                        {
                            measurement = await checker.CheckAsync(new HealthCheckRequest(file.Path, film.Count > 1 ? null : expected, file.Kind == MediaItemKind.Episode, command.Level), cancellationToken)
                                .ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // Cancelled while this film was read: it stays unchecked.
                        return;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // One odd file is that file's failure, never the end of the check (a JSON FFprobe could not finish once stopped
                        // a check of thousands of files).
                        error = ex.Message;
                        if (ex is not (IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException))
                        {
                            logger.LogError(ex, "Health check of {File} failed unexpectedly", file.Path);
                        }
                    }

                    results.Add((file, measurement, error));
                    Running(file, add: false);
                }

                await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    failed += Record(film, results, expected);
                    await unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                    processed += film.Count;
                }
                finally
                {
                    gate.Release();
                }

                lock (running)
                {
                    progress?.Report(new HealthCheckProgress(processed, due, [.. running]));
                }
            }
        }

        int Record(IReadOnlyList<HealthFile> film, List<(HealthFile File, HealthMeasurement? Measurement, string? Error)> results, double? expected)
        {
            // What belongs to the whole film (all parts' length, a missing part) goes to its last part checked.
            var whole = film[0].Kind == MediaItemKind.Movie
                ? FileHealthPolicy.EvaluateFilm([.. results.Select(r => new FilmPartFile(Path.GetFileNameWithoutExtension(r.File.Path), r.Measurement?.Ends?.DurationSeconds))], expected)
                : [];
            var last = results.LastOrDefault(r => r.Measurement is not null).File;
            var failures = 0;
            foreach (var (file, measurement, error) in results)
            {
                if (!byFile.TryGetValue(file.FileId, out var record))
                {
                    record = FileHealthRecord.Start(file.FileId, file.ItemId);
                    records.Add(record);
                    byFile[file.FileId] = record;
                }

                if (measurement is not null)
                {
                    var findings = FileHealthPolicy.Evaluate(measurement);
                    if (file == last && whole.Count > 0)
                    {
                        findings = [.. findings.Concat(whole).OrderByDescending(finding => finding.Severity)];
                    }

                    record.Record(findings, file.SizeBytes, file.LastWriteUtc, measurement.Level, clock.UtcNow);
                    if (findings.Count > 0)
                    {
                        logger.LogInformation("Health of {File}: {Findings}", file.Path, string.Join(", ", findings.Select(f => $"{f.Severity} {f.Kind}")));
                    }
                }
                else
                {
                    failures++;
                    record.RecordFailure(error ?? "Unknown error", clock.UtcNow);
                    logger.LogWarning("Health check of {File} failed: {Error}", file.Path, error);
                }
            }

            return failures;
        }

        // The workers stop at the next film when cancelled; what was checked is saved, then the cancel surfaces as one
        // OperationCanceledException (not the TaskCanceledException of whichever worker ended first).
        await Task.WhenAll(Enumerable.Range(0, Math.Min(Workers, Math.Max(1, films.Count))).Select(_ => Task.Run(WorkAsync, CancellationToken.None))).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var checkedRecords = all.Select(file => byFile.GetValueOrDefault(file.FileId)).OfType<FileHealthRecord>().ToList();
        var report = new HealthCheckReport(
            all.Count,
            processed,
            checkedRecords.Count(record => record.Verdict == HealthSeverity.Problem),
            checkedRecords.Count(record => record.Verdict == HealthSeverity.Warning),
            checkedRecords.Count(record => record.Verdict == HealthSeverity.Note),
            failed,
            stopwatch.Elapsed);
        logger.LogInformation("File health check finished in {Elapsed}: {Checked} files checked, {Problems} with problems, {Warnings} with warnings, {Notes} with notes, {Failed} failed",
            report.Elapsed, report.Checked, report.Problems, report.Warnings, report.Notes, report.Failed);
        return report;
    }

    private async Task<HealthRuntimes> RuntimesAsync(CancellationToken cancellationToken) =>
        HealthRuntimes.From(await films.GetAllAsync(cancellationToken).ConfigureAwait(false), await shows.GetAllAsync(cancellationToken).ConfigureAwait(false), services);
}

/// <summary>
/// The services' runtimes as the health check compares them: a linked film's (by its key), the episodes of the shows compared by their file
/// numbers (a double episode sums both) — from the first service turned on, in the user's order, whose link has them.
/// </summary>
/// <param name="Films">The films' runtimes by film key.</param>
/// <param name="Episodes">The episodes' runtimes by show key, then season and number.</param>
internal sealed record HealthRuntimes(Dictionary<string, int> Films, Dictionary<string, Dictionary<(int Season, int Number), int?>> Episodes)
{
    /// <summary>Collects the runtimes of the tracked films and shows from the services turned on.</summary>
    /// <param name="films">Tracked films.</param>
    /// <param name="shows">Tracked shows.</param>
    /// <param name="services">The services, their switches and their order.</param>
    /// <returns>The runtimes.</returns>
    public static HealthRuntimes From(IReadOnlyList<TrackedFilm> films, IReadOnlyList<TrackedShow> shows, OnlineServiceRegistry services) =>
        From(films, shows, services.Order(ServiceCapability.FilmRuntime), services.Order(ServiceCapability.EpisodeRuntime));

    /// <summary>Collects the runtimes of the tracked films and shows.</summary>
    /// <param name="films">Tracked films.</param>
    /// <param name="shows">Tracked shows.</param>
    /// <param name="filmOrder">The services whose film runtimes count, in order (the first that has one answers).</param>
    /// <param name="episodeOrder">The services whose episode runtimes count, in order.</param>
    /// <returns>The runtimes.</returns>
    public static HealthRuntimes From(IReadOnlyList<TrackedFilm> films, IReadOnlyList<TrackedShow> shows, IReadOnlyList<ServiceId> filmOrder, IReadOnlyList<ServiceId> episodeOrder)
    {
        var filmRuntimes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var film in films)
        {
            if (filmOrder.Select(film.LinkAt).FirstOrDefault(link => link is { IsLinked: true, RuntimeMinutes: > 0 }) is { } link)
            {
                filmRuntimes[film.FilmKey] = link.RuntimeMinutes!.Value;
            }
        }

        var showEpisodes = shows
            .Where(show => show.NumberingMode == EpisodeNumberingMode.FileNumbers)
            .Select(show => (Show: show, Link: episodeOrder.Select(show.LinkAt).FirstOrDefault(link => link is { IsLinked: true } && link.Episodes.Count > 0)))
            .Where(x => x.Link is not null)
            .GroupBy(x => ShowKey(x.Show.LibraryId, x.Show.ShowTitle, x.Show.ShowYear))
            .ToDictionary(group => group.Key, group => group.First().Link!.Episodes.ToDictionary(e => (e.Season, e.Number), e => e.RuntimeMinutes), StringComparer.Ordinal);
        return new HealthRuntimes(filmRuntimes, showEpisodes);
    }

    /// <summary>
    /// Returns whether a subject had a service's data removed for its age (it needs a new check) — whether that service is turned on or not:
    /// a finding keeps a copy of the runtime, which goes with the data it came from.
    /// </summary>
    /// <param name="links">The subject's links.</param>
    /// <returns><see langword="true"/> when a link had its data removed.</returns>
    public static bool DataRemoved(IEnumerable<ServiceLink> links) => links.Any(link => link.DataRemovedAtUtc is not null);

    /// <summary>Returns the key a show's runtimes are kept under.</summary>
    /// <param name="library">The series library.</param>
    /// <param name="title">The show's title.</param>
    /// <param name="year">The show's year.</param>
    /// <returns>The key.</returns>
    public static string ShowKey(LibraryId library, string title, int? year) => $"{library}|{DuplicatePolicy.TitleKey(title)}|{year}";

    /// <summary>Returns the key of a file's film or show (the film key, or the show key).</summary>
    /// <param name="file">The file.</param>
    /// <returns>The key.</returns>
    public static string KeyOf(HealthFile file) =>
        file.Kind == MediaItemKind.Movie ? FilmSeriesPolicy.Key(file.Title, file.Year) : ShowKey(file.LibraryId, file.Title, file.Year);

    /// <summary>Returns TMDB's runtime of a file, when known.</summary>
    /// <param name="file">The file.</param>
    /// <returns>Minutes, or <see langword="null"/>.</returns>
    public double? ExpectedMinutes(HealthFile file)
    {
        if (file.Kind == MediaItemKind.Movie)
        {
            return Films.TryGetValue(FilmSeriesPolicy.Key(file.Title, file.Year), out var minutes) ? minutes : null;
        }

        if (file.Season is not { } season || file.Episode is not { } first || !Episodes.TryGetValue(ShowKey(file.LibraryId, file.Title, file.Year), out var episodes))
        {
            return null;
        }

        var total = 0;
        for (var number = first; number <= (file.EpisodeEnd ?? first); number++)
        {
            if (!episodes.TryGetValue((season, number), out var minutes) || minutes is not > 0)
            {
                return null;
            }

            total += minutes.Value;
        }

        return total;
    }
}

/// <summary>
/// Keeps the health check's <i>length differs</i> findings in step with TMDB's data: such a finding stores a copy of TMDB's runtime,
/// which may be kept no longer than TMDB's data itself (refreshed after six months, removed when it cannot be — TMDB's terms). A
/// finding whose runtime changed is judged again with the new one; a finding of a film or show whose TMDB data was removed goes with
/// it. Nothing else of a health record changes; no file is read. Runs after the background refresh of TMDB data.
/// </summary>
/// <param name="files">The catalogue's present media files.</param>
/// <param name="records">Health records.</param>
/// <param name="films">Tracked films (runtimes).</param>
/// <param name="shows">Tracked shows (episode runtimes).</param>
/// <param name="services">Which services' runtimes count, in which order (the ones turned on).</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="logger">Logger.</param>
public sealed class SyncHealthRuntimesHandler(
    IHealthFileReadModel files, IFileHealthRepository records, ITrackedFilmRepository films, ITrackedShowRepository shows, OnlineServiceRegistry services,
    IUnitOfWork unitOfWork, ILogger<SyncHealthRuntimesHandler> logger)
{
    /// <summary>Revises the findings.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The records changed.</returns>
    public async Task<int> HandleAsync(CancellationToken cancellationToken)
    {
        var withLength = (await records.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(record => record.Findings.Any(finding => finding.Kind == HealthFindingKind.LengthDiffers))
            .ToList();
        if (withLength.Count == 0)
        {
            return 0;
        }

        var present = (await files.GetFilesAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(file => file.FileId);
        var trackedFilms = await films.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var trackedShows = await shows.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var runtimes = HealthRuntimes.From(trackedFilms, trackedShows, services);
        var removed = trackedFilms.Where(film => HealthRuntimes.DataRemoved(film.Links)).Select(film => film.FilmKey)
            .Concat(trackedShows.Where(show => HealthRuntimes.DataRemoved(show.Links)).Select(show => HealthRuntimes.ShowKey(show.LibraryId, show.ShowTitle, show.ShowYear)))
            .ToHashSet(StringComparer.Ordinal);
        var changed = 0;
        foreach (var record in withLength)
        {
            if (!present.TryGetValue(record.FileId, out var file))
            {
                continue;
            }

            var expected = runtimes.ExpectedMinutes(file);
            if (expected is null && !removed.Contains(HealthRuntimes.KeyOf(file)))
            {
                // No runtime for another reason than the TMDB data's age (a link the user removed): not this handler's business.
                continue;
            }

            var before = record.Findings.First(finding => finding.Kind == HealthFindingKind.LengthDiffers).Expected;
            if (record.ReviseLength(expected, file.Kind == MediaItemKind.Episode))
            {
                changed++;
                logger.LogInformation("The length finding of {File} follows TMDB's runtime: {Before} → {After} min ({Result})",
                    file.Path, before, expected?.ToString(CultureInfo.InvariantCulture) ?? "removed with the TMDB data",
                    record.Findings.Any(finding => finding.Kind == HealthFindingKind.LengthDiffers) ? "still differs" : "finding dropped");
            }
        }

        if (changed > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        logger.LogDebug("Health length findings checked against TMDB's runtimes: {Records} with a length finding, {Changed} revised", withLength.Count, changed);
        return changed;
    }
}

/// <summary>One file of the page <i>Health</i>.</summary>
/// <param name="File">The file.</param>
/// <param name="Record">Its health record, or <see langword="null"/> when never checked.</param>
public sealed record HealthRow(HealthFile File, FileHealthRecord? Record)
{
    /// <summary>Gets the worst open finding's severity, or <see langword="null"/>.</summary>
    public HealthSeverity? Verdict => Record?.Verdict;

    /// <summary>Gets a value indicating whether the file was checked (successfully).</summary>
    public bool IsChecked => Record is { LastError: null } && Record.CheckedAtUtc != default;
}

/// <summary>Counts of the page <i>Health</i>.</summary>
/// <param name="Files">Present media files.</param>
/// <param name="Checked">Files checked.</param>
/// <param name="Problems">Files with a problem.</param>
/// <param name="Warnings">Files with a warning as the worst.</param>
/// <param name="Notes">Files with a note as the worst.</param>
/// <param name="Ignored">Files with an ignored finding.</param>
/// <param name="Failed">Files whose last check failed.</param>
public sealed record HealthSummary(int Files, int Checked, int Problems, int Warnings, int Notes, int Ignored, int Failed);

/// <summary>The page <i>Health</i>.</summary>
/// <param name="Rows">Every present media file with its record.</param>
/// <param name="Summary">The counts.</param>
public sealed record HealthOverview(IReadOnlyList<HealthRow> Rows, HealthSummary Summary);

/// <summary>Computes the page <i>Health</i> from the catalogue and the records.</summary>
/// <param name="files">The catalogue's media files.</param>
/// <param name="records">Health records.</param>
public sealed class GetFileHealthHandler(IHealthFileReadModel files, IFileHealthRepository records)
{
    /// <summary>Computes.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The overview.</returns>
    public async Task<HealthOverview> HandleAsync(CancellationToken cancellationToken)
    {
        var all = await files.GetFilesAsync(cancellationToken).ConfigureAwait(false);
        var byFile = (await records.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(record => record.FileId);
        var rows = all.Select(file => new HealthRow(file, byFile.GetValueOrDefault(file.FileId)))
            .OrderByDescending(row => row.Verdict.HasValue)
            .ThenByDescending(row => row.Verdict)
            .ThenBy(row => row.File.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var summary = new HealthSummary(
            all.Count,
            rows.Count(row => row.IsChecked),
            rows.Count(row => row.Verdict == HealthSeverity.Problem),
            rows.Count(row => row.Verdict == HealthSeverity.Warning),
            rows.Count(row => row.Verdict == HealthSeverity.Note),
            rows.Count(row => row.Record?.Ignored.Count > 0),
            rows.Count(row => row.Record?.LastError is not null));
        return new HealthOverview(rows, summary);
    }
}

/// <summary>The health of one catalogue item's files (the item detail).</summary>
/// <param name="files">The catalogue's media files.</param>
/// <param name="records">Health records.</param>
public sealed class GetItemHealthHandler(IHealthFileReadModel files, IFileHealthRepository records)
{
    /// <summary>Reads.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Its files with their records.</returns>
    public async Task<IReadOnlyList<HealthRow>> HandleAsync(MediaItemId itemId, CancellationToken cancellationToken)
    {
        var mine = await files.GetFilesAsync(cancellationToken, itemId).ConfigureAwait(false);
        var byFile = (await records.GetAllAsync(cancellationToken).ConfigureAwait(false)).Where(record => record.ItemId == itemId).ToDictionary(record => record.FileId);
        return [.. mine.Select(file => new HealthRow(file, byFile.GetValueOrDefault(file.FileId)))];
    }
}

/// <summary>The user ignores one finding of a file, or shows it again.</summary>
/// <param name="FileId">The file.</param>
/// <param name="Kind">The finding.</param>
/// <param name="Ignore">Ignore or show again.</param>
public sealed record SetHealthIgnoreCommand(MediaFileId FileId, HealthFindingKind Kind, bool Ignore);

/// <summary>Stores the user's ignore (logged).</summary>
/// <param name="records">Health records.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="logger">Logger.</param>
public sealed class SetHealthIgnoreHandler(IFileHealthRepository records, IUnitOfWork unitOfWork, ILogger<SetHealthIgnoreHandler> logger)
{
    /// <summary>Applies.</summary>
    /// <param name="command">The ignore.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why not.</returns>
    public async Task<Result> HandleAsync(SetHealthIgnoreCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var record = (await records.GetAllAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(r => r.FileId == command.FileId);
        if (record is null)
        {
            return Result.Failure(new Error("Health.NotChecked", "The file has not been checked yet."));
        }

        record.SetIgnored(command.Kind, command.Ignore);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("User {Action} the finding {Kind} of file {File}", command.Ignore ? "ignores" : "shows again", command.Kind, command.FileId);
        return Result.Success();
    }
}

/// <summary>Changes a file's extension to its real container — the one write into a library, after the user confirmed.</summary>
/// <param name="FileId">The file.</param>
public sealed record ChangeExtensionCommand(MediaFileId FileId);

/// <summary>What the extension change did.</summary>
/// <param name="OldPath">The file before.</param>
/// <param name="NewPath">The file now.</param>
public sealed record ExtensionChange(string OldPath, string NewPath);

/// <summary>
/// The extension change (the only write into a library): only for a file whose check found the wrong extension; the new
/// extension must be one the library scans (otherwise the file would vanish from the catalogue); the file is renamed through the
/// guard and the catalogue follows in the same step (the same file, its analysis stays; an episode gets its new key). Logged.
/// </summary>
/// <param name="records">Health records.</param>
/// <param name="items">Media items.</param>
/// <param name="libraries">Libraries.</param>
/// <param name="changer">The guarded rename.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ChangeExtensionHandler(
    IFileHealthRepository records, IMediaItemRepository items, ILibraryRepository libraries, ILibraryExtensionChanger changer, IUnitOfWork unitOfWork, IClock clock,
    ILogger<ChangeExtensionHandler> logger)
{
    /// <summary>Returns the new name of a file with a wrong extension, or <see langword="null"/>.</summary>
    /// <param name="record">Its health record.</param>
    /// <param name="path">Its path.</param>
    /// <returns>The path with the right extension.</returns>
    public static string? NewPath(FileHealthRecord? record, string path)
    {
        var finding = record?.Open.FirstOrDefault(f => f.Kind == HealthFindingKind.WrongExtension);
        return finding?.Detail is { Length: > 0 } extension ? Path.ChangeExtension(path, extension) : null;
    }

    /// <summary>Changes the extension.</summary>
    /// <param name="command">The file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What changed, or why not.</returns>
    public async Task<Result<ExtensionChange>> HandleAsync(ChangeExtensionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var record = (await records.GetAllAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(r => r.FileId == command.FileId);
        if (record is null || await items.GetAsync(record.ItemId, cancellationToken).ConfigureAwait(false) is not { } item ||
            item.Files.FirstOrDefault(f => f.Id == command.FileId) is not { } file ||
            await libraries.GetAsync(item.LibraryId, cancellationToken).ConfigureAwait(false) is not { } library)
        {
            return Result.Failure<ExtensionChange>(new Error("Health.UnknownFile", "The file is not in the catalogue or has not been checked."));
        }

        var oldPath = library.ToAbsolutePath(file.RelativePath);
        if (NewPath(record, oldPath) is not { } newPath)
        {
            return Result.Failure<ExtensionChange>(new Error("Health.NoWrongExtension", "The check found no wrong extension for this file."));
        }

        var extension = Path.GetExtension(newPath).TrimStart('.').ToLowerInvariant();
        if (!library.ScanOptions.VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return Result.Failure<ExtensionChange>(new Error("Health.ExtensionNotScanned",
                $"The library '{library.Name}' does not scan '.{extension}' files, so the renamed file would vanish from the catalogue — the extension stays as it is."));
        }

        try
        {
            changer.ChangeExtension(oldPath, newPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ReadOnlyLibraryViolationException)
        {
            logger.LogWarning("Extension change of {Path} refused: {Message}", oldPath, ex.Message);
            return Result.Failure<ExtensionChange>(new Error("Health.RenameFailed", ex.Message));
        }

        item.RenameFile(file.Id, Path.ChangeExtension(file.RelativePath, extension), clock.UtcNow);
        record.ExtensionChanged(file.LastWriteUtc);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("User-confirmed extension change (the only write into a library): {Old} → {New}", oldPath, newPath);
        return Result.Success(new ExtensionChange(oldPath, newPath));
    }
}

/// <summary>Remuxes a file into Matroska in the encode folder (the user replaces the original himself).</summary>
/// <param name="Path">The file.</param>
public sealed record RemuxCommand(string Path);

/// <summary>Runs a remux into the encode folder.</summary>
/// <param name="remuxer">The remuxer.</param>
/// <param name="settings">Settings (the encode folder).</param>
/// <param name="logger">Logger.</param>
public sealed class RemuxHandler(IRemuxer remuxer, ISettingsStore settings, ILogger<RemuxHandler> logger)
{
    /// <summary>Remuxes.</summary>
    /// <param name="command">The file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was written, or why not.</returns>
    public async Task<Result<RemuxResult>> HandleAsync(RemuxCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(settings.Current.Encode?.Folder))
        {
            return Result.Failure<RemuxResult>(new Error("Health.NoEncodeFolder", "Choose the encode folder on the Encode page first — the remuxed file goes there."));
        }

        var folder = settings.Current.Encode.Folder;
        var name = Path.GetFileNameWithoutExtension(command.Path);
        var output = Path.Combine(folder, name + ".mkv");
        for (var n = 2; File.Exists(output); n++)
        {
            output = Path.Combine(folder, $"{name} (remux {n.ToString(CultureInfo.InvariantCulture)}).mkv");
        }

        var result = await remuxer.RemuxAsync(command.Path, output, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            logger.LogInformation("Remuxed {Source} → {Output} ({Bytes} bytes in {Elapsed})", command.Path, result.Value.OutputPath, result.Value.Bytes, result.Value.Elapsed);
        }
        else
        {
            logger.LogWarning("Remux of {Source} failed: {Error}", command.Path, result.Error!.Message);
        }

        return result;
    }
}

/// <summary>Writes the files with findings as CSV.</summary>
/// <param name="overview">The overview.</param>
/// <param name="writer">Export folder writer.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExportFileHealthCsvHandler(GetFileHealthHandler overview, IExportWriter writer, IClock clock, ILogger<ExportFileHealthCsvHandler> logger)
{
    /// <summary>File name of the export.</summary>
    public const string FileName = "file-health.csv";

    /// <summary>Writes the export.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="format">CSV format.</param>
    /// <returns>The export result.</returns>
    public async Task<ExportResult> HandleAsync(CancellationToken cancellationToken, CsvFormat? format = null)
    {
        format ??= CsvFormat.Invariant;
        var stopwatch = Stopwatch.StartNew();
        var view = await overview.HandleAsync(cancellationToken).ConfigureAwait(false);
        var folder = writer.CreateFolder($"file-health-{clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}");
        var rows = 0;
        using (var csv = folder.CreateText(FileName, byteOrderMark: true))
        {
            await csv.WriteLineAsync(Csv.Line(format, "title", "library", "path", "severity", "finding", "at_seconds", "share", "value", "expected", "detail", "ignored", "part"))
                .ConfigureAwait(false);
            foreach (var row in view.Rows.Where(row => row.Record is { Findings.Count: > 0 }))
            {
                var part = row.File.IsPart ? string.Create(CultureInfo.InvariantCulture, $"{row.File.PartNumber}/{row.File.PartCount}") : null;
                foreach (var finding in row.Record!.Findings)
                {
                    await csv.WriteLineAsync(Csv.Line(format, row.File.DisplayTitle, row.File.LibraryName, row.File.Path, finding.Severity, finding.Kind,
                        finding.AtSeconds, finding.Share, finding.Value, finding.Expected, finding.Detail, row.Record.Ignored.Contains(finding.Kind), part)).ConfigureAwait(false);
                    rows++;
                }
            }
        }

        logger.LogInformation("Exported {Rows} findings to {Folder}", rows, folder.AbsolutePath);
        return new ExportResult(folder.AbsolutePath, Path.Combine(folder.AbsolutePath, FileName), rows, stopwatch.Elapsed);
    }
}
