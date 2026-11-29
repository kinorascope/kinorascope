using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Reports;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Filters of the completeness list.</summary>
public enum CompletenessFilter
{
    /// <summary>Every show.</summary>
    All = 0,

    /// <summary>Shows with anything missing.</summary>
    Gaps = 1,

    /// <summary>Shows with new seasons.</summary>
    NewSeasons = 2,

    /// <summary>Running shows.</summary>
    Running = 3,

    /// <summary>Shows waiting for the user's confirmation.</summary>
    Confirm = 4,

    /// <summary>Shows not on TMDB (not found or marked by the user).</summary>
    NotListed = 5,

    /// <summary>Checked shows with nothing missing.</summary>
    Complete = 6,

    /// <summary>Shows never checked.</summary>
    Unchecked = 7,

    /// <summary>Ignored shows.</summary>
    Ignored = 8,
}

/// <summary>
/// The <em>Completeness</em> page: one click checks the series against TMDB; the list of what is missing is
/// computed from the catalogue each time it is shown, so an episode added and synced disappears from it by itself.
/// </summary>
public sealed partial class CompletenessViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly ActivityBoard _activities;
    private readonly DataChangeHub _changes;
    private readonly ILogger<CompletenessViewModel> _logger;
    private readonly OnlineServiceRegistry _services;
    private List<ShowRowViewModel> _all = [];
    private CancellationTokenSource? _checkCancellation;

    /// <summary>Initializes a new instance of the <see cref="CompletenessViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="dialogs">Dialogs (links, export folder).</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="activities">What runs now (the notification-area panel).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="changes">Tells the other pages when a check changed the data.</param>
    /// <param name="services">The online services: whether the ones the page needs are turned on.</param>
    public CompletenessViewModel(
        UseCaseRunner runner, DialogService dialogs, ToastService toasts, ActivityBoard activities, DataChangeHub changes, ILogger<CompletenessViewModel> logger,
        OnlineServiceRegistry services)
    {
        _runner = runner;
        _dialogs = dialogs;
        _toasts = toasts;
        _activities = activities;
        _changes = changes;
        _logger = logger;
        _services = services;
        SelectedFilter = Filters[1];
    }

    private void ShowFeatureState()
    {
        IsFeatureOn = _services.State(AppFeature.SeriesCompleteness) == FeatureState.Available;
        FeatureOffText = IsFeatureOn ? string.Empty : string.Format(CultureInfo.CurrentCulture, Strings.Services_PageOff,
            ServiceTexts.Feature(AppFeature.SeriesCompleteness), ServiceTexts.Names(_services.Contributors(AppFeature.SeriesCompleteness), " / "));
    }

    /// <summary>Gets the filter options.</summary>
    public IReadOnlyList<Option<CompletenessFilter>> Filters { get; } =
    [
        new(CompletenessFilter.All, Strings.Completeness_FilterAll),
        new(CompletenessFilter.Gaps, Strings.Completeness_FilterGaps),
        new(CompletenessFilter.NewSeasons, Strings.Completeness_FilterNew),
        new(CompletenessFilter.Running, Strings.Completeness_FilterRunning),
        new(CompletenessFilter.Confirm, Strings.Completeness_FilterConfirm),
        new(CompletenessFilter.NotListed, Strings.Completeness_FilterNotListed),
        new(CompletenessFilter.Complete, Strings.Completeness_FilterComplete),
        new(CompletenessFilter.Unchecked, Strings.Completeness_FilterUnchecked),
        new(CompletenessFilter.Ignored, Strings.Completeness_FilterIgnored),
    ];

    /// <summary>Gets the visible shows.</summary>
    public ObservableCollection<ShowRowViewModel> Shows { get; } = [];

    /// <summary>Gets or sets the selected filter.</summary>
    [ObservableProperty]
    public partial Option<CompletenessFilter> SelectedFilter { get; set; }

    /// <summary>Gets or sets the search text.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected show.</summary>
    [ObservableProperty]
    public partial ShowRowViewModel? SelectedShow { get; set; }

    /// <summary>Gets or sets the summary line.</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a TMDB key is configured.</summary>
    [ObservableProperty]
    public partial bool IsSourceConfigured { get; set; } = true;

    /// <summary>Gets a value indicating whether TMDB is built in (its logo, notice and the six-month note at the foot of the page).</summary>
    public bool ShowsTmdb => _services.Edition.Has(ServiceId.Tmdb);

    /// <summary>Gets a value indicating whether TVmaze is built in (its credit — its data is CC BY-SA 4.0).</summary>
    public bool ShowsTvMaze => _services.Edition.Has(ServiceId.TvMaze);

    /// <summary>Gets or sets a value indicating whether the services the page needs are turned on (otherwise it says which to turn on).</summary>
    [ObservableProperty]
    public partial bool IsFeatureOn { get; set; } = true;

    /// <summary>Gets or sets why the page is off and which service to turn on.</summary>
    [ObservableProperty]
    public partial string FeatureOffText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a check runs.</summary>
    [ObservableProperty]
    public partial bool IsChecking { get; set; }

    /// <summary>Gets or sets the check status line.</summary>
    [ObservableProperty]
    public partial string CheckStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets the check progress (0–100).</summary>
    [ObservableProperty]
    public partial double CheckProgressValue { get; set; }

    /// <summary>Gets or sets the text of a link pasted for the selected show.</summary>
    [ObservableProperty]
    public partial string LinkText { get; set; } = string.Empty;

    /// <inheritdoc />
    public override Task ActivateAsync() => RefreshAsync();

    /// <summary>Reloads the list (the gaps are computed now from the catalogue).</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        try
        {
            var overview = await _runner.RunAsync<GetSeriesCompletenessHandler, SeriesCompletenessOverview>(h =>
                Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            var s = overview.Summary;
            SummaryText = string.Format(CultureInfo.CurrentCulture, Strings.Completeness_Summary, s.Shows, s.Checked, s.Running, s.Complete, s.WithNewSeasons,
                s.WithGaps, s.MissingEpisodes, s.NeedsConfirmation, s.NotListed, s.Unchecked, s.Ignored) +
                (s.ToCheckAgain > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.TmdbAge_SummaryShows, s.ToCheckAgain) : string.Empty);
            ShowFeatureState();
            IsSourceConfigured = !IsFeatureOn || overview.SourceConfigured;
            var selectedKey = SelectedShow?.Row.Key;
            _all = overview.Shows.Select(r => new ShowRowViewModel(r, overview.SourceName)).ToList();
            ApplyFilter(selectedKey);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the completeness overview failed");
            _toasts.Show(ToastKind.Error, Strings.Completeness_Title, ex.Message);
        }
    }

    partial void OnSelectedFilterChanged(Option<CompletenessFilter> value) => ApplyFilter(SelectedShow?.Row.Key);

    partial void OnSearchTextChanged(string value) => ApplyFilter(SelectedShow?.Row.Key);

    partial void OnSelectedShowChanged(ShowRowViewModel? value) => LinkText = string.Empty;

    private void ApplyFilter(ShowKey? keepSelected)
    {
        var filter = SelectedFilter?.Value ?? CompletenessFilter.All;
        var text = SearchText.Trim();
        var visible = _all.Where(r => Matches(r.Row, filter) &&
                                      (text.Length == 0 || r.Row.Key.ShowTitle.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
                                       (r.Row.ExternalName?.Contains(text, StringComparison.CurrentCultureIgnoreCase) ?? false)))
            .ToList();
        Shows.Clear();
        foreach (var row in visible)
        {
            Shows.Add(row);
        }

        SelectedShow = (keepSelected is null ? null : visible.FirstOrDefault(r => r.Row.Key == keepSelected)) ?? visible.FirstOrDefault();
    }

    private static bool Matches(ShowCompletenessRow row, CompletenessFilter filter) => filter switch
    {
        CompletenessFilter.Ignored => row.IsIgnored,
        _ when row.IsIgnored => false,
        CompletenessFilter.Gaps => !row.Gaps.IsComplete,
        CompletenessFilter.NewSeasons => row.Gaps.NewSeasons.Count > 0,
        CompletenessFilter.Running => row.Status is ShowStatus.Running or ShowStatus.Planned,
        CompletenessFilter.Confirm => row.MatchState == ShowMatchState.NeedsConfirmation,
        CompletenessFilter.NotListed => row.MatchState is ShowMatchState.NotFound or ShowMatchState.NotListed,
        CompletenessFilter.Complete => row.HasReference && row.Gaps.IsComplete,
        CompletenessFilter.Unchecked => row.MatchState == ShowMatchState.Unchecked || row.NeedsNewCheck,
        _ => true,
    };

    [RelayCommand]
    private Task CheckAsync() => RunCheckAsync(new CheckSeriesCommand());

    [RelayCommand]
    private Task CheckAllAsync() => RunCheckAsync(new CheckSeriesCommand(CheckAll: true));

    [RelayCommand]
    private Task RefreshShowAsync() =>
        SelectedShow is { } show ? RunCheckAsync(new CheckSeriesCommand(OnlyShow: show.Row.Key)) : Task.CompletedTask;

    [RelayCommand]
    private void CancelCheck() => _checkCancellation?.Cancel();

    /// <summary>
    /// The check after a sync: what is new — after a check that already runs, quietly without a key or anything
    /// to check.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task CheckAfterSyncAsync()
    {
        while (IsChecking)
        {
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
        }

        await RunCheckAsync(new CheckSeriesCommand(), automatic: true).ConfigureAwait(true);
    }

    private async Task RunCheckAsync(CheckSeriesCommand command, bool automatic = false)
    {
        if (IsChecking)
        {
            return;
        }

        IsChecking = true;
        CheckProgressValue = 0;
        CheckStatus = Strings.Completeness_Checking;
        _checkCancellation = new CancellationTokenSource();
        using var activity = _activities.Begin(ActivityKind.CompletenessCheck);
        var progress = new Progress<SeriesCheckProgress>(p =>
        {
            CheckProgressValue = p.Total == 0 ? 100 : 100.0 * p.Processed / p.Total;
            CheckStatus = p.Current is null ? Strings.Completeness_Checking
                : string.Format(CultureInfo.CurrentCulture, Strings.Completeness_Progress, p.Processed + 1, p.Total, p.Current);
            activity.Report(CheckStatus, CheckProgressValue / 100);
        });

        try
        {
            var token = _checkCancellation.Token;
            var result = await _runner.RunAsync<CheckSeriesHandler, Result<SeriesCheckReport>>(h =>
                Task.Run(() => h.HandleAsync(command, progress, token), token)).ConfigureAwait(true);
            if (result.IsFailure)
            {
                if (automatic && result.Error!.Code is CheckSeriesHandler.NoKeyCode or MetadataSources.NoServiceCode)
                {
                    _logger.LogInformation("The series check after the sync is skipped: {Error}", result.Error.Message);
                }
                else
                {
                    _toasts.Show(ToastKind.Error, Strings.Completeness_Title, result.Error!.Message);
                }
            }
            else if (automatic && result.Value.Checked == 0)
            {
                _logger.LogInformation("The series check after the sync found nothing new");
            }
            else
            {
                var r = result.Value;
                _toasts.Show(r.Failed > 0 ? ToastKind.Warning : ToastKind.Success, Strings.Completeness_Title,
                    string.Format(CultureInfo.CurrentCulture, Strings.Completeness_CheckDone, r.Checked, r.Updated, r.NeedsConfirmation, r.NotFound, r.Failed));
            }
        }
        catch (OperationCanceledException)
        {
            _toasts.Show(ToastKind.Warning, Strings.Completeness_Title, Strings.Completeness_CheckCancelled);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Series check failed");
            _toasts.Show(ToastKind.Error, Strings.Completeness_Title, ex.Message);
        }
        finally
        {
            IsChecking = false;
            _checkCancellation.Dispose();
            _checkCancellation = null;
            await RefreshAsync().ConfigureAwait(true);
            _changes.Notify("series check");
        }
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        try
        {
            var format = CsvFormat.ForCulture(CultureInfo.CurrentCulture);
            var result = await _runner.RunAsync<ExportSeriesGapsCsvHandler, ExportResult>(h =>
                Task.Run(() => h.HandleAsync(CancellationToken.None, format))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Export_Title, string.Format(CultureInfo.CurrentCulture, Strings.Export_Done, result.Rows, result.MainFile));
            _dialogs.OpenInExplorer(result.MainFile);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Series gaps export failed");
            _toasts.Show(ToastKind.Error, Strings.Export_Title, ex.Message);
        }
    }

    [RelayCommand]
    private void OpenReference()
    {
        if (SelectedShow?.Row.ReferencePage is { } page)
        {
            _dialogs.OpenWebPage(page);
        }
    }

    [RelayCommand]
    private void OpenImdb()
    {
        if (SelectedShow?.Row.ImdbPage is { } page)
        {
            _dialogs.OpenWebPage(page);
        }
    }

    [RelayCommand]
    private Task UseCandidateAsync(LinkCandidate? candidate) =>
        candidate is null ? Task.CompletedTask : DecideAsync(ShowMatchChoice.UseId, candidate.Id, null);

    [RelayCommand]
    private Task UseLinkAsync() => DecideAsync(ShowMatchChoice.UseLink, null, LinkText);

    [RelayCommand]
    private Task MarkNotListedAsync() => DecideAsync(ShowMatchChoice.NotListed, null, null);

    [RelayCommand]
    private Task ResetMatchAsync() => DecideAsync(ShowMatchChoice.Reset, null, null);

    private async Task DecideAsync(ShowMatchChoice choice, string? externalId, string? link)
    {
        if (SelectedShow is not { } show)
        {
            return;
        }

        var command = new DecideShowMatchCommand(show.Row.Key, choice, externalId, link, show.Row.Source);
        var result = await _runner.RunAsync<DecideShowMatchHandler, Result>(h => Task.Run(() => h.HandleAsync(command, CancellationToken.None))).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Strings.Completeness_Title, result.Error!.Message);
            return;
        }

        _toasts.Show(ToastKind.Success, show.Row.DisplayTitle, Strings.Completeness_Saved);
        await RefreshAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private Task UseNumberingAsync(NumberingOptionItem? option) =>
        SelectedShow is { } show && option is not null
            ? SaveAsync<SetEpisodeNumberingHandler>(show, h => h.HandleAsync(new SetEpisodeNumberingCommand(show.Row.Key, option.Mode, show.Row.SeasonTable), CancellationToken.None))
            : Task.CompletedTask;

    [RelayCommand]
    private void AddTableRow() => SelectedShow?.AddTableRow();

    [RelayCommand]
    private void RemoveTableRow(SeasonTableRowViewModel? row)
    {
        if (row is not null)
        {
            SelectedShow?.TableRows.Remove(row);
        }
    }

    [RelayCommand]
    private Task SaveTableAsync()
    {
        if (SelectedShow is not { } show)
        {
            return Task.CompletedTask;
        }

        if (!show.TryReadTable(out var table))
        {
            _toasts.Show(ToastKind.Error, Strings.Completeness_Table, Strings.Completeness_TableInvalid);
            return Task.CompletedTask;
        }

        return SaveAsync<SetEpisodeNumberingHandler>(show, h => h.HandleAsync(new SetEpisodeNumberingCommand(show.Row.Key, EpisodeNumberingMode.SeasonTable, table), CancellationToken.None));
    }

    [RelayCommand]
    private Task SaveOwnImdbAsync() =>
        SelectedShow is { } show
            ? SaveAsync<SetOwnerImdbIdHandler>(show, h => h.HandleAsync(new SetOwnerImdbIdCommand(show.Row.Key, show.OwnImdbText), CancellationToken.None))
            : Task.CompletedTask;

    private async Task SaveAsync<THandler>(ShowRowViewModel show, Func<THandler, Task<Result>> save)
        where THandler : notnull
    {
        try
        {
            var result = await _runner.RunAsync<THandler, Result>(h => Task.Run(() => save(h))).ConfigureAwait(true);
            if (result.IsFailure)
            {
                _toasts.Show(ToastKind.Error, show.Row.DisplayTitle, result.Error!.Message);
                return;
            }

            _toasts.Show(ToastKind.Success, show.Row.DisplayTitle, Strings.Completeness_Saved);
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving a decision for {Show} failed", show.Row.DisplayTitle);
            _toasts.Show(ToastKind.Error, Strings.Completeness_Title, ex.Message);
        }
    }

    [RelayCommand]
    private Task ToggleIgnoreShowAsync() =>
        SelectedShow is { } show ? IgnoreAsync(new SetSeriesIgnoreCommand(show.Row.Key, !show.Row.IsIgnored)) : Task.CompletedTask;

    [RelayCommand]
    private Task IgnoreSeasonAsync(SeasonGap? season) =>
        SelectedShow is { } show && season is not null ? IgnoreAsync(new SetSeriesIgnoreCommand(show.Row.Key, true, season.Season)) : Task.CompletedTask;

    [RelayCommand]
    private Task IgnoreEpisodeAsync(EpisodeGap? episode) =>
        SelectedShow is { } show && episode is not null
            ? IgnoreAsync(new SetSeriesIgnoreCommand(show.Row.Key, true, episode.Season, episode.Number))
            : Task.CompletedTask;

    [RelayCommand]
    private Task RestoreIgnoreAsync(GapIgnore? ignore) =>
        SelectedShow is { } show && ignore is not null
            ? IgnoreAsync(new SetSeriesIgnoreCommand(show.Row.Key, false, ignore.Season, ignore.Scope == GapIgnoreScope.Episode ? ignore.Episode : null))
            : Task.CompletedTask;

    private async Task IgnoreAsync(SetSeriesIgnoreCommand command)
    {
        try
        {
            await _runner.RunAsync<SetSeriesIgnoreHandler, bool>(async h =>
            {
                await h.HandleAsync(command, CancellationToken.None).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving an ignore decision failed");
            _toasts.Show(ToastKind.Error, Strings.Completeness_Title, ex.Message);
        }
    }
}

/// <summary>One show in the completeness list, with the display texts of its row and of the detail panel.</summary>
public sealed class ShowRowViewModel
{
    /// <summary>Initializes a new instance of the <see cref="ShowRowViewModel"/> class.</summary>
    /// <param name="row">The row.</param>
    /// <param name="firstService">The name of the service asked first — named for a show no service answers yet.</param>
    public ShowRowViewModel(ShowCompletenessRow row, string? firstService = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        Row = row;
        var culture = CultureInfo.CurrentCulture;
        // The texts name the service that answers for this show (TVmaze, TMDB …), never a fixed one.
        ServiceName = row.Source is { } source ? ServiceTexts.Name(source) : firstService ?? Strings.Completeness_AnyService;
        CandidatesHint = string.Format(culture, Strings.Completeness_CandidatesHint, ServiceName);
        LinkHeader = string.Format(culture, Strings.Completeness_LinkHeader, ServiceName);
        LinkPlaceholder = string.Format(culture, Strings.Completeness_LinkPlaceholder, ServiceName);
        NotListedText = string.Format(culture, Strings.Completeness_NotListed, ServiceName);
        OwnImdbHint = string.Format(culture, Strings.Completeness_OwnImdbHint, ServiceName);
        NumberingHint = string.Format(culture, Strings.Completeness_NumberingHint, ServiceName);
        TableHint = string.Format(culture, Strings.Completeness_TableHint, ServiceName);
        TableServiceSeason = string.Format(culture, Strings.Completeness_TableTmdbSeason, ServiceName);
        var g = row.Gaps;
        StatusText = row.HasReference ? DisplayFormat.Enum("ShowStatus", row.Status)
            : row.NeedsNewCheck ? Strings.TmdbAge_StatusCheckAgain
            : DisplayFormat.Enum("MatchState", row.MatchState);
        HaveCount = g.IsLocalOnly ? row.OwnedFiles : g.OwnedAiredEpisodes;
        AiredCount = g.IsLocalOnly ? null : g.AiredEpisodes;
        MissingText = row.NumberingMayDiffer
            ? $"{BuildMissingText(g, culture)} · {Strings.Completeness_NumberingShort}"
            : BuildMissingText(g, culture);
        DetailNumbering = row.NumberingMayDiffer ? string.Format(culture, Strings.Completeness_NumberingDetail, ServiceName) : null;
        NextText = row.Next is { } next ? NextEpisodeText(next, culture) : string.Empty;
        NeedsAttention = row.MatchState is ShowMatchState.NeedsConfirmation || !g.IsComplete || row.NeedsNewCheck;

        DetailStatus = row.HasReference
            ? string.Format(culture, Strings.Completeness_DetailStatus, DisplayFormat.Enum("ShowStatus", row.Status), Date(row.FirstAirDate, culture), Date(row.LastAirDate, culture))
            : row.MatchState == ShowMatchState.Unchecked ? string.Empty : DisplayFormat.Enum("MatchState", row.MatchState);
        DetailChecked = row.CheckedAtUtc is { } checkedAt
            ? string.Format(culture, Strings.Completeness_DetailChecked, checkedAt.ToLocalTime().ToString("g", culture))
            : row.DataRemovedAtUtc is { } removedAt
                ? string.Format(culture, Strings.TmdbAge_DetailRemoved, removedAt.ToLocalTime().ToString("d", culture))
                : Strings.Completeness_DetailNever;
        DetailError = row.LastError is null ? null : string.Format(culture, Strings.Completeness_DetailError, row.LastError);
        DetailLocal = g.IsLocalOnly ? Strings.Completeness_DetailLocal : null;
        DetailAnnounced = g.AnnouncedEpisodes > 0 ? string.Format(culture, Strings.Completeness_DetailAnnounced, g.AnnouncedEpisodes) : null;
        Title = row.ExternalName is { } name && !string.Equals(name, row.Key.ShowTitle, StringComparison.OrdinalIgnoreCase)
            ? $"{row.DisplayTitle} — {name}"
            : row.DisplayTitle;
        Seasons = row.Seasons.Select(s => new SeasonItem(s, g.IsLocalOnly, culture)).ToList();
        NewSeasons = g.NewSeasons.Select(s => new SeasonGapItem(s, culture)).ToList();
        MissingSeasons = g.MissingSeasons.Select(s => new SeasonGapItem(s, culture)).ToList();
        MissingEpisodes = g.MissingEpisodes.Select(e => new EpisodeItem(e, culture)).ToList();
        InDoubleFile = g.ProbablyInDoubleFile.Select(e => new EpisodeItem(e, culture)).ToList();
        Ignores = row.Ignores.Select(i => new IgnoreItem(i)).ToList();
        Candidates = row.Candidates.Select(c => new CandidateItem(c, culture)).ToList();

        // Best = fewest missing episodes (13 of 13 beats 13 of 26), then fewest unplaced files; suggested only when better than the current way.
        var current = row.NumberingOptions.FirstOrDefault(o => o.Mode == row.NumberingMode);
        var best = row.NumberingOptions
            .OrderBy(o => o.Aired - o.OwnedAired)
            .ThenBy(o => o.UnplacedFiles)
            .ThenBy(o => o.Mode == row.NumberingMode ? 0 : 1)
            .ThenBy(o => o.Mode)
            .FirstOrDefault();
        var suggested = best is not null && current is not null && best.Aired - best.OwnedAired < current.Aired - current.OwnedAired ? best.Mode : (EpisodeNumberingMode?)null;
        NumberingOptions = row.NumberingOptions.Select(o => new NumberingOptionItem(o, o.Mode == row.NumberingMode, o.Mode == suggested, culture)).ToList();
        NumberingUnplaced = row.UnplacedFiles > 0 ? string.Format(culture, Strings.Completeness_Unplaced, row.UnplacedFiles) : null;
        // Seasons the other folder answers for alone; none yet means both folders still claim the same seasons.
        var ownSeasons = row.Seasons.Select(s => s.Season).ToHashSet();
        SharedText = row.SharedWith.Count == 0
            ? null
            : string.Join(Environment.NewLine, row.SharedWith.Select(f => f.Seasons.Where(s => !ownSeasons.Contains(s)).ToList() is { Count: > 0 } theirs
                ? string.Format(culture, Strings.Completeness_Shared, SeasonList(theirs), f.DisplayTitle, ServiceName)
                : string.Format(culture, Strings.Completeness_SharedOverlap, f.DisplayTitle, ServiceName)));
        var firstSeason = row.Seasons.Count > 0 ? row.Seasons[0].Season : 1;
        TableRows = row.SeasonTable.Count > 0
            ? new ObservableCollection<SeasonTableRowViewModel>(row.SeasonTable.Select(r => new SeasonTableRowViewModel(r)))
            : [new SeasonTableRowViewModel(new SeasonMapping(firstSeason, 1, firstSeason, 1))];
        OwnImdbText = row.OwnerImdbId ?? string.Empty;
    }

    /// <summary>Gets the row.</summary>
    public ShowCompletenessRow Row { get; }

    /// <summary>Gets the name of the service that answers for the show (its page button, the link box, *Not on …*).</summary>
    public string ServiceName { get; }

    /// <summary>Gets the hint above the candidates, naming the service.</summary>
    public string CandidatesHint { get; }

    /// <summary>Gets the line above the link box, naming the service.</summary>
    public string LinkHeader { get; }

    /// <summary>Gets the link box's placeholder, naming the service.</summary>
    public string LinkPlaceholder { get; }

    /// <summary>Gets the text of the button that marks the show as not listed at the service.</summary>
    public string NotListedText { get; }

    /// <summary>Gets the hint of the user's own IMDb id, naming the service.</summary>
    public string OwnImdbHint { get; }

    /// <summary>Gets the hint of the episode numbering, naming the service.</summary>
    public string NumberingHint { get; }

    /// <summary>Gets the hint of the season table, naming the service.</summary>
    public string TableHint { get; }

    /// <summary>Gets the season table's "= … season" label, naming the service.</summary>
    public string TableServiceSeason { get; }

    /// <summary>Gets the title (with the TMDB name when it differs).</summary>
    public string Title { get; }

    /// <summary>Gets the status column.</summary>
    public string StatusText { get; }

    /// <summary>Gets the episodes present (aired ones, or the files of a show without TMDB data) — its own column, so it sorts by itself.</summary>
    public int HaveCount { get; }

    /// <summary>Gets the aired episodes, or <see langword="null"/> for a show without TMDB data.</summary>
    public int? AiredCount { get; }

    /// <summary>Gets the "missing" column.</summary>
    public string MissingText { get; }

    /// <summary>Gets the "next episode" column.</summary>
    public string NextText { get; }

    /// <summary>Gets a value indicating whether the row needs the user's attention.</summary>
    public bool NeedsAttention { get; }

    /// <summary>Gets the status line of the detail panel.</summary>
    public string DetailStatus { get; }

    /// <summary>Gets the "checked" line.</summary>
    public string DetailChecked { get; }

    /// <summary>Gets the error line.</summary>
    public string? DetailError { get; }

    /// <summary>Gets the local-check note.</summary>
    public string? DetailLocal { get; }

    /// <summary>Gets the note that the files are probably numbered differently from TMDB.</summary>
    public string? DetailNumbering { get; }

    /// <summary>Gets the announced-episodes line.</summary>
    public string? DetailAnnounced { get; }

    /// <summary>Gets the seasons.</summary>
    public IReadOnlyList<SeasonItem> Seasons { get; }

    /// <summary>Gets the new seasons.</summary>
    public IReadOnlyList<SeasonGapItem> NewSeasons { get; }

    /// <summary>Gets the missing seasons.</summary>
    public IReadOnlyList<SeasonGapItem> MissingSeasons { get; }

    /// <summary>Gets the missing episodes.</summary>
    public IReadOnlyList<EpisodeItem> MissingEpisodes { get; }

    /// <summary>Gets the episodes probably inside double-length files.</summary>
    public IReadOnlyList<EpisodeItem> InDoubleFile { get; }

    /// <summary>Gets the user's ignore entries.</summary>
    public IReadOnlyList<IgnoreItem> Ignores { get; }

    /// <summary>Gets the candidates waiting for the user.</summary>
    public IReadOnlyList<CandidateItem> Candidates { get; }

    /// <summary>Gets what each numbering mode finds.</summary>
    public IReadOnlyList<NumberingOptionItem> NumberingOptions { get; }

    /// <summary>Gets a value indicating whether the numbering can be chosen (reference data downloaded).</summary>
    public bool HasNumbering => NumberingOptions.Count > 0;

    /// <summary>Gets the note on files the chosen numbering cannot place.</summary>
    public string? NumberingUnplaced { get; }

    /// <summary>Gets the note on other folders linked to the same TMDB show.</summary>
    public string? SharedText { get; }

    /// <summary>Gets the editable season table (one suggested row when the user has none yet).</summary>
    public ObservableCollection<SeasonTableRowViewModel> TableRows { get; }

    /// <summary>Gets or sets the IMDb id the user types.</summary>
    public string OwnImdbText { get; set; }

    /// <summary>Gets a value indicating whether the user can choose the show (candidates, link, not listed).</summary>
    public bool CanChooseMatch => Row.MatchState is ShowMatchState.NeedsConfirmation or ShowMatchState.NotFound;

    /// <summary>Gets a value indicating whether a TMDB page exists.</summary>
    public bool HasReferencePage => Row.ReferencePage is not null;

    /// <summary>Gets a value indicating whether an IMDb page exists.</summary>
    public bool HasImdbPage => Row.ImdbPage is not null;

    /// <summary>Gets the ignore-show button text.</summary>
    public string IgnoreShowText => Row.IsIgnored ? Strings.Completeness_UnignoreShow : Strings.Completeness_IgnoreShow;

    /// <inheritdoc />
    public override string ToString() => Row.DisplayTitle;

    /// <summary>Adds a table row after the last one (same seasons, the next episode).</summary>
    public void AddTableRow()
    {
        var last = TableRows.LastOrDefault();
        TableRows.Add(last is null
            ? new SeasonTableRowViewModel(new SeasonMapping(1, 1, 1, 1))
            : new SeasonTableRowViewModel { LocalSeason = last.LocalSeason, LocalFromEpisode = string.Empty, ReferenceSeason = last.ReferenceSeason, ReferenceFromEpisode = "1" });
    }

    /// <summary>Reads the edited season table.</summary>
    /// <param name="table">The rows, when every field is a whole number ≥ 1.</param>
    /// <returns><see langword="true"/> when the table could be read.</returns>
    public bool TryReadTable(out IReadOnlyList<SeasonMapping> table)
    {
        var rows = new List<SeasonMapping>();
        foreach (var row in TableRows)
        {
            if (!row.TryRead(out var mapping))
            {
                table = [];
                return false;
            }

            rows.Add(mapping);
        }

        table = rows;
        return rows.Count > 0;
    }

    private static string BuildMissingText(SeriesGaps g, CultureInfo culture)
    {
        if (g.IsComplete)
        {
            return g.AiredEpisodes == 0 && !g.IsLocalOnly ? string.Empty : g.IsLocalOnly ? string.Empty : Strings.Completeness_GapComplete;
        }

        var parts = new List<string>();
        if (g.NewSeasons.Count > 0)
        {
            parts.Add(string.Format(culture, Strings.Completeness_GapNew, SeasonList(g.NewSeasons.Select(s => s.Season))));
        }

        if (g.MissingSeasons.Count > 0)
        {
            parts.Add(string.Format(culture, Strings.Completeness_GapSeasons, SeasonList(g.MissingSeasons.Select(s => s.Season))));
        }

        if (g.MissingEpisodes.Count > 0)
        {
            parts.Add(string.Format(culture, Strings.Completeness_GapEpisodes, g.MissingEpisodes.Count));
        }

        var text = string.Join(" · ", parts);
        return g.IsLocalOnly ? string.Format(culture, Strings.Completeness_GapLocal, text) : text;
    }

    /// <summary>Formats season numbers compactly: <c>S02–S04, S06</c>.</summary>
    /// <param name="seasons">Season numbers.</param>
    /// <returns>The text.</returns>
    public static string SeasonList(IEnumerable<int> seasons)
    {
        var sorted = seasons.Order().ToList();
        var parts = new List<string>();
        for (var i = 0; i < sorted.Count;)
        {
            var j = i;
            while (j + 1 < sorted.Count && sorted[j + 1] == sorted[j] + 1)
            {
                j++;
            }

            parts.Add(j > i ? FormattableString.Invariant($"S{sorted[i]:00}–S{sorted[j]:00}") : FormattableString.Invariant($"S{sorted[i]:00}"));
            i = j + 1;
        }

        return string.Join(", ", parts);
    }

    private static string NextEpisodeText(NextEpisodeInfo next, CultureInfo culture)
    {
        var code = FormattableString.Invariant($"S{next.Season:00}E{next.Number:00}");
        return next.AirDate is { } date
            ? string.Format(culture, Strings.Completeness_NextOn, code, date.ToString("d", culture))
            : string.Format(culture, Strings.Completeness_NextNoDate, code);
    }

    private static string Date(DateOnly? date, CultureInfo culture) => date?.ToString("d", culture) ?? Strings.Common_None;
}

/// <summary>A season line of the detail panel.</summary>
public sealed class SeasonItem(SeasonLine line, bool localOnly, CultureInfo culture)
{
    /// <summary>Gets the line text.</summary>
    public string Text { get; } = localOnly || line.AiredEpisodes == 0
        ? string.Format(culture, Strings.Completeness_SeasonLineLocal, line.Season, line.OwnedEpisodes)
        : string.Format(culture, Strings.Completeness_SeasonLine, line.Season, Math.Min(line.OwnedEpisodes, line.AiredEpisodes), line.AiredEpisodes);

    /// <summary>Gets a value indicating whether something of the season is missing.</summary>
    public bool HasGaps { get; } = line.Missing.Count > 0 && !line.IsIgnored;

    /// <summary>Gets the missing episode codes.</summary>
    public string MissingCodes { get; } = string.Join(" ", line.Missing.Select(m => m.Code));
}

/// <summary>A missing (or new) season of the detail panel.</summary>
public sealed class SeasonGapItem(SeasonGap gap, CultureInfo culture)
{
    /// <summary>Gets the gap.</summary>
    public SeasonGap Gap { get; } = gap;

    /// <summary>Gets the line text.</summary>
    public string Text { get; } = gap.AiredEpisodes > 0
        ? string.Format(culture, Strings.Completeness_SeasonGapLine, gap.Season, gap.AiredEpisodes, gap.FirstAirDate?.ToString("d", culture) ?? Strings.Common_None)
        : string.Format(culture, Strings.Completeness_SeasonGapLocal, gap.Season);
}

/// <summary>A missing episode of the detail panel.</summary>
public sealed class EpisodeItem(EpisodeGap gap, CultureInfo culture)
{
    /// <summary>Gets the gap.</summary>
    public EpisodeGap Gap { get; } = gap;

    /// <summary>Gets the line text.</summary>
    public string Text { get; } = string.Format(culture, Strings.Completeness_EpisodeLine, gap.Code,
        string.Join(" · ", new[] { gap.Name, gap.AirDate?.ToString("d", culture) }.Where(t => !string.IsNullOrWhiteSpace(t))));
}

/// <summary>An ignore entry of the detail panel.</summary>
public sealed class IgnoreItem(GapIgnore ignore)
{
    /// <summary>Gets the entry.</summary>
    public GapIgnore Ignore { get; } = ignore;

    /// <summary>Gets the line text.</summary>
    public string Text { get; } = ignore.Scope == GapIgnoreScope.Season
        ? string.Format(CultureInfo.CurrentCulture, Strings.Completeness_IgnoredSeason, ignore.Season)
        : FormattableString.Invariant($"S{ignore.Season:00}E{ignore.Episode:00}");
}

/// <summary>A numbering mode of the detail panel with what it finds.</summary>
public sealed class NumberingOptionItem(NumberingOption option, bool isInUse, bool isBest, CultureInfo culture)
{
    /// <summary>Gets the mode.</summary>
    public EpisodeNumberingMode Mode { get; } = option.Mode;

    /// <summary>Gets a value indicating whether the mode is in use.</summary>
    public bool IsInUse { get; } = isInUse;

    /// <summary>Gets the line text, e.g. <c>Episode titles — 120 of 120 · best match</c>.</summary>
    public string Text { get; } = string.Join(" · ", new[]
    {
        string.Format(culture, Strings.Completeness_OptionLine, DisplayFormat.Enum(nameof(EpisodeNumberingMode), option.Mode), option.OwnedAired, option.Aired),
        option.UnplacedFiles > 0 ? string.Format(culture, Strings.Completeness_OptionUnplaced, option.UnplacedFiles) : null,
        isBest ? Strings.Completeness_OptionBest : null,
        isInUse ? Strings.Completeness_OptionInUse : null,
    }.Where(t => t is not null));
}

/// <summary>An editable row of the season table (text fields; read on save).</summary>
public sealed class SeasonTableRowViewModel
{
    /// <summary>Initializes a new instance of the <see cref="SeasonTableRowViewModel"/> class (empty row).</summary>
    public SeasonTableRowViewModel()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="SeasonTableRowViewModel"/> class.</summary>
    /// <param name="mapping">A stored row.</param>
    public SeasonTableRowViewModel(SeasonMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        LocalSeason = mapping.LocalSeason.ToString(CultureInfo.CurrentCulture);
        LocalFromEpisode = mapping.LocalFromEpisode.ToString(CultureInfo.CurrentCulture);
        ReferenceSeason = mapping.ReferenceSeason.ToString(CultureInfo.CurrentCulture);
        ReferenceFromEpisode = mapping.ReferenceFromEpisode.ToString(CultureInfo.CurrentCulture);
    }

    /// <summary>Gets or sets the season in the file names.</summary>
    public string LocalSeason { get; set; } = string.Empty;

    /// <summary>Gets or sets the first episode in the file names.</summary>
    public string LocalFromEpisode { get; set; } = string.Empty;

    /// <summary>Gets or sets the TMDB season.</summary>
    public string ReferenceSeason { get; set; } = string.Empty;

    /// <summary>Gets or sets the TMDB episode of the row's first file.</summary>
    public string ReferenceFromEpisode { get; set; } = string.Empty;

    /// <summary>Reads the row.</summary>
    /// <param name="mapping">The row, when every field is a whole number ≥ 1.</param>
    /// <returns><see langword="true"/> when the row could be read.</returns>
    public bool TryRead(out SeasonMapping mapping)
    {
        if (Number(LocalSeason) is { } localSeason && Number(LocalFromEpisode) is { } localFrom && Number(ReferenceSeason) is { } referenceSeason &&
            Number(ReferenceFromEpisode) is { } referenceFrom)
        {
            mapping = new SeasonMapping(localSeason, localFrom, referenceSeason, referenceFrom);
            return true;
        }

        mapping = new SeasonMapping(0, 0, 0, 0);
        return false;
    }

    private static int? Number(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var value) && value >= 1 ? value : null;
}

/// <summary>A candidate of the detail panel.</summary>
public sealed class CandidateItem(LinkCandidate candidate, CultureInfo culture)
{
    /// <summary>Gets the candidate.</summary>
    public LinkCandidate Candidate { get; } = candidate;

    /// <summary>Gets the line text.</summary>
    public string Text { get; } = string.Format(culture, Strings.Completeness_CandidateLine, candidate.Name,
        candidate.Year?.ToString(culture) ?? Strings.Common_None, candidate.Similarity);
}
