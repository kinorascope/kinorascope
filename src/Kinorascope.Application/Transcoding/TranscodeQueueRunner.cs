using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>What the encode queue runner is doing (for the Encode page and the tray).</summary>
/// <param name="IsRunning">Whether the queue is being processed.</param>
/// <param name="IsPaused">Whether the current encode is paused.</param>
/// <param name="CurrentId">The entry being encoded.</param>
/// <param name="CurrentTitle">Its title.</param>
/// <param name="Stage">Current step ("Encoding the video in parts", "Verifying (VMAF)", "Waiting for the time window", …).</param>
/// <param name="Percent">Progress of the current entry (0–100), when known.</param>
/// <param name="Fps">Current speed.</param>
/// <param name="Remaining">Estimated remaining time of the current entry.</param>
/// <param name="OutputBytes">Bytes written so far.</param>
/// <param name="Diagnostics">Details for the encode monitor, while an encode runs.</param>
/// <param name="Run">The queue run (the whole queue, not only this film), while the queue runs.</param>
public sealed record TranscodeRunnerSnapshot(
    bool IsRunning,
    bool IsPaused,
    TranscodeEntryId? CurrentId,
    string? CurrentTitle,
    string Stage,
    double? Percent,
    double Fps,
    TimeSpan? Remaining,
    long OutputBytes,
    TranscodeDiagnostics? Diagnostics = null,
    TranscodeQueueRun? Run = null)
{
    /// <summary>Gets the idle snapshot.</summary>
    public static TranscodeRunnerSnapshot Idle { get; } = new(false, false, null, null, "Idle", null, 0, null, 0);

    /// <summary>Gets a value indicating whether an encode is in progress (closing the app would stop it).</summary>
    public bool IsEncoding => IsRunning && CurrentId is not null;

    /// <summary>Gets the current film's place in the run ("film 2 of 5"), while a film is being encoded.</summary>
    public (int Film, int Films)? Place => Run is { } run && CurrentId is not null ? (run.Finished + 1, run.Finished + 1 + run.Waiting) : null;

    /// <summary>
    /// Gets how far the current film is (0–100) for the whole queue's bar: the share of its video encoded (kept parts count from the
    /// start), 100 from the verification on; it never goes back during a film. <see langword="null"/> before the film's first report.
    /// </summary>
    public double? FilmPercent { get; init; }

    /// <summary>
    /// Gets the share of the whole queue done (0–100): the finished films and the current film's
    /// <see cref="FilmPercent"/>, every film counting the same.
    /// </summary>
    public double? QueuePercent => Place is { } place && place.Films > 0
        ? 100.0 * (place.Film - 1 + (Math.Clamp(FilmPercent ?? 0, 0, 100) / 100)) / place.Films
        : null;

    /// <summary>
    /// Gets the likely time left for the whole queue: the current film's remaining time and the expected encode time of the waiting
    /// films that have one (their verification and the films without an estimate are not included).
    /// </summary>
    public TimeSpan? QueueRemaining => Run is { } run && (Remaining is not null || run.WaitingTime > TimeSpan.Zero)
        ? (Remaining ?? TimeSpan.Zero) + run.WaitingTime
        : null;

    /// <summary>Gets the current film's checklist — every step in order and where it is; empty while no film runs.</summary>
    public IReadOnlyList<EncodeStepRow> Steps { get; init; } = [];
}

/// <summary>The checklist of the last film the queue ended (shown in <em>Encode details</em> once the queue is idle).</summary>
/// <param name="Title">The film.</param>
/// <param name="Steps">Its steps as they ended.</param>
public sealed record EncodeFilmSteps(string Title, IReadOnlyList<EncodeStepRow> Steps);

/// <summary>
/// One run of the encode queue — from the user's <em>Start</em> until the queue is empty or stopped (the whole process, not only
/// the current film).
/// </summary>
/// <param name="StartedUtc">When the queue was started.</param>
/// <param name="EndedUtc">When it stopped, or <see langword="null"/> while it runs.</param>
/// <param name="Encoded">Films encoded in this run (with or without warnings).</param>
/// <param name="Failed">Films that failed, did not start or were cancelled in this run.</param>
/// <param name="Waiting">Films queued after the current one.</param>
/// <param name="WaitingTime">
/// Expected encode time of the waiting films that have an estimate (<em>Analyse &amp; suggest</em> measures one part; the parts that
/// will run at once shorten it — <see cref="PartPolicy.ExpectedGain"/>).
/// </param>
/// <param name="WaitingWithoutEstimate">Waiting films without an estimate (never analysed, or analysed with other video settings).</param>
public sealed record TranscodeQueueRun(DateTime StartedUtc, DateTime? EndedUtc, int Encoded, int Failed, int Waiting, TimeSpan WaitingTime, int WaitingWithoutEstimate)
{
    /// <summary>Gets the films finished in this run (encoded, failed or cancelled).</summary>
    public int Finished => Encoded + Failed;

    /// <summary>Gets when this run started the current film (preparing, encoding, verifying), or <see langword="null"/> between films.</summary>
    public DateTime? FilmStartedUtc { get; init; }

    /// <summary>
    /// Gets the waiting entries this run leaves for the user — no accepted suggestion; not counted in
    /// <see cref="Waiting"/>.
    /// </summary>
    public int Left { get; init; }

    /// <summary>
    /// Gets how long each film encoded in this run took, from its start to its verified end.
    /// </summary>
    public IReadOnlyList<TimeSpan> FilmTimes { get; init; } = [];

    /// <summary>
    /// Gets the films of this run whose output did not pass the check against the original: their originals must stay. The app
    /// names them when the run ends.
    /// </summary>
    public IReadOnlyList<string> NotVerified { get; init; } = [];

    /// <summary>Gets the average time of the films encoded in this run, or <see langword="null"/> before the first.</summary>
    public TimeSpan? AverageFilmTime => FilmTimes.Count == 0 ? null : TimeSpan.FromTicks((long)FilmTimes.Average(time => time.Ticks));

    /// <summary>Starts the clock of the next film.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>This run with the film's start.</returns>
    public TranscodeQueueRun StartFilm(DateTime nowUtc) => this with { FilmStartedUtc = nowUtc };

    /// <summary>Counts a finished film; an encoded one adds its time.</summary>
    /// <param name="encoded">Whether the film was encoded (not failed or cancelled).</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>This run with the film counted.</returns>
    public TranscodeQueueRun FinishFilm(bool encoded, DateTime nowUtc) => encoded
        ? this with
        {
            Encoded = Encoded + 1,
            FilmTimes = FilmStartedUtc is { } started ? [.. FilmTimes, nowUtc - started] : FilmTimes,
            FilmStartedUtc = null,
        }
        : this with { Failed = Failed + 1, FilmStartedUtc = null };

    /// <summary>
    /// Counts the waiting films and their expected encode time: each film's measured time for one part, shortened by the parts
    /// expected to run at once for its picture.
    /// </summary>
    /// <param name="waiting">The queued entries after the current one.</param>
    /// <param name="partsAtOnceSetting">Settings → Encode <em>Parts of a film at once</em> (0 = the app decides).</param>
    /// <returns>This run with the new counts.</returns>
    public TranscodeQueueRun WithWaiting(IReadOnlyCollection<TranscodeEntry> waiting, int partsAtOnceSetting = 0)
    {
        ArgumentNullException.ThrowIfNull(waiting);
        var estimated = waiting.Where(entry => entry.Suggestion is not null && entry.SuggestionStatus != SuggestionStatus.Outdated).ToList();
        return this with
        {
            Waiting = waiting.Count,
            WaitingTime = estimated.Aggregate(TimeSpan.Zero, (sum, entry) => sum + ExpectedTime(entry.Suggestion!, partsAtOnceSetting, entry.Settings)),
            WaitingWithoutEstimate = waiting.Count - estimated.Count,
        };
    }

    /// <summary>Returns a waiting film's expected encode time with the parts that will run at once.</summary>
    /// <param name="suggestion">Its suggestion (one part measured).</param>
    /// <param name="partsAtOnceSetting">The user's setting (0 = the app decides).</param>
    /// <param name="current">The film's settings: another measured point of the analysis it uses, or the suggested one.</param>
    /// <returns>The time.</returns>
    public static TimeSpan ExpectedTime(TranscodeSuggestion suggestion, int partsAtOnceSetting, TranscodeSettings? current = null)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        var height = suggestion.SourceHeight;
        var time = current is not null && suggestion.Point(current.Encoder, current.Quality) is { } point ? point.ExpectedTime : suggestion.Estimate.ExpectedTime;
        return time / PartPolicy.ExpectedGain(height, PartPolicy.ExpectedPartsAtOnce(partsAtOnceSetting, height));
    }
}

/// <summary>What the encode monitor shows besides the progress.</summary>
/// <param name="Part">Current part (1-based; the first of those running at once), or 0 in one piece.</param>
/// <param name="Parts">Number of parts, or 0 in one piece.</param>
/// <param name="FramesDone">Frames of the film done.</param>
/// <param name="TotalFrames">Frames of the film (estimate), or 0 when unknown.</param>
/// <param name="Quantizer">Current x265 quantizer.</param>
/// <param name="BitrateKbps">Average bitrate of the current run.</param>
/// <param name="Speed">Speed as a multiple of real time.</param>
/// <param name="Process">The running tool process.</param>
/// <param name="CpuPercent">Processor use of the tool in percent of the whole CPU.</param>
/// <param name="ReadMegabytesPerSecond">Read rate of the tool.</param>
/// <param name="WriteMegabytesPerSecond">Write rate of the tool.</param>
/// <param name="Elapsed">Time since this attempt started.</param>
/// <param name="LogPath">The encode's log file.</param>
/// <param name="OnePieceReason">Why the encode runs in one piece (it cannot continue later), or <see langword="null"/> in parts.</param>
/// <param name="ContinuedFromPercent">Share of the film kept from an earlier attempt, or 0.</param>
/// <param name="PartStates">Every part with how far it is, while encoding in parts (several running at once), or empty.</param>
public sealed record TranscodeDiagnostics(
    int Part,
    int Parts,
    long FramesDone,
    long TotalFrames,
    double? Quantizer,
    double? BitrateKbps,
    double? Speed,
    EncoderProcessSample? Process,
    double? CpuPercent,
    double? ReadMegabytesPerSecond,
    double? WriteMegabytesPerSecond,
    TimeSpan Elapsed,
    string? LogPath,
    string? OnePieceReason,
    double ContinuedFromPercent,
    IReadOnlyList<PartProgress>? PartStates = null)
{
    /// <summary>Gets the numbers of the parts being encoded right now, ascending.</summary>
    public IReadOnlyList<int> RunningParts => PartProgress.Running(PartStates);
}

/// <summary>
/// Processes the encode queue one entry at a time: prepares (probe + plan), encodes, verifies and
/// records the result in the history. The analysis job pauses while the queue runs. Pause suspends the encoder;
/// <em>Stop – continue later</em> and closing the app keep the finished parts of an encode in parts and the entry goes
/// back to the queue; cancel removes the unfinished output and the kept parts; a failed encode keeps its parts for a retry. When the
/// user chose <em>one after the other</em>, the next film waits until the analysis line of <em>Analyse &amp; suggest</em> is empty.
/// Which waiting entries a run takes follows <see cref="QueueTakePolicy"/> and the user's <see cref="UnacceptedEntries"/>: an entry
/// in the analysis line is never started before its analysis ended; a suggestion may be accepted by the queue itself; the rest waits.
/// A film encoded without warnings loses its temporary files (test segments, compare frames) when Settings → Encode says so.
/// </summary>
/// <param name="scopeFactory">Scope factory (repositories per step).</param>
/// <param name="transcoder">Encoder.</param>
/// <param name="verifier">Verifier.</param>
/// <param name="gate">Job pipeline gate.</param>
/// <param name="coordinator">Turns with the analysis line.</param>
/// <param name="suggestions">The analysis line (its entries are not started before their analysis ended).</param>
/// <param name="settings">Settings.</param>
/// <param name="dataFolder">Data folder.</param>
/// <param name="tempFiles">The data folder's temp.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class TranscodeQueueRunner(
    IServiceScopeFactory scopeFactory,
    ITranscoder transcoder,
    ITranscodeVerifier verifier,
    IJobPipelineGate gate,
    TranscodeWorkCoordinator coordinator,
    TranscodeSuggestRunner suggestions,
    ISettingsStore settings,
    IDataFolder dataFolder,
    ITempFileStore tempFiles,
    IClock clock,
    ILogger<TranscodeQueueRunner> logger)
{
    private readonly Lock _gate = new();
    private Task? _loop;
    private CancellationTokenSource? _loopCancellation;
    private CancellationTokenSource? _currentCancellation;
    private ITranscodeRun? _currentRun;
    private bool _stopAfterCurrent;
    private bool _shuttingDown;
    private bool _keepForLater;
    private TranscodeRunnerSnapshot _snapshot = TranscodeRunnerSnapshot.Idle;
    private readonly HashSet<TranscodeEntryId> _refused = [];
    private readonly HashSet<TranscodeEntryId> _reportedLeft = [];
    private TranscodeQueueRun? _run;
    private TranscodeQueueRun? _lastRun;
    private EncodeFilmSteps? _lastFilm;
    private UnacceptedEntries _unaccepted = UnacceptedEntries.All;

    /// <summary>The stage while the queue waits for the analysis line (one after the other; entries still being analysed).</summary>
    public const string WaitingForAnalysisStage = "Waiting for Analyse & suggest to finish";

    /// <summary>The origin of a suggestion the queue accepted by itself (the settings log).</summary>
    public const string AcceptedByQueueOrigin = "Accepted by the encode queue when its analysis was ready";

    /// <summary>Raised when the snapshot changes (progress about once a second).</summary>
    public event EventHandler<TranscodeRunnerSnapshot>? Changed;

    /// <summary>Raised when an entry changed state (the queue list reloads).</summary>
    public event EventHandler? QueueChanged;

    /// <summary>Raised when an entry was encoded and its result stored (the bitrate graphs of the encode and its original).</summary>
    public event EventHandler<TranscodeEntryId>? Encoded;

    /// <summary>Gets the current snapshot.</summary>
    public TranscodeRunnerSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    /// <summary>Gets a value indicating whether the queue is being processed.</summary>
    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>Gets what the running (or last) run does with the waiting entries without an accepted suggestion.</summary>
    public UnacceptedEntries Unaccepted
    {
        get
        {
            lock (_gate)
            {
                return _unaccepted;
            }
        }
    }

    /// <summary>Gets the last finished run of the queue in this session (how long the whole queue took), or <see langword="null"/>.</summary>
    public TranscodeQueueRun? LastRun
    {
        get
        {
            lock (_gate)
            {
                return _lastRun;
            }
        }
    }

    /// <summary>Gets the checklist of the last film that ended in this session (done, failed or stopped), or <see langword="null"/>.</summary>
    public EncodeFilmSteps? LastFilm
    {
        get
        {
            lock (_gate)
            {
                return _lastFilm;
            }
        }
    }

    /// <summary>Returns whether queued encodes may start now (the user's time window).</summary>
    /// <param name="hour">Local hour (0–23).</param>
    /// <param name="startHour">Window start, or <see langword="null"/>.</param>
    /// <param name="endHour">Window end, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> inside the window or without one.</returns>
    public static bool IsInsideWindow(int hour, int? startHour, int? endHour)
    {
        if (startHour is not { } start || endHour is not { } end || start == end)
        {
            return true;
        }

        return start < end ? hour >= start && hour < end : hour >= start || hour < end;
    }

    /// <summary>Puts entries interrupted by the last shutdown back into the queue (call once at start).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of entries queued again.</returns>
    public async Task<int> RecoverAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var entries = scope.ServiceProvider.GetRequiredService<ITranscodeEntryRepository>();
        var interrupted = (await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false))
            .Where(entry => entry.State is TranscodeState.Running or TranscodeState.Paused)
            .ToList();
        foreach (var entry in interrupted)
        {
            entry.Requeue(entry.Position, clock.UtcNow);
            logger.LogInformation("Encode of {Title} was interrupted by the last shutdown; it is queued again", entry.Title);
        }

        if (interrupted.Count > 0)
        {
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return interrupted.Count;
    }

    /// <summary>Starts processing the queue (when it already runs, only the choice for entries without an accepted suggestion changes).</summary>
    /// <param name="unaccepted">What the run does with the waiting entries without an accepted suggestion (before it, all were encoded).</param>
    public void Start(UnacceptedEntries unaccepted = UnacceptedEntries.All)
    {
        lock (_gate)
        {
            _unaccepted = unaccepted;
            _refused.Clear();
            _reportedLeft.Clear();
            if (IsRunning)
            {
                _stopAfterCurrent = false;
                return;
            }

            _stopAfterCurrent = false;
            _shuttingDown = false;
            _keepForLater = false;
            _loopCancellation = new CancellationTokenSource();
            var token = _loopCancellation.Token;
            _loop = Task.Run(() => LoopAsync(token), CancellationToken.None);
        }
    }

    /// <summary>Counts the films waiting in the queue again (call after the user added, removed or moved entries during a run).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task RefreshWaitingAsync(CancellationToken cancellationToken)
    {
        if (!IsRunning)
        {
            return;
        }

        using (var scope = scopeFactory.CreateScope())
        {
            var open = await scope.ServiceProvider.GetRequiredService<ITranscodeEntryRepository>().GetOpenAsync(cancellationToken).ConfigureAwait(false);
            CountWaiting(open, Snapshot.CurrentId, InAnalysisLine());
        }

        Publish(Snapshot);
    }

    /// <summary>Finishes the current encode and then stops.</summary>
    public void StopAfterCurrent()
    {
        lock (_gate)
        {
            _stopAfterCurrent = true;
        }

        Publish(Snapshot with { Stage = Snapshot.CurrentId is null ? "Idle" : Snapshot.Stage + " — stops after this one" });
    }

    /// <summary>Pauses the current encode (suspends the process).</summary>
    public void Pause()
    {
        ITranscodeRun? run;
        lock (_gate)
        {
            run = _currentRun;
        }

        if (run is not null && !Snapshot.IsPaused)
        {
            run.Pause();
            coordinator.SetEncoding(false);
            _ = SetEntryStateAsync(Snapshot.CurrentId, entry => entry.Pause(clock.UtcNow));
            Publish(Snapshot with { IsPaused = true });
            logger.LogInformation("Encode of {Title} paused", Snapshot.CurrentTitle);
        }
    }

    /// <summary>Resumes the paused encode.</summary>
    public void Resume()
    {
        ITranscodeRun? run;
        lock (_gate)
        {
            run = _currentRun;
        }

        if (run is not null && Snapshot.IsPaused)
        {
            run.Resume();
            coordinator.SetEncoding(true);
            _ = SetEntryStateAsync(Snapshot.CurrentId, entry => entry.Resume(clock.UtcNow));
            Publish(Snapshot with { IsPaused = false });
            logger.LogInformation("Encode of {Title} resumed", Snapshot.CurrentTitle);
        }
    }

    /// <summary>
    /// Stops the current encode now and the queue with it; the finished parts are kept and the entry waits in the queue — it
    /// continues from there when the queue is started again (an encode in one piece starts again from the beginning).
    /// </summary>
    public void StopForLater()
    {
        CancellationTokenSource? current;
        lock (_gate)
        {
            _keepForLater = true;
            _stopAfterCurrent = true;
            current = _currentCancellation;
        }

        // After the lock: the encode's ending runs on this thread and takes its own locks (Cancellations).
        Cancellations.Cancel(current);
    }

    /// <summary>Cancels the current encode (its unfinished output is removed); the queue continues with the next entry.</summary>
    public void CancelCurrent()
    {
        CancellationTokenSource? current;
        lock (_gate)
        {
            current = _currentCancellation;
        }

        Cancellations.Cancel(current);
    }

    /// <summary>Stops everything for the app exit: the current encode is killed and will start again next time.</summary>
    /// <returns>A task that completes when the loop ended.</returns>
    public async Task ShutdownAsync()
    {
        Task? loop;
        CancellationTokenSource? current, loopCancellation;
        lock (_gate)
        {
            _shuttingDown = true;
            current = _currentCancellation;
            loopCancellation = _loopCancellation;
            loop = _loop;
        }

        Cancellations.Cancel(current, loopCancellation);

        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                logger.LogWarning("The encode queue did not stop within 30 s");
            }
        }
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        IDisposable? hold = null;
        lock (_gate)
        {
            _run = new TranscodeQueueRun(clock.UtcNow, null, 0, 0, 0, TimeSpan.Zero, 0);
        }

        try
        {
            logger.LogInformation("Encode queue started; waiting entries without an accepted suggestion: {Unaccepted}", Unaccepted switch
            {
                UnacceptedEntries.AcceptWhenReady => "their suggestion is accepted when it is ready (as Accept all), the others stay waiting",
                UnacceptedEntries.OnlyAccepted => "they stay waiting",
                _ => "encoded with their settings",
            });
            while (!cancellationToken.IsCancellationRequested)
            {
                bool stop;
                lock (_gate)
                {
                    stop = _stopAfterCurrent;
                }

                if (stop)
                {
                    break;
                }

                var encode = settings.Current.Encode ?? new EncodeSettings();
                if (!IsInsideWindow(DateTime.Now.Hour, encode.WindowStartHour, encode.WindowEndHour))
                {
                    Publish(TranscodeRunnerSnapshot.Idle with { IsRunning = true, Stage = $"Waiting for the time window ({encode.WindowStartHour:00}:00–{encode.WindowEndHour:00}:00)" });
                    await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // One after the other: the analyses go first, the next film waits until the analysis line is empty.
                if (coordinator.EncodeMustWait)
                {
                    Publish(TranscodeRunnerSnapshot.Idle with { IsRunning = true, Stage = WaitingForAnalysisStage });
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var (next, waitsForAnalysis) = await NextAsync(cancellationToken).ConfigureAwait(false);
                if (next is null)
                {
                    if (!waitsForAnalysis)
                    {
                        break;
                    }

                    // Nothing to encode now, but entries in the analysis line may be taken once their analysis ended.
                    Publish(TranscodeRunnerSnapshot.Idle with { IsRunning = true, Stage = WaitingForAnalysisStage, Run = CurrentRun() });
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                hold ??= await gate.SuspendForTranscodeAsync(cancellationToken).ConfigureAwait(false);
                coordinator.SetEncoding(true);
                try
                {
                    await ProcessAsync(next.Value, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    coordinator.SetEncoding(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "The encode queue stopped because of an unexpected error");
        }
        finally
        {
            hold?.Dispose();
            TranscodeQueueRun? ended;
            lock (_gate)
            {
                ended = _run is { } run ? run with { EndedUtc = clock.UtcNow } : null;
                _lastRun = ended ?? _lastRun;
                _run = null;
            }

            if (ended is not null)
            {
                logger.LogInformation("Encode queue stopped after {Elapsed}: {Encoded} film(s) encoded, {Failed} failed or cancelled, {Waiting} still queued, {NotVerified} not verified",
                    ended.EndedUtc!.Value - ended.StartedUtc, ended.Encoded, ended.Failed, ended.Waiting, ended.NotVerified.Count);
            }
            else
            {
                logger.LogInformation("Encode queue stopped");
            }

            Publish(TranscodeRunnerSnapshot.Idle);
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The entries being analysed or waiting in the analysis line.</summary>
    private HashSet<TranscodeEntryId> InAnalysisLine() =>
        [.. suggestions.Snapshot.States.Where(state => state.Stage is SuggestRunStage.Waiting or SuggestRunStage.Running).Select(state => state.Id)];

    /// <summary>
    /// Finds the next entry to encode in queue order: entries the run leaves waiting are passed over, an open suggestion the run
    /// accepts by itself is accepted first. Without one, says whether entries in the analysis line may still be taken.
    /// </summary>
    private async Task<(TranscodeEntryId? Next, bool WaitsForAnalysis)> NextAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var entries = scope.ServiceProvider.GetRequiredService<ITranscodeEntryRepository>();
        var open = await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false);
        var inLine = InAnalysisLine();
        var waitsForAnalysis = false;
        foreach (var entry in open.Where(entry => entry.State == TranscodeState.Queued))
        {
            var take = Take(entry, inLine);
            if (take == QueueTake.Skip)
            {
                ReportLeft(entry);
                continue;
            }

            if (take == QueueTake.WaitForAnalysis)
            {
                waitsForAnalysis = true;
                continue;
            }

            if (take == QueueTake.AcceptAndEncode)
            {
                var accepted = await scope.ServiceProvider.GetRequiredService<AcceptSuggestionsHandler>()
                    .HandleAsync(new AcceptSuggestionsCommand([entry.Id], AcceptedByQueueOrigin), cancellationToken).ConfigureAwait(false);
                if (!accepted.Accepted.Contains(entry.Id))
                {
                    logger.LogWarning("The encode queue could not accept the suggestion of {Title}; it stays waiting: {Problems}", entry.Title, string.Join(" ", accepted.Problems));
                    lock (_gate)
                    {
                        _refused.Add(entry.Id);
                    }

                    continue;
                }

                QueueChanged?.Invoke(this, EventArgs.Empty);
            }

            CountWaiting(open, entry.Id, inLine);
            return (entry.Id, false);
        }

        CountWaiting(open, null, inLine);
        return (null, waitsForAnalysis);
    }

    private QueueTake Take(TranscodeEntry entry, HashSet<TranscodeEntryId> inLine)
    {
        UnacceptedEntries unaccepted;
        lock (_gate)
        {
            if (_refused.Contains(entry.Id))
            {
                return QueueTake.Skip;
            }

            unaccepted = _unaccepted;
        }

        return QueueTakePolicy.Decide(entry, inLine.Contains(entry.Id), unaccepted);
    }

    private void ReportLeft(TranscodeEntry entry)
    {
        lock (_gate)
        {
            if (!_reportedLeft.Add(entry.Id))
            {
                return;
            }
        }

        logger.LogInformation("The encode queue leaves {Title} waiting: {Reason}", entry.Title, entry.SuggestionStatus switch
        {
            SuggestionStatus.None => "never analysed",
            SuggestionStatus.Open when entry.Suggestion is { IsRecommended: false } => "its suggestion misses the target or does not pay off - the user decides",
            _ => "its suggestion is not accepted",
        });
    }

    private TranscodeQueueRun? CurrentRun()
    {
        lock (_gate)
        {
            return _run;
        }
    }

    private void CountWaiting(IEnumerable<TranscodeEntry> open, TranscodeEntryId? current, HashSet<TranscodeEntryId> inLine)
    {
        var queued = open.Where(entry => entry.State == TranscodeState.Queued && entry.Id != current).ToList();
        var waiting = queued.Where(entry => QueueTakePolicy.IsTaken(Take(entry, inLine))).ToList();
        var partsAtOnce = settings.Current.Encode?.PartsAtOnce ?? 0;
        lock (_gate)
        {
            _run = _run?.WithWaiting(waiting, partsAtOnce) is { } run ? run with { Left = queued.Count - waiting.Count } : null;
        }
    }

    private void CountFinished(bool encoded, string? notVerified = null)
    {
        lock (_gate)
        {
            _run = _run?.FinishFilm(encoded, clock.UtcNow);
            if (notVerified is not null && _run is { } run)
            {
                _run = run with { NotVerified = [.. run.NotVerified, notVerified] };
            }
        }
    }

    private async Task ProcessAsync(TranscodeEntryId id, CancellationToken cancellationToken)
    {
        // 1. Prepare and start (short scope).
        TranscodePlan plan;
        TranscodeTargets targets;
        string title;
        var checklist = EncodeChecklist.Start(clock.UtcNow);
        using (var scope = scopeFactory.CreateScope())
        {
            var entries = scope.ServiceProvider.GetRequiredService<ITranscodeEntryRepository>();
            var entry = await entries.GetAsync(id, cancellationToken).ConfigureAwait(false);
            if (entry is not { State: TranscodeState.Queued })
            {
                return;
            }

            title = entry.Title;
            lock (_gate)
            {
                _run = _run?.StartFilm(clock.UtcNow);
            }

            Publish(new TranscodeRunnerSnapshot(true, false, id, title, "Preparing", null, 0, null, 0) { Steps = checklist.Rows });
            var preparation = scope.ServiceProvider.GetRequiredService<TranscodePreparation>();
            var prepared = await preparation.PrepareAsync(UpdateTranscodeEntryHandler.SourceOf(entry), entry.Settings, cancellationToken).ConfigureAwait(false);
            if (prepared.IsFailure)
            {
                entry.Fail(prepared.Error!.Message, clock.UtcNow);
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                logger.LogWarning("Encode of {Title} not started: {Error}", title, prepared.Error.Message);
                checklist.Finish(EncodeStepState.Failed, clock.UtcNow, prepared.Error.Message);
                KeepLastFilm(title, checklist.Rows);
                CountFinished(encoded: false);
                QueueChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            plan = prepared.Value.Plan;
            checklist.Plan(plan, clock.UtcNow);
            Publish(Snapshot with { Steps = checklist.Rows });
            targets = TranscodeTargetsFactory.Create(dataFolder, entry.OutputPath, id.ToString(), entry.LogPath);
            entry.Start(targets.LogPath, clock.UtcNow);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
        logger.LogInformation("Encoding {Title}: {Source} → {Output} ({Encoder}, {RateControl} {Quality}, preset {Preset}, HDR {Hdr})",
            title, plan.Source.Path, targets.OutputPath, plan.Settings.Encoder, plan.Settings.RateControl, plan.Settings.Quality, plan.Settings.Preset, plan.Hdr.Mode);

        // 2. Encode (hours).
        using var current = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var kept = transcoder.GetResumeState(targets.WorkFolder);
        using var progress = new Progress(this, id, title, plan, targets.LogPath, kept?.Percent ?? 0, checklist, clock);
        var run = transcoder.Start(plan, targets, progress, current.Token);
        progress.Attach(run);
        lock (_gate)
        {
            _currentCancellation = current;
            _currentRun = run;
        }

        TranscodeRunOutcome outcome;
        try
        {
            outcome = await run.Completion.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _currentCancellation = null;
                _currentRun = null;
            }
        }

        // 3. Verify and record.
        TranscodeVerification? verification = null;
        if (outcome.Succeeded)
        {
            verification = await verifier.VerifyAsync(plan, targets.OutputPath, targets.WorkFolder + "-verify", progress, CancellationToken.None).ConfigureAwait(false);
        }

        // An output that did not pass carries the warning in its name: the user replaces originals by hand. The encode's own checks
        // count too — joined parts that differ from the source finish the film all the same, for the user to keep or encode again.
        var outputPath = targets.OutputPath;
        IReadOnlyList<string> notVerified = verification is null ? [] : [.. outcome.NotVerified, .. verification.NotVerified];
        if (notVerified.Count > 0)
        {
            outputPath = transcoder.MarkNotVerified(targets.OutputPath);
            logger.LogWarning("The encode of {Title} did not pass the check against the original — keep the original ({Output}): {Reasons}",
                title, outputPath, string.Join(" | ", notVerified));
        }

        bool shuttingDown;
        lock (_gate)
        {
            shuttingDown = _shuttingDown || _keepForLater;
        }

        // The checklist ends with the film: done (a verification that did not pass fails its step), stopped, or failed where it stopped.
        var ending = outcome.Succeeded
            ? notVerified.Count > 0 ? (EncodeStepState.Failed, notVerified[0]) : (EncodeStepState.Done, (string?)null)
            : shuttingDown || current.IsCancellationRequested ? (EncodeStepState.Stopped, null) : (EncodeStepState.Failed, outcome.Error);
        KeepLastFilm(title, progress.Finish(ending.Item1, ending.Item2));

        using (var scope = scopeFactory.CreateScope())
        {
            var entries = scope.ServiceProvider.GetRequiredService<ITranscodeEntryRepository>();
            var entry = await entries.GetAsync(id, CancellationToken.None).ConfigureAwait(false);
            if (entry is null)
            {
                return;
            }

            if (entry.State == TranscodeState.Paused)
            {
                entry.Resume(clock.UtcNow);
            }

            if (outcome.Succeeded && verification is not null)
            {
                var checks = verification.Checks.Concat(outcome.Notes.Select(note => "Note: " + note)).ToList();
                var size = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
                IReadOnlyList<string> warnings = [.. outcome.NotVerified, .. verification.Warnings];
                entry.Complete(new TranscodeResult(size, outcome.Elapsed, outcome.AverageFps, verification.VmafMean, verification.VmafMinimum,
                    plan.Hdr.Mode, plan.Settings.Preset, outcome.Command, checks, warnings) { NotVerified = notVerified }, clock.UtcNow, outputPath);
                logger.LogInformation("Encoded {Title}: {Before:0.00} GB → {After:0.00} GB in {Elapsed}, {Fps:0.0} fps, VMAF {Vmaf}, {Warnings} warning(s)",
                    title, entry.SourceSizeBytes / 1e9, size / 1e9, outcome.Elapsed, outcome.AverageFps, verification.VmafMean?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "-",
                    warnings.Count);
                CountFinished(encoded: true, notVerified.Count > 0 ? title : null);
            }
            else if (shuttingDown)
            {
                entry.Requeue(entry.Position, clock.UtcNow);
                lock (_gate)
                {
                    _run = _run is { } stopped ? stopped with { FilmStartedUtc = null } : null;
                }
            }
            else if (current.IsCancellationRequested)
            {
                entry.Cancel(clock.UtcNow);
                transcoder.DiscardProgress(targets.WorkFolder); // the user cancelled: the kept parts go too
                CountFinished(encoded: false);
            }
            else
            {
                entry.Fail(outcome.Error ?? "The encode failed.", clock.UtcNow);
                CountFinished(encoded: false);
            }

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }

        if (outcome.Succeeded && verification is { Warnings.Count: 0 } && outcome.NotVerified.Count == 0)
        {
            RemoveTempFiles(id, title);
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
        if (outcome.Succeeded && verification is not null)
        {
            Encoded?.Invoke(this, id);
        }
    }

    /// <summary>Keeps the checklist of the film that ended (<em>Encode details</em> shows it once the queue is idle).</summary>
    /// <param name="title">The film.</param>
    /// <param name="steps">Its steps as they ended.</param>
    private void KeepLastFilm(string title, IReadOnlyList<EncodeStepRow> steps)
    {
        lock (_gate)
        {
            _lastFilm = new EncodeFilmSteps(title, steps);
        }
    }

    /// <summary>
    /// A film encoded without warnings: its test segments, compare frames and verification logs go (Settings → Encode,
    /// on by default). Its parts are already removed by the encode.
    /// </summary>
    /// <param name="id">The entry.</param>
    /// <param name="title">Its title, for the log.</param>
    private void RemoveTempFiles(TranscodeEntryId id, string title)
    {
        if (settings.Current.Encode?.RemoveTempAfterCleanEncode == false)
        {
            return;
        }

        var key = id.ToString();
        var removed = new List<string>();
        var freed = 0L;
        try
        {
            foreach (var item in tempFiles.List().Where(item => string.Equals(item.EntryKey, key, StringComparison.OrdinalIgnoreCase) && TempFilesPolicy.AfterCleanEncode.Contains(item.Kind)))
            {
                freed += tempFiles.Remove(item);
                removed.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{item.Kind} {item.Bytes / 1e6:0.0} MB"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The temporary files of {Title} could not all be removed", title);
        }

        if (removed.Count > 0)
        {
            logger.LogInformation("Removed the temporary files of {Title} after an encode without warnings: {Items} ({Megabytes:0.0} MB in all)", title,
                string.Join(", ", removed), freed / 1e6);
        }
    }

    private async Task SetEntryStateAsync(TranscodeEntryId? id, Action<TranscodeEntry> change)
    {
        if (id is not { } entryId)
        {
            return;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var entry = await scope.ServiceProvider.GetRequiredService<ITranscodeEntryRepository>().GetAsync(entryId, CancellationToken.None).ConfigureAwait(false);
            if (entry is null)
            {
                return;
            }

            change(entry);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (DomainException ex)
        {
            logger.LogDebug(ex, "Entry state not changed");
        }
    }

    /// <summary>
    /// Progress of the verification after an encode (pure; tested): the decode test by its position in the film and its speed, the
    /// VMAF samples by the samples done and the average time per sample so far. The checks of the streams have no measurable progress.
    /// </summary>
    /// <param name="value">The verifier's progress (VMAF: <c>Pass</c> = sample being measured, <c>Passes</c> = samples).</param>
    /// <param name="duration">Film duration in seconds.</param>
    /// <param name="frameRate">Frame rate.</param>
    /// <param name="samplesElapsed">Time since the first VMAF sample started.</param>
    /// <returns>Percent and remaining time, each when known.</returns>
    internal static (double? Percent, TimeSpan? Remaining) VerifyProgress(TranscodeProgress value, double duration, double frameRate, TimeSpan samplesElapsed)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Passes > 1)
        {
            var done = Math.Clamp(value.Pass - 1, 0, value.Passes);
            TimeSpan? left = done > 0 ? samplesElapsed / done * (value.Passes - done) : null;
            return (100.0 * done / value.Passes, left);
        }

        if (duration <= 0 || value.Position <= TimeSpan.Zero)
        {
            return (null, null);
        }

        var share = Math.Clamp(value.Position.TotalSeconds / duration, 0, 1);
        TimeSpan? remaining = value.Fps > 0 ? TimeSpan.FromSeconds((1 - share) * duration * frameRate / value.Fps) : null;
        return (100 * share, remaining);
    }

    private void Publish(TranscodeRunnerSnapshot snapshot)
    {
        lock (_gate)
        {
            snapshot = snapshot with { Run = snapshot.IsRunning ? _run : null };
            _snapshot = snapshot;
        }

        Changed?.Invoke(this, snapshot);
    }

    /// <summary>
    /// Puts fresh process figures into the current snapshot — read and replaced in one step, so a pause or another state published
    /// meanwhile is kept; only while the snapshot is this film's and carries diagnostics.
    /// </summary>
    /// <param name="id">The film measured.</param>
    /// <param name="sample">The tool's processes, or <see langword="null"/> when none runs (the verification's tools are not followed).</param>
    /// <param name="rates">The rates since the previous sample, when known.</param>
    private void RefreshProcess(TranscodeEntryId id, EncoderProcessSample? sample, ProcessRates? rates)
    {
        TranscodeRunnerSnapshot snapshot;
        lock (_gate)
        {
            if (_snapshot.CurrentId != id || _snapshot.Diagnostics is not { } diagnostics || (sample is null && diagnostics.Process is null))
            {
                return;
            }

            snapshot = _snapshot = _snapshot with
            {
                Diagnostics = diagnostics with
                {
                    Process = sample,
                    CpuPercent = rates?.CpuPercent,
                    ReadMegabytesPerSecond = rates?.ReadMegabytesPerSecond,
                    WriteMegabytesPerSecond = rates?.WriteMegabytesPerSecond,
                },
            };
        }

        Changed?.Invoke(this, snapshot);
    }

    /// <summary>
    /// Turns encoder progress into snapshots with percent, remaining time and the process diagnostics. The tool's processes are sampled
    /// on their own clock once a second, not with the tool's reports: parts running at once report in the same instant once a
    /// second, a rate needs two samples apart, and a stage that reports rarely (reading the source, putting the file together) would
    /// stand still. Disposed when the film ends — no figure is published after it.
    /// </summary>
    private sealed class Progress(TranscodeQueueRunner owner, TranscodeEntryId id, string title, TranscodePlan plan, string logPath, double continuedFrom,
        EncodeChecklist checklist, IClock clock)
        : IProgress<TranscodeProgress>, IDisposable
    {
        /// <summary>How often the tool's processes are sampled.</summary>
        private static readonly TimeSpan SampleEvery = TimeSpan.FromSeconds(1);

        private readonly System.Diagnostics.Stopwatch _elapsed = System.Diagnostics.Stopwatch.StartNew();
        private string? _onePieceReason = PartPolicy.OnePieceReason(plan);
        private readonly Lock _processGate = new();
        private ITranscodeRun? _run;
        private Timer? _sampler;
        private EncoderProcessSample? _sample;
        private ProcessRates? _rates;
        private bool _closed;
        private System.Diagnostics.Stopwatch? _verifySamples;
        private double _continuedFrom = continuedFrom;
        private double _filmPercent = continuedFrom;

        /// <summary>Keeps the run and starts sampling its processes (the first sample at once, a rate one second later).</summary>
        /// <param name="run">The running encode.</param>
        public void Attach(ITranscodeRun run)
        {
            _run = run;
            _sampler = new Timer(_ => Sample(), null, TimeSpan.Zero, SampleEvery);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (_processGate)
            {
                _closed = true;
            }

            _sampler?.Dispose();
        }

        /// <summary>Samples the tool's processes and refreshes the published figures (one sample at a time).</summary>
        private void Sample()
        {
            lock (_processGate)
            {
                if (_closed)
                {
                    return;
                }

                var sample = _run?.SampleProcess();
                _rates = sample is null ? null : ProcessRates.Between(_sample, sample, Environment.ProcessorCount);
                _sample = sample;
                owner.RefreshProcess(id, sample, _rates);
            }
        }

        public void Report(TranscodeProgress value)
        {
            // One report or one sample at a time: a report never publishes figures older than a sample published before it.
            lock (_processGate)
            {
                if (!_closed)
                {
                    ApplyStep(value);
                    PublishProgress(value);
                }
            }
        }

        /// <summary>Ends the film's checklist (before the runner records the film) and returns its rows.</summary>
        /// <param name="outcome">Done, failed or stopped.</param>
        /// <param name="note">The error, or the first reason the encode is not verified.</param>
        /// <returns>The rows as they ended.</returns>
        public IReadOnlyList<EncodeStepRow> Finish(EncodeStepState outcome, string? note)
        {
            lock (_processGate)
            {
                checklist.Finish(outcome, clock.UtcNow, note);
                return checklist.Rows;
            }
        }

        /// <summary>
        /// Moves the checklist by the report's step. The parts thrown away: the film starts again from nothing — its share
        /// for the queue's bar and the kept share go back to 0, and the monitor says why it runs in one piece now.
        /// </summary>
        private void ApplyStep(TranscodeProgress value)
        {
            if (value.Step is not { } step)
            {
                return;
            }

            checklist.Apply(step, value.StepState, clock.UtcNow, value.SkipReason, value.StepNote, value.Parts, value.VideoDiscarded);
            if (value.VideoDiscarded)
            {
                _filmPercent = 0;
                _continuedFrom = 0;
                _onePieceReason = $"the parts could not be used and were discarded — {value.StepNote}";
            }
            else if (step == EncodeStep.VideoAgainInOnePiece && _onePieceReason is null)
            {
                _onePieceReason = "an earlier attempt found that the parts of this film cannot be used";
            }
        }

        private void PublishProgress(TranscodeProgress value)
        {
            var duration = plan.Source.Duration.TotalSeconds;
            double? percent = null;
            TimeSpan? remaining = null;
            var frameRate = plan.Source.Video.FrameRate > 0 ? plan.Source.Video.FrameRate : 24;
            var isEncoding = value.Stage.StartsWith("Encoding", StringComparison.Ordinal) || value.Stage.StartsWith("Analysing", StringComparison.Ordinal);
            if (value.Stage.StartsWith("Verifying", StringComparison.Ordinal))
            {
                // VMAF samples: Pass is the sample being measured (1-based); the clock starts at the first one.
                if (value.Passes > 1 && (value.Pass == 1 || _verifySamples is null))
                {
                    _verifySamples = System.Diagnostics.Stopwatch.StartNew();
                }

                (percent, remaining) = VerifyProgress(value, duration, frameRate, _verifySamples?.Elapsed ?? TimeSpan.Zero);
            }
            else if (value.TotalFrames > 0 && isEncoding)
            {
                // In parts: the share of the film's frames done (finished parts + the current one).
                percent = Math.Clamp(100.0 * value.FramesDone / value.TotalFrames, 0, 100);
                if (value.Fps > 0)
                {
                    remaining = TimeSpan.FromSeconds(Math.Max(0, value.TotalFrames - value.FramesDone) / value.Fps);
                }
            }
            else if (duration > 0 && value.Position > TimeSpan.Zero)
            {
                // Encoding in one piece by the film position; the other stages (reading the source, audio, subtitles, joining,
                // putting together) by how far through the film they are.
                var passPart = Math.Clamp(value.Position.TotalSeconds / duration, 0, 1);
                percent = 100 * ((value.Pass - 1) + passPart) / Math.Max(1, value.Passes);
                if (value.Fps > 0 && isEncoding)
                {
                    var framesLeft = ((1 - passPart) * duration * frameRate) + ((value.Passes - value.Pass) * duration * frameRate);
                    remaining = TimeSpan.FromSeconds(framesLeft / value.Fps);
                }
            }

            // The film for the whole queue's bar: its video while encoding, all of it once the verification starts; never back.
            if (value.Stage.StartsWith("Verifying", StringComparison.Ordinal))
            {
                _filmPercent = 100;
            }
            else if (isEncoding && percent is { } encoded)
            {
                _filmPercent = Math.Max(_filmPercent, encoded);
            }

            var diagnostics = new TranscodeDiagnostics(value.Part, value.Parts, value.FramesDone, value.TotalFrames, value.Quantizer, value.BitrateKbps,
                value.Speed, _sample, _rates?.CpuPercent, _rates?.ReadMegabytesPerSecond, _rates?.WriteMegabytesPerSecond, _elapsed.Elapsed, logPath,
                _onePieceReason, _continuedFrom, value.PartStates);
            var paused = owner.Snapshot.IsPaused;
            owner.Publish(new TranscodeRunnerSnapshot(true, paused, id, title, value.Stage, percent, value.Fps, remaining, value.OutputBytes, diagnostics)
            {
                FilmPercent = _filmPercent,
                Steps = checklist.Rows,
            });
        }
    }
}
