using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Jobs;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>One film for the analysis line.</summary>
/// <param name="Id">The waiting entry.</param>
/// <param name="Title">Its title (shown while it waits).</param>
/// <param name="Settings">Settings to analyse with (the editor's current values), or <see langword="null"/> for the entry's own.</param>
/// <param name="VmafTarget">VMAF target.</param>
/// <param name="Thorough">6 samples of 20 s instead of 4 of 10 s.</param>
/// <param name="CompareSpeeds">Also measure the found CRF at the neighbouring presets.</param>
public sealed record SuggestRequest(TranscodeEntryId Id, string Title, TranscodeSettings? Settings, double VmafTarget, bool Thorough, bool CompareSpeeds = false);

/// <summary>Where a film is in the analysis line.</summary>
public enum SuggestRunStage
{
    /// <summary>Waits for its turn.</summary>
    Waiting = 0,

    /// <summary>Being analysed.</summary>
    Running = 1,

    /// <summary>The analysis failed (the reason is kept until the film is analysed again).</summary>
    Failed = 2,
}

/// <summary>State of one film in the analysis line.</summary>
/// <param name="Id">The entry.</param>
/// <param name="Title">Its title.</param>
/// <param name="Stage">Where it is.</param>
/// <param name="Place">Place among the waiting films (1 = next), 0 otherwise.</param>
/// <param name="Progress">The latest progress of a running analysis.</param>
/// <param name="Probes">The probes finished so far (running analysis).</param>
/// <param name="Error">Why it failed.</param>
/// <param name="Request">The request.</param>
public sealed record SuggestRunState(
    TranscodeEntryId Id,
    string Title,
    SuggestRunStage Stage,
    int Place,
    SuggestProgress? Progress,
    IReadOnlyList<SuggestProbe> Probes,
    string? Error,
    SuggestRequest Request);

/// <summary>What the analysis line is doing (for the Encode page; polled twice a second).</summary>
/// <param name="States">The running film first, then the waiting ones in order, then the failed ones.</param>
/// <param name="Done">Films finished since the line last started (for "2 of 4").</param>
/// <param name="RemainingCurrent">Likely time left for the film in progress, once its first sample was measured.</param>
/// <param name="RemainingAll">
/// Likely time left for the whole line, when known: the film in progress (its own estimate, before its first sample what is left of an
/// average film of the line) and the waiting films at the average of the films already analysed.
/// </param>
/// <param name="WaitsForEncode">Whether the line waits until the film being encoded is finished (one after the other).</param>
/// <param name="Elapsed">How long the line has been running since it started.</param>
public sealed record SuggestRunnerSnapshot(
    IReadOnlyList<SuggestRunState> States,
    int Done,
    TimeSpan? RemainingCurrent,
    TimeSpan? RemainingAll,
    bool WaitsForEncode = false,
    TimeSpan? Elapsed = null)
{
    /// <summary>Gets the idle snapshot.</summary>
    public static SuggestRunnerSnapshot Empty { get; } = new([], 0, null, null);

    /// <summary>Gets a value indicating whether a film is being analysed or waits for it.</summary>
    public bool IsRunning => States.Any(state => state.Stage is SuggestRunStage.Waiting or SuggestRunStage.Running);

    /// <summary>Gets the film being analysed.</summary>
    public SuggestRunState? Current => States.FirstOrDefault(state => state.Stage == SuggestRunStage.Running);

    /// <summary>Gets the number of films waiting.</summary>
    public int Waiting => States.Count(state => state.Stage == SuggestRunStage.Waiting);

    /// <summary>Returns the state of an entry, if it is in the line.</summary>
    /// <param name="id">The entry.</param>
    /// <returns>The state, or <see langword="null"/>.</returns>
    public SuggestRunState? Of(TranscodeEntryId id) => States.FirstOrDefault(state => state.Id == id);
}

/// <summary>What happens to what a running analysis measured when the user stops it.</summary>
public enum SuggestStopChoice
{
    /// <summary>Nothing to keep (it waits, or no probe is finished yet): it simply stops.</summary>
    Discard = 0,

    /// <summary>The film has no earlier analysis: the probes measured make its suggestion without a question.</summary>
    Keep = 1,

    /// <summary>The film has an earlier analysis: the user is asked whether the probes measured now replace it.</summary>
    Ask = 2,
}

/// <summary>
/// Whether stopping an analysis keeps what it measured (a thorough analysis stopped after four good probes must not bring an
/// earlier quick analysis back).
/// </summary>
public static class SuggestStopPolicy
{
    /// <summary>Decides what a stop does with the film's analysis in progress.</summary>
    /// <param name="state">The film's state in the analysis line, or <see langword="null"/> when it is not in it.</param>
    /// <param name="hasEarlier">Whether the film has a stored analysis already.</param>
    /// <returns>The choice.</returns>
    public static SuggestStopChoice Decide(SuggestRunState? state, bool hasEarlier) =>
        state is not { Stage: SuggestRunStage.Running, Probes.Count: > 0 } ? SuggestStopChoice.Discard
        : hasEarlier ? SuggestStopChoice.Ask
        : SuggestStopChoice.Keep;
}

/// <summary>
/// The analysis line of <em>Analyse &amp; suggest</em>: the ticked films — and the editor's own
/// request, which goes first — are analysed one after another in the background, independent of the page and the selected entry.
/// Every finished suggestion is stored with its entry and changes nothing until the user accepts it. A running analysis job of the
/// catalogue pauses meanwhile (like during an encode); closing the app stops the line (the stored suggestions stay). When the
/// user chose <em>one after the other</em>, the next film waits while a film is being encoded. A film stopped with
/// <em>keep what was measured</em> stores the suggestion made from its probes (<see cref="TranscodeSuggestion.Stopped"/>).
/// </summary>
/// <param name="scopeFactory">Scope factory (repositories per step).</param>
/// <param name="gate">Job pipeline gate.</param>
/// <param name="coordinator">Turns with the encode queue.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class TranscodeSuggestRunner(
    IServiceScopeFactory scopeFactory,
    IJobPipelineGate gate,
    TranscodeWorkCoordinator coordinator,
    IClock clock,
    ILogger<TranscodeSuggestRunner> logger)
{
    private readonly Lock _gate = new();
    private readonly List<SuggestRequest> _waiting = [];
    private readonly Dictionary<TranscodeEntryId, SuggestRunState> _failed = [];
    private readonly List<TimeSpan> _durations = [];
    private readonly CancellationTokenSource _shutdown = new();
    private SuggestRunState? _current;
    private CancellationTokenSource? _currentCancellation;
    private CancellationTokenSource? _currentFinish;
    private Task? _loop;
    private bool _looping;
    private bool _waitsForEncode;
    private int _done;
    private DateTime _lineStarted;
    private DateTime _currentStarted;

    /// <summary>Raised when a suggestion was stored with its entry (the queue list reloads).</summary>
    public event EventHandler<TranscodeEntryId>? SuggestionRecorded;

    /// <summary>Gets the current snapshot.</summary>
    public SuggestRunnerSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                var states = new List<SuggestRunState>();
                if (_current is { } current)
                {
                    states.Add(current);
                }

                states.AddRange(_waiting.Select((request, index) => new SuggestRunState(request.Id, request.Title, SuggestRunStage.Waiting, index + 1, null, [], null, request)));
                states.AddRange(_failed.Values);
                var now = clock.UtcNow;
                var (left, all) = LineTime(_current?.Progress, _current is null ? null : now - _currentStarted, _durations, _waiting.Count);
                TimeSpan? elapsed = _looping && now > _lineStarted ? now - _lineStarted : null;
                return new SuggestRunnerSnapshot(states, _done, left, all, _waitsForEncode, elapsed);
            }
        }
    }

    /// <summary>
    /// Returns the time left of the line (pure). The film in progress knows its own time only once its first sample was measured — before
    /// that (a GoPro clip measured whole: its whole first probe) what is left of an average film of the line stands in for it, so the time
    /// for all stays on the screen. A film that already took longer than
    /// the average counts as nearly done.
    /// </summary>
    /// <param name="progress">The latest progress of the film in progress, if any.</param>
    /// <param name="runningFor">How long the film in progress has been analysed, or <see langword="null"/> when none runs.</param>
    /// <param name="durations">How long the films analysed in this line took.</param>
    /// <param name="waiting">The films waiting.</param>
    /// <returns>The time left of the film in progress (its own estimate only) and of the whole line, each when known.</returns>
    internal static (TimeSpan? Current, TimeSpan? All) LineTime(SuggestProgress? progress, TimeSpan? runningFor, IReadOnlyList<TimeSpan> durations, int waiting)
    {
        var left = progress?.Remaining;
        TimeSpan? perFilm = durations.Count > 0
            ? TimeSpan.FromSeconds(durations.Average(duration => duration.TotalSeconds))
            : progress is { Remaining: { } remaining } ? progress.Elapsed + remaining : null;
        TimeSpan? current = left
            ?? (runningFor is null ? TimeSpan.Zero
                : perFilm is { } average && durations.Count > 0 ? (average > runningFor.Value ? average - runningFor.Value : TimeSpan.Zero)
                : null);
        TimeSpan? all = current is not { } now ? null
            : waiting == 0 ? (runningFor is null ? null : now)
            : perFilm is { } each ? now + (each * waiting)
            : null;
        return (left, all);
    }

    /// <summary>Puts films into the analysis line; a film already waiting gets the new request, a running one is left as it is.</summary>
    /// <param name="requests">The films.</param>
    /// <param name="first">Whether they go before the waiting films (the editor's own request).</param>
    public void Enqueue(IReadOnlyList<SuggestRequest> requests, bool first = false)
    {
        ArgumentNullException.ThrowIfNull(requests);
        lock (_gate)
        {
            if (_shutdown.IsCancellationRequested)
            {
                return;
            }

            var added = new List<SuggestRequest>();
            foreach (var request in requests.DistinctBy(request => request.Id))
            {
                if (_current?.Id == request.Id)
                {
                    continue;
                }

                _failed.Remove(request.Id);
                _waiting.RemoveAll(waiting => waiting.Id == request.Id);
                added.Add(request);
            }

            if (first)
            {
                _waiting.InsertRange(0, added);
            }
            else
            {
                _waiting.AddRange(added);
            }

            if (_waiting.Count > 0)
            {
                coordinator.SetAnalysisWork(true);
            }

            if (!_looping && _waiting.Count > 0)
            {
                _looping = true;
                _done = 0;
                _lineStarted = clock.UtcNow;
                _loop = Task.Run(LoopAsync, CancellationToken.None);
            }
        }

        logger.LogInformation("Analyse & suggest: {Count} film(s) put into the analysis line{First}: {Titles}", requests.Count,
            first ? " (first)" : string.Empty, string.Join(" | ", requests.Select(request => request.Title)));
    }

    /// <summary>
    /// Takes a film out of the line: a running analysis stops — with <paramref name="keepMeasured"/> the probes it finished make its suggestion
    /// (it replaces an earlier one), otherwise nothing is stored.
    /// </summary>
    /// <param name="id">The entry.</param>
    /// <param name="keepMeasured">Whether a running analysis keeps what it measured.</param>
    public void Cancel(TranscodeEntryId id, bool keepMeasured = false)
    {
        string? running = null;
        CancellationTokenSource? stop = null;
        lock (_gate)
        {
            _waiting.RemoveAll(request => request.Id == id);
            _failed.Remove(id);
            if (_current is { } current && current.Id == id)
            {
                running = current.Title;
                stop = keepMeasured ? _currentFinish : _currentCancellation;
            }
        }

        Cancellations.Cancel(stop);

        if (running is not null)
        {
            logger.LogInformation("Analyse & suggest of {Title}: stopped by the user{Keep}", running, keepMeasured ? " — what it measured is kept" : string.Empty);
        }
    }

    /// <summary>
    /// Stops the running analysis and empties the line (the suggestions already stored stay); the film in progress keeps what it measured
    /// when it is <paramref name="keepMeasuredOf"/> (the user was asked about that film — the line may have moved on meanwhile).
    /// </summary>
    /// <param name="keepMeasuredOf">The film whose analysis in progress keeps what it measured, if any.</param>
    public void CancelAll(TranscodeEntryId? keepMeasuredOf = null)
    {
        bool keep;
        CancellationTokenSource? stop;
        lock (_gate)
        {
            _waiting.Clear();
            _failed.Clear();
            keep = keepMeasuredOf is { } id && _current?.Id == id;
            stop = keep ? _currentFinish : _currentCancellation;
        }

        Cancellations.Cancel(stop);

        logger.LogInformation("Analyse & suggest: the analysis line was stopped{Keep}", keep ? " — the film in progress keeps what it measured" : string.Empty);
    }

    /// <summary>Stops everything for the app exit.</summary>
    /// <returns>A task that completes when the line ended.</returns>
    public async Task ShutdownAsync()
    {
        Task? loop;
        CancellationTokenSource? current;
        lock (_gate)
        {
            _waiting.Clear();
            current = _currentCancellation;
            loop = _loop;
        }

        Cancellations.Cancel(_shutdown, current);

        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                logger.LogWarning("The analysis line did not stop within 30 s");
            }
        }
    }

    private async Task LoopAsync()
    {
        IDisposable? hold = null;
        var ended = false;
        try
        {
            while (true)
            {
                SuggestRequest? next = null;
                CancellationTokenSource? cancellation = null;
                CancellationTokenSource? finish = null;
                lock (_gate)
                {
                    if (_waiting.Count == 0 || _shutdown.IsCancellationRequested)
                    {
                        _looping = false;
                        _waitsForEncode = false;
                        coordinator.SetAnalysisWork(false);
                        ended = true;
                        return;
                    }

                    // One after the other: the next film waits while a film is being encoded.
                    _waitsForEncode = coordinator.AnalysisMustWait;
                    if (!_waitsForEncode)
                    {
                        next = _waiting[0];
                        _waiting.RemoveAt(0);
                        cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                        _currentCancellation = cancellation;
                        finish = new CancellationTokenSource();
                        _currentFinish = finish;
                        _currentStarted = clock.UtcNow;
                        _current = new SuggestRunState(next.Id, next.Title, SuggestRunStage.Running, 0, null, [], null, next);
                    }
                }

                if (next is not { } request || cancellation is null || finish is null)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), _shutdown.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Shutdown: the next round ends the loop.
                    }

                    continue;
                }

                try
                {
                    hold ??= await gate.SuspendForTranscodeAsync(cancellation.Token).ConfigureAwait(false);
                    await AnalyseAsync(request, cancellation.Token, finish.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested || finish.IsCancellationRequested)
                {
                    logger.LogInformation("Analyse & suggest of {Title} stopped{Nothing}", request.Title,
                        cancellation.IsCancellationRequested ? string.Empty : " before its first probe — nothing to keep");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    logger.LogError(ex, "Analyse & suggest of {Title} failed unexpectedly", request.Title);
                    Fail(request, ex.Message);
                }
                finally
                {
                    lock (_gate)
                    {
                        _current = null;
                        _currentCancellation = null;
                        _currentFinish = null;
                    }

                    cancellation.Dispose();
                    finish.Dispose();
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                // Only an unexpected end clears the flags here: after a normal end a new loop may already run.
                if (!ended)
                {
                    _looping = false;
                    _waitsForEncode = false;
                    coordinator.SetAnalysisWork(false);
                }

                _current = null;
            }

            hold?.Dispose();
        }
    }

    private async Task AnalyseAsync(SuggestRequest request, CancellationToken cancellationToken, CancellationToken finish)
    {
        // 1. The entry as it is now and what the finished encodes taught (short scope): it must still be waiting.
        TranscodeEntry? entry;
        SuggestionTuning tuning;
        SuggestPoint? start = null;
        using (var scope = scopeFactory.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ITranscodeEntryRepository>();
            entry = await repository.GetAsync(request.Id, cancellationToken).ConfigureAwait(false);
            var kind = entry?.Kind ?? EncodeSourceKind.Film;
            tuning = await scope.ServiceProvider.GetRequiredService<GetSuggestionTuningHandler>().HandleAsync(kind, cancellationToken).ConfigureAwait(false);
            if (entry is { Kind: EncodeSourceKind.GoPro })
            {
                start = await GoProStartAsync(repository, entry, cancellationToken).ConfigureAwait(false);
            }
        }

        if (entry is not { State: TranscodeState.Queued })
        {
            Fail(request, entry is null ? "The entry was removed from the queue." : "The entry is no longer waiting — its encode started.");
            return;
        }

        // 2. The analysis (minutes; no database).
        Result<TranscodeSuggestion> result;
        using (var scope = scopeFactory.CreateScope())
        {
            var handler = scope.ServiceProvider.GetRequiredService<AnalyseAndSuggestHandler>();
            var command = new AnalyseAndSuggestCommand(UpdateTranscodeEntryHandler.SourceOf(entry), request.Settings ?? entry.Settings, request.Thorough, request.VmafTarget,
                entry.Id.ToString(), request.CompareSpeeds, tuning, start);
            result = await handler.HandleAsync(command, new Reporter(this, request.Id), cancellationToken, finish).ConfigureAwait(false);
        }

        if (result.IsFailure)
        {
            logger.LogWarning("Analyse & suggest of {Title} failed: {Error}", request.Title, result.Error!.Message);
            Fail(request, result.Error.Message);
            return;
        }

        // 3. Stored with the entry (short scope) — it changes nothing until the user accepts it.
        using (var scope = scopeFactory.CreateScope())
        {
            var current = await scope.ServiceProvider.GetRequiredService<ITranscodeEntryRepository>().GetAsync(request.Id, CancellationToken.None).ConfigureAwait(false);
            if (current is null)
            {
                Fail(request, "The entry was removed from the queue.");
                return;
            }

            var recorded = current.RecordSuggestion(result.Value, clock.UtcNow);
            if (recorded.IsFailure)
            {
                Fail(request, recorded.Error!.Message);
                return;
            }

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }

        var suggestion = result.Value;
        lock (_gate)
        {
            _done++;

            // A stopped analysis is shorter than a film's: it says nothing about the time the waiting films need.
            if (!suggestion.Stopped)
            {
                _durations.Add(suggestion.Elapsed);
            }
        }

        logger.LogInformation("Analyse & suggest of {Title}: {Copy}{Encoder} CRF {Crf} → VMAF {Vmaf:0.0} (weakest {Weakest:0.0}, target {Target}), ≈ {Bytes:0.00} GB, {Probes} probes in {Elapsed} ({Searched}){Stopped}",
            request.Title, suggestion.CopyVideo ? "copy the video — re-encoding does not pay off; measured best " : string.Empty, QualityPolicy.EncoderName(suggestion.Settings.Encoder),
            suggestion.Best.Crf, suggestion.Best.Vmaf, suggestion.Best.LowestSample, suggestion.VmafTarget,
            suggestion.Estimate.ExpectedBytes / 1e9, suggestion.Results.Count, suggestion.Elapsed,
            string.Join(", ", suggestion.Results.GroupBy(result => result.Encoder).Select(group => $"{QualityPolicy.EncoderName(group.Key)} {group.Count()}")),
            suggestion.Stopped ? " — stopped by the user, made from the probes measured until then; it replaces any earlier analysis" : string.Empty);
        SuggestionRecorded?.Invoke(this, request.Id);
    }

    /// <summary>
    /// Returns where a GoPro clip's search starts: the median of the answers that reached the target among the clips of the same
    /// folder (the same trip and camera), otherwise among every GoPro clip (<see cref="GoProPolicy.TripStart"/>); <see langword="null"/> before the first.
    /// </summary>
    private static async Task<SuggestPoint?> GoProStartAsync(ITranscodeEntryRepository repository, TranscodeEntry entry, CancellationToken cancellationToken)
    {
        var open = await repository.GetOpenAsync(cancellationToken).ConfigureAwait(false);
        var finished = await repository.GetFinishedAsync(null, 200, cancellationToken).ConfigureAwait(false);
        var folder = Path.GetDirectoryName(entry.SourcePath);
        var reached = open.Concat(finished)
            .Where(other => other.Kind == EncodeSourceKind.GoPro && other.Id != entry.Id && other.Suggestion is { ReachedTarget: true, FitsSizeLimit: true })
            .OrderByDescending(other => other.Suggestion!.AnalysedAtUtc)
            .ToList();
        var trip = reached.Where(other => string.Equals(Path.GetDirectoryName(other.SourcePath), folder, StringComparison.OrdinalIgnoreCase)).ToList();
        return GoProPolicy.TripStart([.. (trip.Count > 0 ? trip : reached).Select(other => new SuggestPoint(other.Suggestion!.Settings.Encoder, other.Suggestion.Best.Crf))]);
    }

    private void Fail(SuggestRequest request, string error)
    {
        lock (_gate)
        {
            _done++;
            _failed[request.Id] = new SuggestRunState(request.Id, request.Title, SuggestRunStage.Failed, 0, null, [], error, request);
        }
    }

    private void OnProgress(TranscodeEntryId id, SuggestProgress value)
    {
        lock (_gate)
        {
            if (_current is { } current && current.Id == id)
            {
                _current = current with { Progress = value, Probes = value.Finished is { } finished ? [.. current.Probes, finished] : current.Probes };
            }
        }
    }

    /// <summary>Receives the progress synchronously on the analysis thread (in order, unlike <see cref="Progress{T}"/>).</summary>
    private sealed class Reporter(TranscodeSuggestRunner owner, TranscodeEntryId id) : IProgress<SuggestProgress>
    {
        public void Report(SuggestProgress value) => owner.OnProgress(id, value);
    }
}
