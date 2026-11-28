using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Reports;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Which duplicate groups the page shows.</summary>
public enum DuplicateFilter
{
    /// <summary>Every open group.</summary>
    All = 0,

    /// <summary>Films: the same film and different editions.</summary>
    Films = 1,

    /// <summary>Episodes.</summary>
    Episodes = 2,

    /// <summary>The same title one year apart.</summary>
    Possible = 3,

    /// <summary>The groups the user keeps as they are.</summary>
    Kept = 4,
}

/// <summary>
/// Page <i>Duplicates</i>: films and episodes that are in the libraries more than once,
/// the copy to keep and the space the others take; <i>Keep all copies</i> hides a group the user wants as it is. The app never
/// deletes a film (Rule #1): <i>Open folder</i> shows a copy in Explorer, the user removes it there.
/// </summary>
public sealed partial class DuplicatesViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly ILogger<DuplicatesViewModel> _logger;
    private DuplicatesView _view = new([], []);

    /// <summary>Initializes a new instance of the <see cref="DuplicatesViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="dialogs">Dialogs (Explorer).</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="logger">Logger.</param>
    public DuplicatesViewModel(UseCaseRunner runner, DialogService dialogs, ToastService toasts, ILogger<DuplicatesViewModel> logger)
    {
        _runner = runner;
        _dialogs = dialogs;
        _toasts = toasts;
        _logger = logger;
        SelectedFilter = Filters[0];
    }

    /// <summary>Gets the filter options.</summary>
    public IReadOnlyList<Option<DuplicateFilter>> Filters { get; } =
    [
        new(DuplicateFilter.All, Strings.Duplicates_FilterAll),
        new(DuplicateFilter.Films, Strings.Duplicates_FilterFilms),
        new(DuplicateFilter.Episodes, Strings.Duplicates_FilterEpisodes),
        new(DuplicateFilter.Possible, Strings.Duplicates_FilterPossible),
        new(DuplicateFilter.Kept, Strings.Duplicates_FilterKept),
    ];

    /// <summary>Gets the groups of the selected filter.</summary>
    public ObservableCollection<DuplicateGroupRow> Groups { get; } = [];

    /// <summary>Gets or sets the selected filter.</summary>
    [ObservableProperty]
    public partial Option<DuplicateFilter> SelectedFilter { get; set; }

    /// <summary>Gets or sets the summary line (groups, space, kept).</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the selected filter shows no group.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    /// <inheritdoc />
    public override Task ActivateAsync() => RefreshAsync();

    partial void OnSelectedFilterChanged(Option<DuplicateFilter> value) => Fill();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            _view = await _runner.RunAsync<GetDuplicatesHandler, DuplicatesView>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            SummaryText = string.Format(CultureInfo.CurrentCulture, Strings.Duplicates_Summary, _view.Groups.Count, DisplayFormat.Size(_view.FreeableBytes), _view.Kept.Count);
            Fill();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Finding the duplicates failed");
            _toasts.Show(ToastKind.Error, Strings.Duplicates_Title, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task KeepAllAsync(DuplicateGroupRow? row) => SetKeptAsync(row, keep: true);

    [RelayCommand]
    private Task ShowAgainAsync(DuplicateGroupRow? row) => SetKeptAsync(row, keep: false);

    [RelayCommand]
    private void OpenFolder(DuplicateCopyRow? copy)
    {
        if (copy is not null)
        {
            _dialogs.OpenInExplorer(copy.FilePath ?? copy.Copy.Item.AbsoluteFolder);
        }
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        try
        {
            var format = CsvFormat.ForCulture(CultureInfo.CurrentCulture);
            var result = await _runner.RunAsync<ExportDuplicatesHandler, ExportResult>(h => Task.Run(() => h.HandleAsync(CancellationToken.None, format))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Export_Title, string.Format(CultureInfo.CurrentCulture, Strings.Export_Done, result.Rows, result.MainFile));
            _dialogs.OpenInExplorer(result.MainFile);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Duplicates export failed");
            _toasts.Show(ToastKind.Error, Strings.Export_Title, ex.Message);
        }
    }

    private async Task SetKeptAsync(DuplicateGroupRow? row, bool keep)
    {
        if (row is null)
        {
            return;
        }

        try
        {
            var command = new KeepDuplicateGroupCommand(row.Group.Key, keep);
            await _runner.RunAsync<KeepDuplicateGroupHandler, bool>(h => h.HandleAsync(command, CancellationToken.None)).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Duplicates_Title, string.Format(CultureInfo.CurrentCulture, keep ? Strings.Duplicates_KeptToast : Strings.Duplicates_ShownToast, row.Title));
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Keeping the duplicate group {Group} failed", row.Group.Key);
            _toasts.Show(ToastKind.Error, Strings.Duplicates_Title, ex.Message);
        }
    }

    private void Fill()
    {
        var filter = SelectedFilter?.Value ?? DuplicateFilter.All;
        var groups = filter == DuplicateFilter.Kept
            ? _view.Kept
            : _view.Groups.Where(group => filter switch
            {
                DuplicateFilter.Films => group.Match is DuplicateMatch.SameFilm or DuplicateMatch.DifferentEditions,
                DuplicateFilter.Episodes => group.Match == DuplicateMatch.SameEpisode,
                DuplicateFilter.Possible => group.Match == DuplicateMatch.Possible,
                _ => true,
            });

        Groups.Clear();
        foreach (var group in groups)
        {
            Groups.Add(new DuplicateGroupRow(group, filter == DuplicateFilter.Kept));
        }

        IsEmpty = Groups.Count == 0;
    }
}

/// <summary>One duplicate group on the page.</summary>
/// <param name="group">The group.</param>
/// <param name="isKept">Whether the user keeps it as it is.</param>
public sealed class DuplicateGroupRow(DuplicateGroup group, bool isKept)
{
    /// <summary>Gets the group.</summary>
    public DuplicateGroup Group { get; } = group;

    /// <summary>Gets a value indicating whether the user keeps the group as it is (<i>Show again</i> instead of <i>Keep all copies</i>).</summary>
    public bool IsKept { get; } = isKept;

    /// <summary>Gets the title: <c>Crooked Errands (2005)</c>, <c>Cartelia (2015) — S03E04</c>.</summary>
    public string Title { get; } = TitleOf(group);

    /// <summary>Gets what the group is.</summary>
    public string MatchText { get; } = group.Match switch
    {
        DuplicateMatch.SameFilm => Strings.Duplicates_MatchSameFilm,
        DuplicateMatch.SameEpisode when group.Copies.Any(copy => copy.Role == DuplicateRole.Keep) => Strings.Duplicates_MatchSameEpisode,
        DuplicateMatch.SameEpisode => Strings.Duplicates_MatchOverlap,
        DuplicateMatch.DifferentEditions => Strings.Duplicates_MatchEditions,
        _ => Strings.Duplicates_MatchPossible,
    };

    /// <summary>Gets the space freed by removing the copies that could go, or an empty text.</summary>
    public string FreeText { get; } = group.FreeableBytes > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Duplicates_Frees, DisplayFormat.Size(group.FreeableBytes)) : string.Empty;

    /// <summary>Gets the copies.</summary>
    public IReadOnlyList<DuplicateCopyRow> Copies { get; } = [.. group.Copies.Select(copy => new DuplicateCopyRow(copy))];

    private static string TitleOf(DuplicateGroup group)
    {
        var first = group.First;
        var title = first.Year is { } year ? $"{first.Title} ({year})" : first.Title;
        if (group.Match != DuplicateMatch.SameEpisode || first.Season is not { } season || first.Episode is not { } episode)
        {
            return group.Match == DuplicateMatch.Possible ? first.Title : title;
        }

        var end = group.Copies.Max(copy => copy.Item.EpisodeEnd ?? copy.Item.Episode ?? episode);
        var code = end > episode
            ? string.Create(CultureInfo.InvariantCulture, $"S{season:00}E{episode:00}-E{end:00}")
            : string.Create(CultureInfo.InvariantCulture, $"S{season:00}E{episode:00}");
        return $"{title} — {code}";
    }
}

/// <summary>One copy of a duplicate group on the page.</summary>
/// <param name="copy">The copy.</param>
public sealed class DuplicateCopyRow(DuplicateCopy copy)
{
    /// <summary>Gets the copy.</summary>
    public DuplicateCopy Copy { get; } = copy;

    /// <summary>Gets the suggestion: <i>Keep</i>, <i>Could go</i> or nothing.</summary>
    public string RoleText { get; } = copy.Role switch
    {
        DuplicateRole.Keep => Strings.Duplicates_RoleKeep,
        DuplicateRole.CouldGo => Strings.Duplicates_RoleCouldGo,
        _ => string.Empty,
    };

    /// <summary>Gets a value indicating whether this is the copy to keep.</summary>
    public bool IsKeep { get; } = copy.Role == DuplicateRole.Keep;

    /// <summary>Gets a value indicating whether this copy could go.</summary>
    public bool CouldGo { get; } = copy.Role == DuplicateRole.CouldGo;

    /// <summary>Gets the library.</summary>
    public string Library { get; } = copy.Item.LibraryName;

    /// <summary>Gets the first file's full path, or <see langword="null"/>.</summary>
    public string? FilePath { get; } = copy.Item.Files.Count > 0 ? Path.Combine(copy.Item.AbsoluteFolder, Path.GetFileName(copy.Item.Files[0])) : null;

    /// <summary>Gets the folder and file(s) as shown: the folder's name and the file names.</summary>
    public string PathText { get; } = $"{Path.GetFileName(copy.Item.AbsoluteFolder.TrimEnd('\\', '/'))}\\{string.Join(" + ", copy.Item.Files.Select(Path.GetFileName))}";

    /// <summary>Gets the full folder (tooltip).</summary>
    public string FolderText { get; } = copy.Item.AbsoluteFolder;

    /// <summary>Gets the picture: <c>1920×1080 · H264</c>.</summary>
    public string FormatText { get; } = copy.Item.Width is { } width && copy.Item.Height is { } height
        ? $"{width}×{height} · {copy.Item.VideoCodec?.ToUpperInvariant()}"
        : copy.Item.VideoCodec?.ToUpperInvariant() ?? string.Empty;

    /// <summary>Gets the size.</summary>
    public string SizeText { get; } = DisplayFormat.Size(copy.Item.SizeBytes);

    /// <summary>Gets the score with its tier, or <i>not analysed</i>.</summary>
    public string ScoreText { get; } = copy.Item.FinalScore is { } score
        ? $"{DisplayFormat.Score(score)} {DisplayFormat.Enum("Tier", copy.Item.Tier)}"
        : Strings.Duplicates_NotScored;

    /// <summary>Gets the tier (colour dot).</summary>
    public QualityTier? Tier { get; } = copy.Item.Tier;

    /// <summary>Gets the user's verdict, or an empty text.</summary>
    public string VerdictText { get; } = copy.Item.Verdict is { } verdict ? DisplayFormat.Enum("Verdict", verdict) : string.Empty;
}
