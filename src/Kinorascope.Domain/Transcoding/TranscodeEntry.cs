using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Transcoding;

/// <summary>Measured outcome of a finished encode (kept in the encode history).</summary>
/// <param name="OutputBytes">Size of the output file.</param>
/// <param name="Elapsed">Wall-clock time of the encode (all passes, mux and verification).</param>
/// <param name="AverageFps">Average encode speed of the video.</param>
/// <param name="VmafMean">Mean VMAF over the verification samples, when measured.</param>
/// <param name="VmafMinimum">Lowest per-sample VMAF, when measured.</param>
/// <param name="HdrMode">How the dynamic range was written.</param>
/// <param name="Preset">Preset used (x265).</param>
/// <param name="Command">The FFmpeg command line (for the log and the history).</param>
/// <param name="Checks">Verification results, one line per check (e.g. "duration 2:10:01 = source ✔").</param>
/// <param name="Warnings">Problems the user should look at (the output is kept).</param>
public sealed record TranscodeResult(
    long OutputBytes,
    TimeSpan Elapsed,
    double AverageFps,
    double? VmafMean,
    double? VmafMinimum,
    HdrMode HdrMode,
    X265Preset Preset,
    string Command,
    IReadOnlyList<string> Checks,
    IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// Gets why this output must not replace its original (also among <see cref="Warnings"/>): its pictures do not match the
    /// original's, or that could not be checked. Empty for a usable output and in records written before.
    /// </summary>
    public IReadOnlyList<string> NotVerified { get; init; } = [];
}

/// <summary>
/// One file in the encode queue and, once finished, its permanent record in the encode history. The
/// source is only read (Rule #1); the output path lies in the encode folder.
/// </summary>
public sealed class TranscodeEntry : AggregateRoot<TranscodeEntryId>
{
    private List<string> _notes = [];
    private List<PlannedTrack>? _plannedTracks;

    private TranscodeEntry(
        TranscodeEntryId id,
        MediaItemId? mediaItemId,
        string title,
        string sourcePath,
        long sourceSizeBytes,
        DateTime sourceLastWriteUtc,
        string sourceSummary,
        TranscodeSettings settings,
        string outputPath,
        int position,
        DateTime nowUtc,
        EncodeSourceKind kind)
        : base(id)
    {
        Kind = kind;
        MediaItemId = mediaItemId;
        Title = title;
        SourcePath = sourcePath;
        SourceSizeBytes = sourceSizeBytes;
        SourceLastWriteUtc = sourceLastWriteUtc;
        SourceSummary = sourceSummary;
        Settings = settings;
        OutputPath = outputPath;
        Position = position;
        State = TranscodeState.Queued;
        QueuedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private TranscodeEntry()
    {
        Title = string.Empty;
        SourcePath = string.Empty;
        SourceSummary = string.Empty;
        Settings = TranscodeSettings.Default;
        OutputPath = string.Empty;
    }

    /// <summary>Gets what the source is — a film, or a GoPro clip with its own settings, analysis and learning.</summary>
    public EncodeSourceKind Kind { get; private set; }

    /// <summary>Gets the catalogue item, or <see langword="null"/> for a file outside the libraries.</summary>
    public MediaItemId? MediaItemId { get; private set; }

    /// <summary>Gets the display title (film title and year, or the file name).</summary>
    public string Title { get; private set; }

    /// <summary>Gets the absolute source path (read only).</summary>
    public string SourcePath { get; private set; }

    /// <summary>Gets the source size when it was queued.</summary>
    public long SourceSizeBytes { get; private set; }

    /// <summary>Gets the source's last write time when it was queued (a changed source is probed again before the start).</summary>
    public DateTime SourceLastWriteUtc { get; private set; }

    /// <summary>Gets a one-line description of the source (e.g. <c>1080p H.264 · DTS 5.1 · 5.9 GB</c>).</summary>
    public string SourceSummary { get; private set; }

    /// <summary>Gets the settings.</summary>
    public TranscodeSettings Settings { get; private set; }

    /// <summary>Gets the absolute output path (in the encode folder).</summary>
    public string OutputPath { get; private set; }

    /// <summary>Gets the position in the queue (lower first).</summary>
    public int Position { get; private set; }

    /// <summary>Gets the state.</summary>
    public TranscodeState State { get; private set; }

    /// <summary>Gets when the entry was queued (UTC).</summary>
    public DateTime QueuedAtUtc { get; private set; }

    /// <summary>Gets when the last attempt started (UTC).</summary>
    public DateTime? StartedAtUtc { get; private set; }

    /// <summary>Gets when the entry finished (UTC).</summary>
    public DateTime? FinishedAtUtc { get; private set; }

    /// <summary>Gets when the entry last changed (UTC).</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Gets the number of started attempts.</summary>
    public int Attempts { get; private set; }

    /// <summary>Gets the outcome of a finished encode.</summary>
    public TranscodeResult? Result { get; private set; }

    /// <summary>Gets the error of a failed attempt.</summary>
    public string? Error { get; private set; }

    /// <summary>Gets the path of the encode's log file (in the data folder).</summary>
    public string? LogPath { get; private set; }

    /// <summary>Gets planning notes shown with the entry (HDR fallback, lost Atmos, kept audio track).</summary>
    public IReadOnlyList<string> Notes => _notes;

    /// <summary>Gets the last <em>Analyse &amp; suggest</em> result of this entry, kept until the next analysis.</summary>
    public TranscodeSuggestion? Suggestion { get; private set; }

    /// <summary>
    /// Gets what the last plan does with every track of the source (copied, converted, left out), or <see langword="null"/> for an entry
    /// planned before it was kept.
    /// </summary>
    public IReadOnlyList<PlannedTrack>? PlannedTracks => _plannedTracks;

    /// <summary>Gets how the stored suggestion relates to the current settings.</summary>
    public SuggestionStatus SuggestionStatus => SuggestionPolicy.Status(Settings, Suggestion);

    /// <summary>Gets a value indicating whether the entry is finished (part of the history).</summary>
    public bool IsFinished => State is TranscodeState.Completed or TranscodeState.CompletedWithWarnings or TranscodeState.Failed or TranscodeState.Cancelled;

    /// <summary>Gets a value indicating whether the finished output must not replace its original.</summary>
    public bool IsNotVerified => State == TranscodeState.CompletedWithWarnings && Result is { NotVerified.Count: > 0 };

    /// <summary>Gets a value indicating whether the user can queue the entry again: it failed, was cancelled or did not pass the check.</summary>
    public bool CanEncodeAgain => State is TranscodeState.Failed or TranscodeState.Cancelled || IsNotVerified;

    /// <summary>Queues a file.</summary>
    /// <param name="mediaItemId">Catalogue item, or <see langword="null"/> for a file outside the libraries.</param>
    /// <param name="title">Display title.</param>
    /// <param name="sourcePath">Absolute source path.</param>
    /// <param name="sourceSizeBytes">Source size.</param>
    /// <param name="sourceLastWriteUtc">Source last write time.</param>
    /// <param name="sourceSummary">One-line source description.</param>
    /// <param name="settings">Settings (validated).</param>
    /// <param name="outputPath">Absolute output path.</param>
    /// <param name="notes">Planning notes.</param>
    /// <param name="position">Queue position.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <param name="kind">What the source is.</param>
    /// <returns>The entry, or why the settings are not valid.</returns>
    public static Result<TranscodeEntry> Queue(
        MediaItemId? mediaItemId,
        string title,
        string sourcePath,
        long sourceSizeBytes,
        DateTime sourceLastWriteUtc,
        string sourceSummary,
        TranscodeSettings settings,
        string outputPath,
        IEnumerable<string> notes,
        int position,
        DateTime nowUtc,
        EncodeSourceKind kind = EncodeSourceKind.Film)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Guard.NotBlank(sourcePath, nameof(sourcePath));
        Guard.NotBlank(outputPath, nameof(outputPath));
        var validation = settings.Validate();
        if (validation.IsFailure)
        {
            return Common.Result.Failure<TranscodeEntry>(validation.Error!);
        }

        var entry = new TranscodeEntry(TranscodeEntryId.New(), mediaItemId, string.IsNullOrWhiteSpace(title) ? Path.GetFileName(sourcePath) : title.Trim(),
            sourcePath, sourceSizeBytes, sourceLastWriteUtc, sourceSummary ?? string.Empty, settings, outputPath, position, nowUtc, kind);
        entry._notes = notes?.ToList() ?? [];
        return Common.Result.Success(entry);
    }

    /// <summary>Replaces the settings of a waiting entry.</summary>
    /// <param name="settings">New settings.</param>
    /// <param name="outputPath">Output path for the new settings.</param>
    /// <param name="notes">New planning notes.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns>Success, or why it is not allowed.</returns>
    public Result ChangeSettings(TranscodeSettings settings, string outputPath, IEnumerable<string> notes, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (State != TranscodeState.Queued)
        {
            return Common.Result.Failure(new Error("Transcode.NotWaiting", "Only a waiting entry can be changed."));
        }

        var validation = settings.Validate();
        if (validation.IsFailure)
        {
            return validation;
        }

        Settings = settings;
        OutputPath = outputPath;
        _notes = notes?.ToList() ?? [];
        UpdatedAtUtc = nowUtc;
        return Common.Result.Success();
    }

    /// <summary>
    /// Keeps what the plan of the current settings does with every track of the source — after queuing and after every change of the
    /// settings (the queue row tells it), or once for an entry planned before it was kept.
    /// </summary>
    /// <param name="tracks">The plan's tracks.</param>
    /// <returns>Success, or why it is not allowed (the entry is no longer waiting).</returns>
    public Result RecordPlannedTracks(TrackPlanResult tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (State != TranscodeState.Queued)
        {
            return Common.Result.Failure(new Error("Transcode.NotWaiting", "Only a waiting entry is planned."));
        }

        _plannedTracks = [.. tracks.Tracks.Select(PlannedTrack.Of)];
        return Common.Result.Success();
    }

    /// <summary>Stores the result of <em>Analyse &amp; suggest</em> (it changes nothing until the user accepts it).</summary>
    /// <param name="suggestion">The suggestion.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns>Success, or why it is not allowed (the entry is no longer waiting).</returns>
    public Result RecordSuggestion(TranscodeSuggestion suggestion, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        if (State != TranscodeState.Queued)
        {
            return Common.Result.Failure(new Error("Transcode.NotWaiting", "The entry is no longer waiting — its encode started."));
        }

        Suggestion = suggestion;
        UpdatedAtUtc = nowUtc;
        return Common.Result.Success();
    }

    /// <summary>
    /// Records that the user put another measured point of the analysis into the settings (the smallest at the target, "Use this
    /// CRF") — the suggestion then counts as accepted with it.
    /// </summary>
    /// <param name="point">The point (it must be one the analysis measured).</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns>Success, or why it is not allowed.</returns>
    public Result ChooseSuggestionPoint(SuggestPoint point, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (State != TranscodeState.Queued)
        {
            return Common.Result.Failure(new Error("Transcode.NotWaiting", "The entry is no longer waiting — its encode started."));
        }

        if (Suggestion?.Point(point.Encoder, point.Crf) is null)
        {
            return Common.Result.Failure(new Error("Transcode.PointNotMeasured", "The analysis did not measure this CRF."));
        }

        Suggestion = Suggestion with { Chosen = point };
        UpdatedAtUtc = nowUtc;
        return Common.Result.Success();
    }

    /// <summary>Moves the entry in the queue.</summary>
    /// <param name="position">New position.</param>
    /// <param name="nowUtc">Current time.</param>
    public void MoveTo(int position, DateTime nowUtc)
    {
        Position = position;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Starts an attempt.</summary>
    /// <param name="logPath">Log file of this attempt.</param>
    /// <param name="nowUtc">Current time.</param>
    public void Start(string logPath, DateTime nowUtc)
    {
        EnsureState(nameof(Start), TranscodeState.Queued);
        State = TranscodeState.Running;
        Attempts++;
        StartedAtUtc = nowUtc;
        FinishedAtUtc = null;
        Error = null;
        Result = null;
        LogPath = logPath;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Marks the running encode as paused (the process is suspended).</summary>
    /// <param name="nowUtc">Current time.</param>
    public void Pause(DateTime nowUtc)
    {
        EnsureState(nameof(Pause), TranscodeState.Running);
        State = TranscodeState.Paused;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Marks a paused encode as running again.</summary>
    /// <param name="nowUtc">Current time.</param>
    public void Resume(DateTime nowUtc)
    {
        EnsureState(nameof(Resume), TranscodeState.Paused);
        State = TranscodeState.Running;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Records a finished encode; warnings make it <see cref="TranscodeState.CompletedWithWarnings"/>.</summary>
    /// <param name="result">The measured outcome.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <param name="outputPath">The output's path when it was renamed after the check, otherwise <see langword="null"/>.</param>
    public void Complete(TranscodeResult result, DateTime nowUtc, string? outputPath = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        EnsureState(nameof(Complete), TranscodeState.Running, TranscodeState.Paused);
        Result = result;
        State = result.Warnings.Count == 0 && result.NotVerified.Count == 0 ? TranscodeState.Completed : TranscodeState.CompletedWithWarnings;
        OutputPath = outputPath ?? OutputPath;
        FinishedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Records a failed attempt.</summary>
    /// <param name="error">What went wrong.</param>
    /// <param name="nowUtc">Current time.</param>
    public void Fail(string error, DateTime nowUtc)
    {
        EnsureState(nameof(Fail), TranscodeState.Queued, TranscodeState.Running, TranscodeState.Paused);
        State = TranscodeState.Failed;
        Error = error is { Length: > 2000 } ? error[..2000] : error;
        FinishedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Cancels a waiting, running or paused entry.</summary>
    /// <param name="nowUtc">Current time.</param>
    public void Cancel(DateTime nowUtc)
    {
        EnsureState(nameof(Cancel), TranscodeState.Queued, TranscodeState.Running, TranscodeState.Paused);
        State = TranscodeState.Cancelled;
        FinishedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>
    /// Puts a failed or cancelled entry, one that did not pass the check — or one interrupted by a shutdown — back into the queue. The file
    /// that did not pass stays as it is, under its marked name; the next attempt writes the plain name.
    /// </summary>
    /// <param name="position">Queue position.</param>
    /// <param name="nowUtc">Current time.</param>
    public void Requeue(int position, DateTime nowUtc)
    {
        if (IsNotVerified)
        {
            OutputPath = OutputNamingPolicy.WithoutNotVerified(OutputPath);
            Result = null;
        }
        else
        {
            EnsureState(nameof(Requeue), TranscodeState.Failed, TranscodeState.Cancelled, TranscodeState.Running, TranscodeState.Paused);
        }

        State = TranscodeState.Queued;
        Position = position;
        FinishedAtUtc = null;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>
    /// The user checked an output that did not pass the check and keeps it: its file has its plain name again and it is no longer
    /// marked; why it did not pass stays among its warnings and checks.
    /// </summary>
    /// <param name="outputPath">The file's path without the mark (renamed by the adapter).</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns>Success, or why it is not allowed.</returns>
    public Result KeepNotVerified(string outputPath, DateTime nowUtc)
    {
        Guard.NotBlank(outputPath, nameof(outputPath));
        if (!IsNotVerified)
        {
            return Common.Result.Failure(new Error("Transcode.NotNotVerified", "Only an encode that did not pass the check can be kept this way."));
        }

        var result = Result!;
        Result = result with
        {
            Checks = [.. result.Checks, "Kept by you although it did not pass the check: " + string.Join("; ", result.NotVerified)],
            NotVerified = [],
        };
        OutputPath = outputPath;
        UpdatedAtUtc = nowUtc;
        return Common.Result.Success();
    }

    /// <summary>
    /// Queues an output that did not pass the check again, its video in one piece this time (<see cref="TranscodeSettings.InOnePiece"/>):
    /// for joined parts that did not pass, cutting the film again would end the same way. The marked file stays as it is.
    /// </summary>
    /// <param name="position">Queue position.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns>Success, or why it is not allowed.</returns>
    public Result EncodeAgainInOnePiece(int position, DateTime nowUtc)
    {
        if (!IsNotVerified)
        {
            return Common.Result.Failure(new Error("Transcode.NotNotVerified", "Only an encode that did not pass the check can be encoded again in one piece."));
        }

        Settings = Settings with { InOnePiece = true };
        Requeue(position, nowUtc);
        return Common.Result.Success();
    }

    private void EnsureState(string operation, params TranscodeState[] allowed)
    {
        if (!allowed.Contains(State))
        {
            throw new DomainException($"{operation} is not allowed in state {State} (entry {Id}).");
        }
    }
}
