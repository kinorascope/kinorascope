using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// The encode monitor: the live numbers of the
/// running encode (progress, part, speed, time, bitrate and quantizer, x265's frame statistics, CPU / memory / disk of the tool
/// process, priority and QoS) and its log, followed live. Read only; nothing here changes the encode.
/// </summary>
public sealed partial class EncodeMonitorViewModel : ObservableObject, IDisposable
{
    private const int MaxLines = 4000;
    private readonly TranscodeQueueRunner _queue;
    private readonly DialogService _dialogs;
    private readonly System.Windows.Threading.DispatcherTimer _timer;
    private readonly List<string> _lines = [];
    private readonly List<string> _commands = [];
    private readonly X265Statistics _x265 = new();
    private string? _logPath;
    private long _position;
    private string _partial = string.Empty;
    private bool _trimmed;

    /// <summary>Initializes a new instance of the <see cref="EncodeMonitorViewModel"/> class.</summary>
    /// <param name="queue">The encode queue runner.</param>
    /// <param name="dialogs">Dialogs (open the log file).</param>
    /// <param name="logPath">Log to show when no encode runs (e.g. the selected entry's), or <see langword="null"/>.</param>
    /// <param name="title">Title to show when no encode runs.</param>
    public EncodeMonitorViewModel(TranscodeQueueRunner queue, DialogService dialogs, string? logPath, string? title)
    {
        _queue = queue;
        _dialogs = dialogs;
        _logPath = logPath;
        Header = title ?? Strings.Monitor_Title;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    /// <summary>Raised after new log lines were added (the view scrolls to the end when following).</summary>
    public event EventHandler? LogAppended;

    /// <summary>Gets the window title.</summary>
    public string Title => Strings.Monitor_Title;

    /// <summary>Gets or sets the film.</summary>
    [ObservableProperty]
    public partial string Header { get; set; }

    /// <summary>Gets or sets a value indicating whether an encode runs.</summary>
    [ObservableProperty]
    public partial bool IsEncoding { get; set; }

    /// <summary>Gets or sets the progress of the current step (0–100).</summary>
    [ObservableProperty]
    public partial double Percent { get; set; }

    /// <summary>Gets or sets a value indicating whether the whole queue's bar shows (more than one film in the run).</summary>
    [ObservableProperty]
    public partial bool HasQueueBar { get; set; }

    /// <summary>Gets or sets the whole queue's progress (0–100).</summary>
    [ObservableProperty]
    public partial double QueuePercent { get; set; }

    /// <summary>Gets or sets the whole queue's bar text (<c>film 2 of 5 · 31.0 % of the queue</c>).</summary>
    [ObservableProperty]
    public partial string QueueBarText { get; set; } = string.Empty;

    /// <summary>Gets or sets the film's parts for its bar by parts, or an empty list when it is not encoding in parts.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PartProgress> FilmParts { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether the film's bar is drawn by parts.</summary>
    [ObservableProperty]
    public partial bool HasFilmParts { get; set; }

    /// <summary>Gets or sets the film's bar text.</summary>
    [ObservableProperty]
    public partial string FilmBarText { get; set; } = string.Empty;

    /// <summary>Gets the bars of the parts running now (one per part; several when parts run at once).</summary>
    public System.Collections.ObjectModel.ObservableCollection<EncodePartRow> PartRows { get; } = [];

    /// <summary>Gets or sets the step.</summary>
    [ObservableProperty]
    public partial string StageText { get; set; } = string.Empty;

    /// <summary>Gets or sets the whole queue's line (film n of m, start, running time, time left) or the last queue's summary.</summary>
    [ObservableProperty]
    public partial string QueueText { get; set; } = string.Empty;

    /// <summary>Gets or sets the progress line.</summary>
    [ObservableProperty]
    public partial string ProgressText { get; set; } = string.Empty;

    /// <summary>Gets or sets the parts line.</summary>
    [ObservableProperty]
    public partial string PartsText { get; set; } = string.Empty;

    /// <summary>Gets or sets the speed line.</summary>
    [ObservableProperty]
    public partial string SpeedText { get; set; } = string.Empty;

    /// <summary>Gets or sets the time of the whole queue (started, running, left, done at).</summary>
    [ObservableProperty]
    public partial string QueueTimeText { get; set; } = string.Empty;

    /// <summary>Gets or sets the time of this film (started, running, left).</summary>
    [ObservableProperty]
    public partial string FilmTimeText { get; set; } = string.Empty;

    /// <summary>Gets or sets the times of the films encoded in this queue and their average.</summary>
    [ObservableProperty]
    public partial string PerFilmTimeText { get; set; } = string.Empty;

    /// <summary>Gets or sets the output line.</summary>
    [ObservableProperty]
    public partial string OutputText { get; set; } = string.Empty;

    /// <summary>Gets or sets x265's frame statistics so far.</summary>
    [ObservableProperty]
    public partial string X265Text { get; set; } = Strings.Monitor_X265None;

    /// <summary>Gets or sets the process line.</summary>
    [ObservableProperty]
    public partial string ProcessText { get; set; } = string.Empty;

    /// <summary>Gets or sets the disk line.</summary>
    [ObservableProperty]
    public partial string DiskText { get; set; } = string.Empty;

    /// <summary>Gets or sets the scheduling line.</summary>
    [ObservableProperty]
    public partial string SchedulingText { get; set; } = string.Empty;

    /// <summary>Gets or sets the log file path.</summary>
    [ObservableProperty]
    public partial string LogPathText { get; set; } = string.Empty;

    /// <summary>Gets or sets the visible log (the last lines).</summary>
    [ObservableProperty]
    public partial string LogText { get; set; } = string.Empty;

    /// <summary>Gets or sets the command lines that ran.</summary>
    [ObservableProperty]
    public partial string CommandsText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the log view follows new lines.</summary>
    [ObservableProperty]
    public partial bool Follow { get; set; } = true;

    /// <summary>Gets or sets the checklist's title (this film, or the last film once the queue is idle).</summary>
    [ObservableProperty]
    public partial string StepsHeader { get; set; } = Strings.Monitor_StepsTitle;

    /// <summary>Gets or sets the film's checklist: every step in order with where it is.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<EncodeStepLine> StepLines { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether a checklist is shown.</summary>
    [ObservableProperty]
    public partial bool HasSteps { get; set; }

    /// <inheritdoc />
    public void Dispose() => _timer.Stop();

    /// <summary>Reads one block of the progress / log once (also used by tests and the first paint).</summary>
    public void Refresh()
    {
        var snapshot = _queue.Snapshot;
        IsEncoding = snapshot.IsEncoding;
        if (snapshot.IsEncoding)
        {
            ApplySnapshot(snapshot);
        }
        else
        {
            StageText = Strings.Monitor_Idle;
            HasQueueBar = false;
            HasFilmParts = false;
            PartRows.Clear();
        }

        QueueText = DescribeQueue(snapshot, _queue.LastRun, DateTime.UtcNow);
        ApplySteps(snapshot, _queue.LastFilm, DateTime.UtcNow);
        ReadLog(snapshot.Diagnostics?.LogPath ?? _logPath);
        // In one piece x265 writes its statistics only when the video is finished (in parts: after each part).
        if (X265Text == Strings.Monitor_X265None && snapshot.IsEncoding &&
            snapshot.Steps.Any(row => row.Step is EncodeStep.VideoInOnePiece or EncodeStep.VideoAgainInOnePiece or EncodeStep.VideoPass1 or EncodeStep.VideoPass2))
        {
            X265Text = Strings.Monitor_X265NoneOnePiece;
        }
    }

    /// <summary>
    /// Describes a film's checklist: one line per step in order — the verification's checks under a <em>Verification</em>
    /// line of their own — with a mark (✓ done or kept, ▶ running, ○ waiting, – skipped, ✗ discarded or failed, ■ stopped), the
    /// step's name and what is known of it: its time, the running step's share and time left, why it was skipped, discarded or failed.
    /// </summary>
    /// <param name="rows">The steps.</param>
    /// <param name="percent">The running step's share (0–100), when known.</param>
    /// <param name="remaining">The running step's time left, when known.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The lines.</returns>
    internal static IReadOnlyList<EncodeStepLine> DescribeSteps(IReadOnlyList<EncodeStepRow> rows, double? percent, TimeSpan? remaining, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var culture = CultureInfo.CurrentCulture;
        var lines = new List<EncodeStepLine>(rows.Count + 1);
        var checks = rows.Where(row => IsCheck(row.Step)).ToList();
        foreach (var row in rows)
        {
            if (IsCheck(row.Step) && row == checks[0])
            {
                lines.Add(VerificationLine(checks));
            }

            // A reason (skipped, kept from an earlier attempt) is a sentence: it gets its own line under the name, never cut off beside it.
            lines.Add(new EncodeStepLine(row.State, Mark(row.State), Name(row), Detail(row), row.Note, IsCheck(row.Step),
                row.State is EncodeStepState.Skipped or EncodeStepState.Kept));
        }

        return lines;

        string Detail(EncodeStepRow row) => row.State switch
        {
            EncodeStepState.Running => percent is { } share
                ? remaining is { } left
                    ? string.Format(culture, Strings.StepState_RunningShareLeft, share, Format.Duration(left))
                    : string.Format(culture, Strings.StepState_RunningShare, share)
                : string.Format(culture, Strings.StepState_RunningFor, Format.Duration(nowUtc - (row.StartedUtc ?? nowUtc))),
            EncodeStepState.Done => row.Took is { } took ? Format.Duration(took) : string.Empty,
            EncodeStepState.Kept => Strings.StepState_Kept,
            EncodeStepState.Skipped => SkipText(row),
            EncodeStepState.Discarded => string.Format(culture, Strings.StepState_Discarded, Format.Duration(row.Took ?? TimeSpan.Zero)),
            EncodeStepState.Failed => row.Took is { } failedAfter ? string.Format(culture, Strings.StepState_FailedAfter, Format.Duration(failedAfter)) : Strings.StepState_Failed,
            EncodeStepState.Stopped => string.Format(culture, Strings.StepState_Stopped, Format.Duration(row.Took ?? TimeSpan.Zero)),
            _ => string.Empty,
        };

        EncodeStepLine VerificationLine(List<EncodeStepRow> parts)
        {
            // The verification as one line: failed when a check failed, running while one runs, done when every check ended.
            var state = parts.Any(part => part.State == EncodeStepState.Failed) ? EncodeStepState.Failed
                : parts.Any(part => part.State == EncodeStepState.Running) ? EncodeStepState.Running
                : parts.Any(part => part.State == EncodeStepState.Stopped) ? EncodeStepState.Stopped
                : parts.All(part => part.State is EncodeStepState.Done or EncodeStepState.Kept or EncodeStepState.Skipped) && parts.Any(part => part.State == EncodeStepState.Done) ? EncodeStepState.Done
                : EncodeStepState.Waiting;
            var took = parts.Where(part => part.Took is not null).Aggregate(TimeSpan.Zero, (sum, part) => sum + part.Took!.Value);
            var detail = state == EncodeStepState.Done && took > TimeSpan.Zero ? Format.Duration(took) : string.Empty;
            return new EncodeStepLine(state, Mark(state), Strings.Step_Verify, detail, null, false);
        }
    }

    /// <summary>Returns whether a step is one of the verification's checks.</summary>
    private static bool IsCheck(EncodeStep step) => step >= EncodeStep.VerifyStreams;

    private static string Mark(EncodeStepState state) => state switch
    {
        EncodeStepState.Done or EncodeStepState.Kept => "✓",
        EncodeStepState.Running => "▶",
        EncodeStepState.Skipped => "–",
        EncodeStepState.Discarded or EncodeStepState.Failed => "✗",
        EncodeStepState.Stopped => "■",
        _ => "○",
    };

    private static string Name(EncodeStepRow row)
    {
        var culture = CultureInfo.CurrentCulture;
        return row.Step switch
        {
            EncodeStep.Prepare => Strings.Step_Prepare,
            EncodeStep.ReadHdr10Plus => Strings.Step_ReadHdr10Plus,
            EncodeStep.ReadDolbyVision => Strings.Step_ReadDolbyVision,
            EncodeStep.ReadSource => Strings.Step_ReadSource,
            EncodeStep.Audio => row.Count > 0 ? string.Format(culture, Strings.Step_AudioCount, row.Count) : Strings.Step_Audio,
            EncodeStep.Subtitles => row.Count > 0 ? string.Format(culture, Strings.Step_SubtitlesCount, row.Count) : Strings.Step_Subtitles,
            EncodeStep.GoProTelemetry => Strings.Step_GoProTelemetry,
            EncodeStep.VideoInParts => row.Count > 0 ? string.Format(culture, Strings.Step_VideoInPartsCount, row.Count) : Strings.Step_VideoInParts,
            EncodeStep.VideoInOnePiece => Strings.Step_VideoInOnePiece,
            EncodeStep.VideoPass1 => Strings.Step_VideoPass1,
            EncodeStep.VideoPass2 => Strings.Step_VideoPass2,
            EncodeStep.VideoCopy => Strings.Step_VideoCopy,
            EncodeStep.JoinParts => Strings.Step_JoinParts,
            EncodeStep.VideoAgainInOnePiece => Strings.Step_VideoAgainInOnePiece,
            EncodeStep.AddDolbyVision => Strings.Step_AddDolbyVision,
            EncodeStep.PutTogether => Strings.Step_PutTogether,
            EncodeStep.VerifyStreams => Strings.Step_VerifyStreams,
            EncodeStep.VerifyAudio => Strings.Step_VerifyAudio,
            EncodeStep.VerifyDecode => Strings.Step_VerifyDecode,
            EncodeStep.VerifyPictures => Strings.Step_VerifyPictures,
            EncodeStep.VerifyVmaf => Strings.Step_VerifyVmaf,
            EncodeStep.VerifyCopiedPicture => Strings.Step_VerifyCopiedPicture,
            _ => row.Step.ToString(),
        };
    }

    private static string SkipText(EncodeStepRow row) => row.Skip switch
    {
        EncodeSkipReason.NotNeeded => row.Step switch
        {
            EncodeStep.ReadHdr10Plus => Strings.StepSkip_NoHdr10Plus,
            EncodeStep.ReadDolbyVision or EncodeStep.AddDolbyVision => Strings.StepSkip_NoDolbyVision,
            _ => Strings.StepSkip_NotNeeded,
        },
        EncodeSkipReason.NoTrack => row.Step == EncodeStep.Subtitles ? Strings.StepSkip_NoSubtitles : Strings.StepSkip_NoAudio,
        EncodeSkipReason.OnePiece => Strings.StepSkip_OnePiece,
        EncodeSkipReason.NotForHdr => Strings.StepSkip_NotForHdr,
        EncodeSkipReason.TurnedOff => Strings.StepSkip_TurnedOff,
        EncodeSkipReason.PicturesDiffer => Strings.StepSkip_PicturesDiffer,
        EncodeSkipReason.CopiedVideo => Strings.StepSkip_CopiedVideo,
        EncodeSkipReason.GoProClip => Strings.StepSkip_GoProClip,
        _ => Strings.StepSkip_None,
    };

    /// <summary>Shows the running film's checklist, or the last film's once the queue is idle.</summary>
    private void ApplySteps(TranscodeRunnerSnapshot snapshot, EncodeFilmSteps? lastFilm, DateTime nowUtc)
    {
        IReadOnlyList<EncodeStepLine> lines;
        if (snapshot.IsEncoding && snapshot.Steps.Count > 0)
        {
            StepsHeader = Strings.Monitor_StepsTitle;
            lines = DescribeSteps(snapshot.Steps, snapshot.Percent, snapshot.Remaining, nowUtc);
        }
        else if (!snapshot.IsEncoding && lastFilm is { Steps.Count: > 0 })
        {
            StepsHeader = string.Format(CultureInfo.CurrentCulture, Strings.Monitor_StepsLast, lastFilm.Title);
            lines = DescribeSteps(lastFilm.Steps, null, null, nowUtc);
        }
        else
        {
            StepsHeader = Strings.Monitor_StepsTitle;
            lines = [];
        }

        HasSteps = lines.Count > 0;
        if (!lines.SequenceEqual(StepLines))
        {
            StepLines = lines;
        }
    }

    /// <summary>
    /// Describes the whole queue: while it runs, the film's place, when the queue started, how long it
    /// runs and the time left for all of it; afterwards, the last queue's start, end, length and outcome.
    /// </summary>
    /// <param name="snapshot">The runner's snapshot.</param>
    /// <param name="lastRun">The last finished run of this session, or <see langword="null"/>.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The line, or an empty string before the first queue.</returns>
    internal static string DescribeQueue(TranscodeRunnerSnapshot snapshot, TranscodeQueueRun? lastRun, DateTime nowUtc)
    {
        var text = new StringBuilder();
        if (snapshot.Run is { } run)
        {
            text.Append(snapshot.Place is { } place
                ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_QueueFilm, place.Film, place.Films)
                : string.Format(CultureInfo.CurrentCulture, Strings.Monitor_QueueStarted, When(run.StartedUtc, nowUtc), Format.Duration(nowUtc - run.StartedUtc)));
            AppendOutcome(text, run);
        }
        else if (lastRun is { EndedUtc: { } ended })
        {
            text.Append(string.Format(CultureInfo.CurrentCulture, Strings.Monitor_QueueLast, When(lastRun.StartedUtc, nowUtc), When(ended, nowUtc), Format.Duration(ended - lastRun.StartedUtc)));
            AppendOutcome(text, lastRun);
            if (lastRun.Waiting > 0)
            {
                text.Append(string.Format(CultureInfo.CurrentCulture, Strings.Monitor_QueueStillQueued, lastRun.Waiting));
            }
        }

        return text.ToString();

        static void AppendOutcome(StringBuilder text, TranscodeQueueRun run)
        {
            if (run.Finished == 0)
            {
                return;
            }

            text.Append(string.Format(CultureInfo.CurrentCulture, Strings.Monitor_QueueEncoded, run.Encoded));
            if (run.Failed > 0)
            {
                text.Append(string.Format(CultureInfo.CurrentCulture, Strings.Monitor_QueueFailed, run.Failed));
            }
        }
    }

    /// <summary>
    /// Describes the times of the running queue (the elapsed time, how long the whole process takes and how long per film):
    /// the queue (start, running, time left, when it is done), this film (start, running, time left) and the films encoded
    /// in this queue (each one's time and the average).
    /// </summary>
    /// <param name="snapshot">The runner's snapshot.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The three lines (empty while no queue runs).</returns>
    internal static (string Queue, string Film, string PerFilm) DescribeTimes(TranscodeRunnerSnapshot snapshot, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Run is not { } run)
        {
            return (string.Empty, string.Empty, string.Empty);
        }

        var culture = CultureInfo.CurrentCulture;
        var queue = string.Format(culture, Strings.Monitor_TimeStarted, When(run.StartedUtc, nowUtc), Format.Duration(nowUtc - run.StartedUtc));
        if (snapshot.QueueRemaining is { } left)
        {
            queue += string.Format(culture, Strings.Monitor_TimeLeftDone, Format.Duration(left), When(nowUtc + left, nowUtc));
            if (run.WaitingWithoutEstimate > 0)
            {
                queue += string.Format(culture, Strings.Monitor_QueueNoEstimate, run.WaitingWithoutEstimate);
            }
        }

        var film = run.FilmStartedUtc is { } started
            ? string.Format(culture, Strings.Monitor_TimeStarted, When(started, nowUtc), Format.Duration(nowUtc - started)) +
              (snapshot.Remaining is { } filmLeft ? string.Format(culture, Strings.Monitor_TimeLeft, Format.Duration(filmLeft)) : string.Empty)
            : string.Empty;
        var perFilm = run.AverageFilmTime is { } average
            ? string.Format(culture, Strings.Monitor_TimePerFilmValue, run.FilmTimes.Count, string.Join(", ", run.FilmTimes.Select(Format.Duration)), Format.Duration(average))
            : Strings.Monitor_TimePerFilmNone;
        return (queue, film, perFilm);
    }

    /// <summary>Formats a moment as the local time, with the date when it is not today.</summary>
    /// <param name="utc">The moment (UTC).</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The text.</returns>
    internal static string When(DateTime utc, DateTime nowUtc)
    {
        // A queue runs for many hours: the day is always named — today, tomorrow, yesterday, otherwise the date.
        var local = utc.ToLocalTime();
        var days = (local.Date - nowUtc.ToLocalTime().Date).Days;
        var time = local.ToString("t", CultureInfo.CurrentCulture);
        return days switch
        {
            0 => string.Format(CultureInfo.CurrentCulture, Strings.Monitor_Today, time),
            1 => string.Format(CultureInfo.CurrentCulture, Strings.Monitor_Tomorrow, time),
            -1 => string.Format(CultureInfo.CurrentCulture, Strings.Monitor_Yesterday, time),
            _ => local.ToString("g", CultureInfo.CurrentCulture),
        };
    }

    [RelayCommand]
    private void OpenLog()
    {
        if (_logPath is { } path)
        {
            _dialogs.OpenLogFile(path);
        }
    }

    [RelayCommand]
    private void CopyLog() => DialogService.CopyToClipboard(LogText);

    private void ApplySnapshot(TranscodeRunnerSnapshot snapshot)
    {
        var d = snapshot.Diagnostics;
        Header = snapshot.CurrentTitle ?? Header;
        Percent = snapshot.Percent ?? 0;
        StageText = snapshot.Stage + (snapshot.IsPaused ? " · " + Strings.Encode_PausedLabel : string.Empty);
        ApplyBars(snapshot);
        if (d is null)
        {
            return;
        }

        ProgressText = d.TotalFrames > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_ProgressValue, snapshot.Percent ?? 0, d.FramesDone, d.TotalFrames)
              + (d.ContinuedFromPercent > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_ProgressKept, d.ContinuedFromPercent) : string.Empty)
            : string.Format(CultureInfo.CurrentCulture, "{0:0.0} %", snapshot.Percent ?? 0);
        PartsText = d.OnePieceReason is { } reason
            ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_OnePieceValue, reason)
            : d.Parts > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_PartsValue, EncodeProgressText.Parts(d)) : string.Empty;
        SpeedText = snapshot.Fps > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_SpeedValue, snapshot.Fps, d.Speed ?? 0) : "–";
        (QueueTimeText, FilmTimeText, PerFilmTimeText) = DescribeTimes(snapshot, DateTime.UtcNow);
        OutputText = d.BitrateKbps is { } kbps && d.Quantizer is { } quantizer
            ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_OutputValue, snapshot.OutputBytes / 1e9, kbps, quantizer)
            : string.Format(CultureInfo.CurrentCulture, Strings.Monitor_OutputBytes, snapshot.OutputBytes / 1e9);

        (ProcessText, DiskText, SchedulingText) = DescribeProcess(d);
    }

    /// <summary>
    /// Describes the tool's processes — sampled once a second by the runner: CPU and disk are the rates since the previous
    /// sample, <em>measuring…</em> in the first second of new processes, never a figure of an earlier step; without a running tool
    /// (the verification's tools are not followed) every line says so.
    /// </summary>
    /// <param name="diagnostics">The snapshot's diagnostics.</param>
    /// <returns>The process, disk and scheduling lines.</returns>
    internal static (string Process, string Disk, string Scheduling) DescribeProcess(TranscodeDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (diagnostics.Process is not { } process)
        {
            return (Strings.Monitor_ProcessNone, Strings.Monitor_NotMeasured, Strings.Monitor_NotMeasured);
        }

        var culture = CultureInfo.CurrentCulture;
        var cpu = diagnostics.CpuPercent is { } percent ? string.Format(culture, Strings.Monitor_CpuValue, percent) : Strings.Monitor_Measuring;
        var text = process.Count > 1
            ? string.Format(culture, Strings.Monitor_ProcessesValue, process.Count, process.Name, string.Join(", ", process.ProcessIds), cpu, process.WorkingSetBytes / 1e9, process.Threads)
            : string.Format(culture, Strings.Monitor_ProcessValue, process.Name, process.ProcessId, cpu, process.WorkingSetBytes / 1e9, process.Threads);
        var disk = diagnostics is { ReadMegabytesPerSecond: { } read, WriteMegabytesPerSecond: { } write }
            ? string.Format(culture, Strings.Monitor_DiskValue, read, write)
            : Strings.Monitor_Measuring;
        var qos = process.IsSuspended ? Strings.Monitor_Suspended : process.HighQos ? Strings.Monitor_HighQos : Strings.Monitor_NoHighQos;
        var scheduling = string.Format(culture, Strings.Monitor_SchedulingValue, process.Priority, qos, process.Processors, Environment.ProcessorCount);
        return (text, disk, scheduling);
    }

    /// <summary>
    /// Describes the film's bar: by parts while the video is encoded in parts (share of the video and
    /// parts done), otherwise the current step and its share.
    /// </summary>
    /// <param name="snapshot">The runner's snapshot.</param>
    /// <returns>The text.</returns>
    internal static string DescribeFilm(TranscodeRunnerSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var parts = snapshot.Diagnostics?.PartStates ?? [];
        return parts.Count > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_FilmPartsValue, snapshot.Percent ?? 0, parts.Count(part => part.State == PartRunState.Finished), parts.Count)
            : string.Format(CultureInfo.CurrentCulture, Strings.Monitor_FilmStepValue, snapshot.Stage, snapshot.Percent ?? 0);
    }

    /// <summary>Describes one running part's bar.</summary>
    /// <param name="part">The part.</param>
    /// <returns>The text (<c>34.1 % · 2,450 of 7,193 frames · 8.1 fps</c>).</returns>
    internal static string DescribePart(PartProgress part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return string.Format(CultureInfo.CurrentCulture, Strings.Monitor_PartBarValue, 100 * part.Share, part.FramesDone, part.Frames, part.Fps);
    }

    private void ApplyBars(TranscodeRunnerSnapshot snapshot)
    {
        // 1. The whole queue — only with more than one film in the run.
        HasQueueBar = snapshot.Place is { Films: > 1 };
        if (snapshot.Place is { } place && snapshot.QueuePercent is { } queue)
        {
            QueuePercent = queue;
            QueueBarText = string.Format(CultureInfo.CurrentCulture, Strings.Monitor_QueueBarValue, place.Film, place.Films, queue);
        }

        // 2. The film — by parts while its video is encoded in parts; 3. a bar per running part.
        var parts = snapshot.Diagnostics?.PartStates ?? [];
        FilmParts = parts;
        HasFilmParts = parts.Count > 0;
        FilmBarText = DescribeFilm(snapshot);
        var running = parts.Where(part => part.State == PartRunState.Running).ToList();
        for (var i = PartRows.Count - 1; i >= 0; i--)
        {
            if (running.All(part => part.Number != PartRows[i].Number))
            {
                PartRows.RemoveAt(i);
            }
        }

        foreach (var part in running)
        {
            var row = PartRows.FirstOrDefault(existing => existing.Number == part.Number);
            if (row is null)
            {
                row = new EncodePartRow(part.Number);
                var at = PartRows.TakeWhile(existing => existing.Number < part.Number).Count();
                PartRows.Insert(at, row);
            }

            row.Percent = 100 * part.Share;
            row.Text = DescribePart(part);
        }
    }

    private void ReadLog(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        if (!string.Equals(path, _logPath, StringComparison.OrdinalIgnoreCase) || _position == 0 && _lines.Count == 0)
        {
            if (!string.Equals(path, _logPath, StringComparison.OrdinalIgnoreCase))
            {
                _lines.Clear();
                _commands.Clear();
                _x265.Clear();
                _position = 0;
                _partial = string.Empty;
                _trimmed = false;
            }

            _logPath = path;
            LogPathText = path;
        }

        string added;
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // read only, shared with the writer
            if (stream.Length <= _position)
            {
                return;
            }

            stream.Seek(_position, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            added = reader.ReadToEnd();
            _position = stream.Length;
        }
        catch (IOException)
        {
            return;
        }

        var text = _partial + added;
        var lines = text.Split('\n');
        _partial = lines[^1];
        foreach (var line in lines[..^1].Select(line => line.TrimEnd('\r')))
        {
            _lines.Add(line);
            _x265.Feed(line);
            if (line.Contains("] $ ", StringComparison.Ordinal))
            {
                _commands.Add(line);
            }
        }

        if (_lines.Count > MaxLines)
        {
            _lines.RemoveRange(0, _lines.Count - MaxLines);
            _trimmed = true;
        }

        LogText = (_trimmed ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_LogTrimmed, MaxLines) + Environment.NewLine : string.Empty) + string.Join(Environment.NewLine, _lines);
        CommandsText = string.Join(Environment.NewLine + Environment.NewLine, _commands);
        X265Text = _x265.Describe() ?? Strings.Monitor_X265None;
        LogAppended?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Sums x265's own end-of-run statistics ("frame I: 12, Avg QP:20.10 kb/s: 9000.0") over every finished part. A video started in one
    /// piece (again, after its parts were discarded) or a pass of two starts the sums afresh: the parts before it are not in the film.
    /// </summary>
    internal sealed partial class X265Statistics
    {
        private readonly Dictionary<char, (long Frames, double QpSum, double KbitsSum)> _types = [];

        /// <summary>Clears the totals.</summary>
        public void Clear() => _types.Clear();

        /// <summary>Feeds one log line.</summary>
        /// <param name="line">The line.</param>
        public void Feed(string line)
        {
            if (line.Contains("===== Video in one piece", StringComparison.Ordinal) || line.Contains("===== Video again in one piece", StringComparison.Ordinal) ||
                line.Contains("===== Video, pass ", StringComparison.Ordinal))
            {
                _types.Clear();
                return;
            }

            var match = FrameLine().Match(line);
            if (!match.Success)
            {
                return;
            }

            var type = match.Groups[1].Value[0];
            var frames = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var qp = double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            var kbps = double.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
            _types.TryGetValue(type, out var total);
            _types[type] = (total.Frames + frames, total.QpSum + (qp * frames), total.KbitsSum + (kbps * frames));
        }

        /// <summary>Describes the totals.</summary>
        /// <returns>The text, or <see langword="null"/> before the first finished part.</returns>
        public string? Describe()
        {
            var frames = _types.Values.Sum(value => value.Frames);
            if (frames == 0)
            {
                return null;
            }

            double Share(char type) => _types.TryGetValue(type, out var value) ? 100.0 * value.Frames / frames : 0;
            return string.Format(CultureInfo.CurrentCulture, Strings.Monitor_X265Value, frames, Share('I'), Share('P'), Share('B'),
                _types.Values.Sum(value => value.QpSum) / frames, _types.Values.Sum(value => value.KbitsSum) / frames);
        }

        [GeneratedRegex(@"x265 \[info\]: frame ([IPB]):\s+(\d+), Avg QP:\s*([\d.]+)\s+kb/s:\s*([\d.]+)", RegexOptions.CultureInvariant)]
        private static partial Regex FrameLine();
    }
}

/// <summary>One line of a film's checklist in <em>Encode details</em>.</summary>
/// <param name="State">Where the step is (the mark's colour, a skipped step greyed).</param>
/// <param name="Mark">✓ done or kept, ▶ running, ○ waiting, – skipped, ✗ discarded or failed, ■ stopped.</param>
/// <param name="Name">The step.</param>
/// <param name="Detail">Its time, share and time left, or why it was skipped.</param>
/// <param name="Note">Why it was discarded or failed (the encoder's words), or <see langword="null"/>.</param>
/// <param name="IsCheck">Whether it is one of the verification's checks (indented under <em>Verification</em>).</param>
/// <param name="DetailBelow">Whether the detail is a reason shown on its own line under the name (skipped, kept) instead of beside it.</param>
public sealed record EncodeStepLine(EncodeStepState State, string Mark, string Name, string Detail, string? Note, bool IsCheck, bool DetailBelow = false);

/// <summary>The bar of one running part in <em>Encode details</em>.</summary>
/// <param name="number">Part number.</param>
public sealed partial class EncodePartRow(int number) : ObservableObject
{
    /// <summary>Gets the part number.</summary>
    public int Number { get; } = number;

    /// <summary>Gets the label (<c>Part 12</c>).</summary>
    public string Label { get; } = string.Format(CultureInfo.CurrentCulture, Strings.Monitor_PartBar, number);

    /// <summary>Gets or sets the part's progress (0–100).</summary>
    [ObservableProperty]
    public partial double Percent { get; set; }

    /// <summary>Gets or sets the part's text (share, frames, speed).</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;
}
