using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Kinorascope.Application.Bitrate;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Transcoding;
using Kinorascope.Application.Usage;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Jobs;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>One line of the short tooltip text.</summary>
/// <param name="Text">The text.</param>
/// <param name="MayShorten">Whether the end may be cut to fit (the line that ends with a film title).</param>
internal sealed record TrayLine(string Text, bool MayShorten = false);

/// <summary>One thing running now, as the notification-area panel shows it.</summary>
/// <param name="Title">What runs, with its place (<c>Encoding · 3 of 8</c>).</param>
/// <param name="Subject">What it works on (the film, the library), when known.</param>
/// <param name="Detail">The progress line, when known.</param>
/// <param name="Detail2">A second line (the whole queue's time left), when known.</param>
/// <param name="Percent">Progress 0–100, when known.</param>
public sealed record TrayActivityRow(string Title, string? Subject, string? Detail, string? Detail2, double? Percent)
{
    /// <summary>Gets a value indicating whether a progress bar is shown.</summary>
    public bool HasPercent => Percent is not null;
}

/// <summary>
/// What the notification-area icon tells: every piece of work running now — the encode (film n of m, progress, time left for the film
/// and the queue), <em>Analyse &amp; suggest</em> (film n of m, the probe, time left), the analysis job, the bitrate graphs, a library sync,
/// the checks, a catalogue analysis, a download, the TMDB refresh — and Claude's quota only while Claude is being asked. The panel shown on
/// hover lists them in full; <see cref="Text"/> is the short form Windows keeps for screen readers (at most <see cref="MaxLength"/>
/// characters). Read only; refreshed every two seconds.
/// </summary>
public sealed partial class TrayStatusViewModel : ObservableObject, IDisposable
{
    /// <summary>The most characters a notification-area tooltip holds (<c>NOTIFYICONDATA.szTip</c> holds 128 with the terminator).</summary>
    public const int MaxLength = 127;

    private const int ShortestTitleLine = 16;

    /// <summary>The longest line that ends with a title: a long title must leave room for the progress line below it.</summary>
    private const int LongestTitleLine = 48;
    private readonly TranscodeQueueRunner _encodes;
    private readonly TranscodeSuggestRunner _suggestions;
    private readonly JobRunner _jobs;
    private readonly QuotaTracker _quota;
    private readonly BitrateMeasureRunner _bitrate;
    private readonly ActivityBoard _board;
    private readonly System.Windows.Threading.DispatcherTimer _timer;

    /// <summary>Initializes a new instance of the <see cref="TrayStatusViewModel"/> class.</summary>
    /// <param name="encodes">The encode queue.</param>
    /// <param name="suggestions">The analysis line of <em>Analyse &amp; suggest</em>.</param>
    /// <param name="jobs">The analysis job runner.</param>
    /// <param name="quota">The latest Claude quota.</param>
    /// <param name="bitrate">The bitrate measurement line.</param>
    /// <param name="board">The work the pages run (sync, checks, catalogue analysis, downloads).</param>
    public TrayStatusViewModel(TranscodeQueueRunner encodes, TranscodeSuggestRunner suggestions, JobRunner jobs, QuotaTracker quota, BitrateMeasureRunner bitrate, ActivityBoard board)
    {
        _encodes = encodes;
        _suggestions = suggestions;
        _jobs = jobs;
        _quota = quota;
        _bitrate = bitrate;
        _board = board;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    /// <summary>Gets or sets the short text (the icon's tooltip for screen readers).</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = Strings.Tray_Tooltip;

    /// <summary>Gets or sets what runs now, most important first.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TrayActivityRow> Activities { get; set; } = [];

    /// <summary>Gets or sets Claude's quota while Claude is being asked, otherwise <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? QuotaText { get; set; }

    /// <summary>Gets or sets a value indicating whether nothing runs.</summary>
    [ObservableProperty]
    public partial bool IsIdle { get; set; } = true;

    /// <inheritdoc />
    public void Dispose() => _timer.Stop();

    /// <summary>Reads the current state once.</summary>
    public void Refresh()
    {
        var rows = new List<TrayActivityRow>();
        var job = _jobs.IsRunning ? _jobs.Snapshot : null;
        var board = _board.Current;
        AddEncode(rows, _encodes.Snapshot);
        AddSuggest(rows, _suggestions.Snapshot);
        AddJob(rows, job);
        AddBitrate(rows, _bitrate.Snapshot);
        rows.AddRange(board.Select(Row));

        // Claude's quota only while Claude is being asked: the analysis job with Claude's verdict, or a catalogue analysis.
        var claude = (job is { IsOpen: true } && job.Stages.HasFlag(JobStages.Ai)) || board.Any(activity => activity.UsesClaude);
        var quota = claude ? Quota(_quota.Latest, DateTime.UtcNow) : null;

        if (!rows.SequenceEqual(Activities))
        {
            Activities = rows;
        }

        QuotaText = quota;
        IsIdle = rows.Count == 0;
        var lines = rows.SelectMany(Lines).ToList();
        if (quota is not null)
        {
            lines.Add(new TrayLine(quota));
        }

        Text = Compose(rows.Count > 0 ? Strings.Tray_Header : Strings.Tray_HeaderIdle, lines);
    }

    /// <summary>Joins the lines under the header within <see cref="MaxLength"/> characters.</summary>
    /// <param name="header">The first line.</param>
    /// <param name="lines">The lines, most important first.</param>
    /// <returns>The tooltip.</returns>
    internal static string Compose(string header, IReadOnlyList<TrayLine> lines)
    {
        var text = new StringBuilder(header.Length > MaxLength ? header[..MaxLength] : header);
        foreach (var line in lines)
        {
            var room = MaxLength - text.Length - 1;
            if (line.MayShorten)
            {
                room = Math.Min(room, LongestTitleLine);
            }

            if (line.Text.Length <= room)
            {
                text.Append('\n').Append(line.Text);
            }
            else if (line.MayShorten && room >= ShortestTitleLine)
            {
                text.Append('\n').Append(line.Text.AsSpan(0, room - 1)).Append('…');
            }
        }

        return text.ToString();
    }

    private static IEnumerable<TrayLine> Lines(TrayActivityRow row)
    {
        yield return new TrayLine(row.Subject is { Length: > 0 } subject ? $"{row.Title}: {subject}" : row.Title, MayShorten: row.Subject is not null);
        if (row.Detail is { Length: > 0 } detail)
        {
            yield return new TrayLine(detail);
        }
    }

    private static string Of(string format, params object?[] values) => string.Format(CultureInfo.CurrentCulture, format, values);

    private static string Placed(string title, int place, int count) => count > 1 ? Of(Strings.Tray_Place, title, place, count) : title;

    private static void AddEncode(List<TrayActivityRow> rows, TranscodeRunnerSnapshot snapshot)
    {
        if (!snapshot.IsRunning)
        {
            return;
        }

        var title = snapshot.Place is { } place ? Placed(Strings.Tray_EncodeTitle, place.Film, place.Films) : Strings.Tray_EncodeTitle;
        if (snapshot.IsPaused)
        {
            title += Strings.Tray_Paused;
        }

        if (snapshot.CurrentTitle is not { } film)
        {
            rows.Add(new TrayActivityRow(title, null, snapshot.Stage, null, null));
            return;
        }

        var queue = snapshot.Run is { Waiting: > 0 } && snapshot.QueueRemaining is { } left ? Of(Strings.Tray_QueueLeftLine, Format.Duration(left)) : null;
        rows.Add(new TrayActivityRow(title, film, EncodeProgressText.Of(snapshot, snapshot.Stage, withBytes: false), queue, snapshot.Percent));
    }

    private static void AddSuggest(List<TrayActivityRow> rows, SuggestRunnerSnapshot analysis)
    {
        if (!analysis.IsRunning)
        {
            return;
        }

        var running = analysis.Current;
        var open = analysis.States.Count(state => state.Stage is SuggestRunStage.Waiting or SuggestRunStage.Running);
        var title = Placed(Strings.Tray_SuggestTitle, analysis.Done + (running is null ? 0 : 1), analysis.Done + open);
        if (running is null)
        {
            var next = analysis.States.FirstOrDefault(state => state.Stage == SuggestRunStage.Waiting)?.Title;
            rows.Add(new TrayActivityRow(title, next, analysis.WaitsForEncode ? Strings.Tray_SuggestWaitsForEncode : null, null, null));
            return;
        }

        var all = open > 1 && analysis.RemainingAll is { } remaining ? Of(Strings.Tray_AllLeftLine, Format.Duration(remaining)) : null;
        double? percent = running.Progress is { Remaining: { } left } progress && progress.Elapsed + left > TimeSpan.Zero
            ? 100 * progress.Elapsed.TotalSeconds / (progress.Elapsed + left).TotalSeconds
            : null;
        rows.Add(new TrayActivityRow(title, running.Title, EncodeEntryRow.RunningText(running.Progress), all, percent));
    }

    private static void AddJob(List<TrayActivityRow> rows, JobSnapshot? job)
    {
        if (job is null || !job.IsOpen)
        {
            return;
        }

        var title = Of(Strings.Tray_JobTitle, job.Finished, job.Total);
        var detail = job.Status == JobStatus.PausedByQuota
            ? job.ResumeAtUtc is { } resume ? Of(Strings.Tray_JobQuotaUntil, resume.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)) : Strings.Tray_JobQuota
            : job.EstimatedRemaining is { } left ? Of(Strings.Tray_LeftLine, Format.Duration(left)) : null;
        rows.Add(new TrayActivityRow(title, job.CurrentItem, detail, null, job.Total > 0 ? 100.0 * job.Finished / job.Total : null));
    }

    private static void AddBitrate(List<TrayActivityRow> rows, BitrateRunnerSnapshot snapshot)
    {
        if (snapshot.Current is not { } current)
        {
            return;
        }

        var title = Placed(Strings.Tray_BitrateTitle, snapshot.Done + 1, snapshot.Done + 1 + snapshot.Waiting.Count);
        var detail = current.Remaining is { } left ? Of(Strings.Tray_LeftLine, Format.Duration(left)) : null;
        rows.Add(new TrayActivityRow(title, current.Job.Title, detail, null, 100 * current.Share));
    }

    private static TrayActivityRow Row(ActivitySnapshot activity) => new(
        Strings.ResourceManager.GetString("Tray_Activity_" + activity.Kind, CultureInfo.CurrentCulture) ?? activity.Kind.ToString(),
        activity.Subject,
        activity.Detail,
        null,
        activity.Share is { } share ? 100 * share : null);

    private static string? Quota(QuotaSnapshot? quota, DateTime nowUtc)
    {
        if (quota?.FiveHour is not { } fiveHour || quota.SevenDay is not { } week)
        {
            return null;
        }

        // A window that has reset since the snapshot is empty again.
        return Of(Strings.Tray_Quota, fiveHour.HasResetBy(nowUtc) ? 0 : fiveHour.Percent, week.HasResetBy(nowUtc) ? 0 : week.Percent);
    }
}
