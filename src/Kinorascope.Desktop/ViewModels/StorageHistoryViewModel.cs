using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Kinorascope.Application.Catalog;
using Kinorascope.Desktop.Controls;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Which numbers the storage chart shows.</summary>
public enum StorageView
{
    /// <summary>Each library's size (TB).</summary>
    LibrarySize = 0,

    /// <summary>Each library's change since its first record (GB) — the saving made visible at TB scale.</summary>
    Change = 1,

    /// <summary>Each drive's free space (TB), every drive once.</summary>
    FreeSpace = 2,
}

/// <summary>One row of the size records table.</summary>
/// <param name="When">Date and time.</param>
/// <param name="Library">Library.</param>
/// <param name="Items">Present items.</param>
/// <param name="Files">Files.</param>
/// <param name="Size">Size.</param>
/// <param name="Change">Change against the library's previous record.</param>
/// <param name="Drive">The drive's free space.</param>
public sealed record StorageRecordRow(string When, string Library, string Items, string Files, string Size, string Change, string Drive);

/// <summary>One row of the replaced films table.</summary>
/// <param name="When">Date and time.</param>
/// <param name="Title">Title.</param>
/// <param name="Library">Library.</param>
/// <param name="Old">Old size and codec.</param>
/// <param name="New">New size and codec.</param>
/// <param name="Saved">Space saved.</param>
/// <param name="Source">From a Kinorascope encode or not.</param>
/// <param name="Files">Old and new file names (tooltip).</param>
public sealed record ReplacedFileRow(string When, string Title, string Library, string Old, string New, string Saved, string Source, string Files);

/// <summary>
/// The Libraries page's <em>Storage over time</em> card: the chart in three views, the saving by replaced
/// films, and the tables of the size records and the replaced films. Read only.
/// </summary>
/// <param name="runner">Use-case runner.</param>
public sealed partial class StorageHistoryViewModel(UseCaseRunner runner) : ObservableObject
{
    private StorageHistory _history = new([], []);

    /// <summary>Gets the chart views (the change first: at TB scale a saving of a few GB is a flat line).</summary>
    public IReadOnlyList<Option<StorageView>> ViewOptions { get; } =
    [
        new(StorageView.Change, Strings.Storage_ViewChange),
        new(StorageView.FreeSpace, Strings.Storage_ViewFree),
        new(StorageView.LibrarySize, Strings.Storage_ViewSize),
    ];

    /// <summary>Gets or sets the chart view.</summary>
    [ObservableProperty]
    public partial Option<StorageView>? SelectedView { get; set; }

    /// <summary>Gets or sets the chart's lines.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TimeSeries> Series { get; set; } = [];

    /// <summary>Gets or sets the chart's Y title.</summary>
    [ObservableProperty]
    public partial string YTitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the chart's value format.</summary>
    [ObservableProperty]
    public partial string ValueFormat { get; set; } = "{0:0.00} TB";

    /// <summary>Gets or sets a line under the chart (e.g. the drives are not known for the baseline), or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? ChartNote { get; set; }

    /// <summary>Gets or sets the saving by replaced films (or how the history starts).</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether any record exists.</summary>
    [ObservableProperty]
    public partial bool HasHistory { get; set; }

    /// <summary>Gets or sets the size records, newest first.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<StorageRecordRow> Records { get; set; } = [];

    /// <summary>Gets or sets the replaced films, newest first.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ReplacedFileRow> Replacements { get; set; } = [];

    /// <summary>Gets or sets the header of the records table.</summary>
    [ObservableProperty]
    public partial string RecordsHeader { get; set; } = string.Empty;

    /// <summary>Gets or sets the header of the replaced films table.</summary>
    [ObservableProperty]
    public partial string ReplacementsHeader { get; set; } = string.Empty;

    /// <summary>Loads the history.</summary>
    /// <returns>A task.</returns>
    public async Task LoadAsync()
    {
        _history = await runner.RunAsync<GetStorageHistoryHandler, StorageHistory>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
        Show(_history);
    }

    /// <summary>Shows a history (also used by the harness).</summary>
    /// <param name="history">The history.</param>
    public void Show(StorageHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        _history = history;
        HasHistory = history.Records.Count > 0;
        SummaryText = Summary(history);
        Records = RecordRows(history.Changes);
        Replacements = [.. history.Replacements.Select(ReplacementRow)];
        RecordsHeader = string.Format(CultureInfo.CurrentCulture, Strings.Storage_RecordsHeader, history.Changes.Count);
        ReplacementsHeader = string.Format(CultureInfo.CurrentCulture, Strings.Storage_ReplacementsHeader, history.Replacements.Count);
        SelectedView ??= ViewOptions[0];
        BuildChart();
    }

    /// <summary>Builds the lines of a view (pure; tested by the harness).</summary>
    /// <param name="records">The size records.</param>
    /// <param name="view">The view.</param>
    /// <param name="lastScans">Each library's last scan: a scan without changes adds no record, so each line goes
    /// on flat to the last scan that found it so, or <see langword="null"/>.</param>
    /// <returns>The lines: one per library (slots by library name, the same in both library views) or per drive.</returns>
    internal static IReadOnlyList<TimeSeries> Lines(IReadOnlyList<LibrarySizePoint> records, StorageView view, IReadOnlyDictionary<LibraryId, DateTime>? lastScans = null)
    {
        var culture = CultureInfo.CurrentCulture;
        lastScans ??= new Dictionary<LibraryId, DateTime>();
        List<TimePoint> GoOn(List<TimePoint> points, DateTime? confirmedUtc)
        {
            if (points.Count > 0 && confirmedUtc is { } at && at.ToLocalTime() - points[^1].At > TimeSpan.FromMinutes(1))
            {
                points.Add(points[^1] with
                {
                    At = at.ToLocalTime(),
                    Detail = string.Format(culture, Strings.Storage_Unchanged, points[^1].Detail, at.ToLocalTime()),
                });
            }

            return points;
        }

        if (view == StorageView.FreeSpace)
        {
            var drives = records.Where(r => r.Drive is not null).GroupBy(r => r.Drive!.Root, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            return
            [
                .. drives.Select((drive, slot) =>
                {
                    var scanned = drive.Select(r => r.LibraryId).Distinct().Where(lastScans.ContainsKey).Select(id => (DateTime?)lastScans[id]).Max();
                    return new TimeSeries(drive.Key, slot, GoOn([.. OnePerScan(drive.OrderBy(r => r.TakenAtUtc))
                        .Select(r => new TimePoint(r.TakenAtUtc.ToLocalTime(), r.Drive!.FreeBytes / 1e12,
                            string.Format(culture, Strings.Storage_DriveDetail, r.Drive.TotalBytes / 1e12, 100.0 * r.Drive.UsedBytes / Math.Max(1, r.Drive.TotalBytes))))], scanned));
                }),
            ];
        }

        var libraries = records.GroupBy(r => r.LibraryId).OrderBy(g => g.First().Library, StringComparer.CurrentCultureIgnoreCase).ToList();
        return
        [
            .. libraries.Select((library, slot) =>
            {
                var ordered = library.OrderBy(r => r.TakenAtUtc).ToList();
                var first = ordered[0].Bytes;
                return new TimeSeries(ordered[0].Library, slot, GoOn([.. ordered.Select(r => new TimePoint(r.TakenAtUtc.ToLocalTime(),
                    view == StorageView.Change ? (r.Bytes - first) / 1e9 : r.Bytes / 1e12,
                    string.Format(culture, Strings.Storage_LibraryDetail, r.PresentItems, r.Files)))], lastScans.TryGetValue(library.Key, out var at) ? at : null));
            }),
        ];
    }

    partial void OnSelectedViewChanged(Option<StorageView>? value) => BuildChart();

    /// <summary>
    /// Keeps one point per drive and sync: the libraries on one drive are scanned one after another and report the same free space,
    /// so a record with the same free space as the drive's previous point within 30 minutes adds nothing; a changed value is always
    /// a new point (the user's syncs at 20:36, 20:37 and 20:43 each showed what the replacements freed).
    /// </summary>
    /// <param name="records">The drive's records, oldest first.</param>
    /// <returns>The records to draw.</returns>
    internal static IEnumerable<LibrarySizePoint> OnePerScan(IEnumerable<LibrarySizePoint> records)
    {
        LibrarySizePoint? previous = null;
        foreach (var record in records)
        {
            if (previous is null || record.Drive!.FreeBytes != previous.Drive!.FreeBytes || record.TakenAtUtc - previous.TakenAtUtc > TimeSpan.FromMinutes(30))
            {
                yield return record;
                previous = record;
            }
        }
    }

    private static string Summary(StorageHistory history)
    {
        var culture = CultureInfo.CurrentCulture;
        if (history.SinceUtc is not { } since)
        {
            return Strings.Storage_NoHistory;
        }

        return history.Replacements.Count == 0
            ? string.Format(culture, Strings.Storage_NoReplacements, since.ToLocalTime())
            : string.Format(culture, Strings.Storage_Saved, history.SavedBytes / 1e9, history.Replacements.Count, history.FromEncodes, since.ToLocalTime());
    }

    private static List<StorageRecordRow> RecordRows(IReadOnlyList<LibrarySizePoint> records)
    {
        var culture = CultureInfo.CurrentCulture;
        var rows = new List<(DateTime At, StorageRecordRow Row)>();
        foreach (var library in records.GroupBy(r => r.LibraryId))
        {
            LibrarySizePoint? previous = null;
            foreach (var record in library.OrderBy(r => r.TakenAtUtc))
            {
                var change = previous is null ? Strings.Storage_ChangeFirst : string.Format(culture, Strings.Storage_ChangeValue, (record.Bytes - previous.Bytes) / 1e9);
                var drive = record.Drive is { } d
                    ? string.Format(culture, Strings.Storage_DriveFree, d.Root, d.FreeBytes / 1e12, d.TotalBytes / 1e12)
                    : Strings.Storage_DriveUnknown;
                rows.Add((record.TakenAtUtc, new StorageRecordRow(
                    record.TakenAtUtc.ToLocalTime().ToString("g", culture) + (record.Source == SizeRecordSource.Baseline ? " · " + Strings.Storage_Baseline : string.Empty),
                    record.Library, record.PresentItems.ToString("N0", culture), record.Files.ToString("N0", culture),
                    string.Format(culture, "{0:0.000} TB", record.Bytes / 1e12), change, drive)));
                previous = record;
            }
        }

        return [.. rows.OrderByDescending(row => row.At).ThenBy(row => row.Row.Library, StringComparer.CurrentCultureIgnoreCase).Select(row => row.Row)];
    }

    private static ReplacedFileRow ReplacementRow(ReplacedFile replacement)
    {
        var culture = CultureInfo.CurrentCulture;
        string Size(long bytes, string? codec) => string.Format(culture, "{0:0.00} GB", bytes / 1e9) + (codec is null ? string.Empty : " · " + codec);
        return new ReplacedFileRow(replacement.DetectedAtUtc.ToLocalTime().ToString("g", culture), replacement.Title, replacement.Library,
            Size(replacement.OldBytes, replacement.OldCodec), Size(replacement.NewBytes, replacement.NewCodec),
            string.Format(culture, "{0:0.00} GB", replacement.SavedBytes / 1e9),
            replacement.FromEncode ? Strings.Storage_FromEncode : Strings.Storage_FromElsewhere,
            string.Join(Environment.NewLine, replacement.OldPaths) + Environment.NewLine + "→ " + string.Join(Environment.NewLine, replacement.NewPaths));
    }

    private void BuildChart()
    {
        var view = SelectedView?.Value ?? StorageView.Change;
        Series = Lines(view == StorageView.FreeSpace ? _history.Records : _history.Changes, view, _history.LastScansUtc);
        (YTitle, ValueFormat) = view switch
        {
            StorageView.Change => (Strings.Storage_AxisChange, "{0:+0.0;-0.0;0} GB"),
            StorageView.FreeSpace => (Strings.Storage_AxisFree, "{0:0.00} TB"),
            _ => (Strings.Storage_AxisSize, "{0:0.00} TB"),
        };
        ChartNote = view == StorageView.FreeSpace && _history.Records.Any(r => r.Drive is null) ? Strings.Storage_DriveNote : null;
    }
}
