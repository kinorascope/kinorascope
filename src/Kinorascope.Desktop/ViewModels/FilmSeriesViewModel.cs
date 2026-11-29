using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Reports;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Application.OnlineServices;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>What the film series page lists.</summary>
public enum FilmSeriesFilter
{
    /// <summary>Series with missing films.</summary>
    WithGaps = 0,

    /// <summary>Every series with an owned film.</summary>
    All = 1,

    /// <summary>Series without missing films.</summary>
    Complete = 2,

    /// <summary>Series with films not released yet.</summary>
    Upcoming = 3,

    /// <summary>Films whose TMDB match waits for the user.</summary>
    ToConfirm = 4,

    /// <summary>Series the user ignores.</summary>
    Ignored = 5,
}

/// <summary>
/// Page <i>Film series</i>: the films of a series that are missing, from
/// TMDB collections. <i>Check films</i> runs in the background (cancellable, keeps what it found; the films' ids from Plex when found);
/// the user confirms uncertain matches, links a film, says which of their films a missing one is (<i>I have it…</i>) or that a matched
/// one is not (<i>Not this film</i>), ignores a series or a film.
/// </summary>
public sealed partial class FilmSeriesViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly ActivityBoard _activities;
    private readonly DataChangeHub _changes;
    private readonly ILogger<FilmSeriesViewModel> _logger;
    private readonly OnlineServiceRegistry _services;
    private FilmSeriesOverview? _overview;
    private CancellationTokenSource? _checkCancellation;
    private FilmPartRow? _picking;

    /// <summary>Initializes a new instance of the <see cref="FilmSeriesViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="dialogs">Dialogs (links, export folder).</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="activities">What runs now (the notification-area panel).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="changes">Tells the other pages when a check changed the data.</param>
    /// <param name="services">The online services: whether the ones the page needs are turned on.</param>
    public FilmSeriesViewModel(
        UseCaseRunner runner, DialogService dialogs, ToastService toasts, ActivityBoard activities, DataChangeHub changes, ILogger<FilmSeriesViewModel> logger,
        OnlineServiceRegistry services)
    {
        _runner = runner;
        _dialogs = dialogs;
        _toasts = toasts;
        _activities = activities;
        _changes = changes;
        _logger = logger;
        _services = services;
        SelectedFilter = Filters[0];
    }

    private void ShowFeatureState()
    {
        IsFeatureOn = _services.State(AppFeature.FilmSeries) == FeatureState.Available;
        FeatureOffText = IsFeatureOn ? string.Empty : string.Format(CultureInfo.CurrentCulture, Strings.Services_PageOff,
            ServiceTexts.Feature(AppFeature.FilmSeries), ServiceTexts.Names(_services.Contributors(AppFeature.FilmSeries), " / "));
    }

    /// <summary>Gets the filter options.</summary>
    public IReadOnlyList<Option<FilmSeriesFilter>> Filters { get; } =
    [
        new(FilmSeriesFilter.WithGaps, Strings.FilmSeries_FilterGaps),
        new(FilmSeriesFilter.All, Strings.FilmSeries_FilterAll),
        new(FilmSeriesFilter.Complete, Strings.FilmSeries_FilterComplete),
        new(FilmSeriesFilter.Upcoming, Strings.FilmSeries_FilterUpcoming),
        new(FilmSeriesFilter.ToConfirm, Strings.FilmSeries_FilterConfirm),
        new(FilmSeriesFilter.Ignored, Strings.FilmSeries_FilterIgnored),
    ];

    /// <summary>Gets the series of the selected filter.</summary>
    public ObservableCollection<FilmSeriesRow> Series { get; } = [];

    /// <summary>Gets the films waiting for the user.</summary>
    public ObservableCollection<UnresolvedFilmRow> Unresolved { get; } = [];

    /// <summary>Gets the user's films offered by <i>I have it…</i>.</summary>
    public ObservableCollection<FilmChoiceRow> PickChoices { get; } = [];

    /// <summary>Gets or sets the search text of <i>I have it…</i>.</summary>
    [ObservableProperty]
    public partial string PickText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether <i>I have it…</i> finds no film.</summary>
    [ObservableProperty]
    public partial bool HasNoChoices { get; set; }

    /// <summary>Gets or sets the selected filter.</summary>
    [ObservableProperty]
    public partial Option<FilmSeriesFilter> SelectedFilter { get; set; }

    /// <summary>Gets or sets the selected series.</summary>
    [ObservableProperty]
    public partial FilmSeriesRow? SelectedSeries { get; set; }

    /// <summary>Gets or sets the selected film to confirm.</summary>
    [ObservableProperty]
    public partial UnresolvedFilmRow? SelectedFilm { get; set; }

    /// <summary>Gets or sets a value indicating whether the films to confirm are shown (instead of the series).</summary>
    [ObservableProperty]
    public partial bool IsConfirmView { get; set; }

    /// <summary>Gets or sets the summary line.</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the user's TMDB key is set.</summary>
    [ObservableProperty]
    public partial bool IsSourceConfigured { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the services the page needs are turned on (otherwise it says which to turn on).</summary>
    [ObservableProperty]
    public partial bool IsFeatureOn { get; set; } = true;

    /// <summary>Gets or sets why the page is off and which service to turn on.</summary>
    [ObservableProperty]
    public partial string FeatureOffText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a check runs.</summary>
    [ObservableProperty]
    public partial bool IsChecking { get; set; }

    /// <summary>Gets or sets the check's progress (0–100).</summary>
    [ObservableProperty]
    public partial double CheckProgressValue { get; set; }

    /// <summary>Gets or sets the check's status line.</summary>
    [ObservableProperty]
    public partial string CheckStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the selected filter lists nothing.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    /// <inheritdoc />
    public override Task ActivateAsync() => IsChecking ? Task.CompletedTask : RefreshAsync();

    partial void OnSelectedFilterChanged(Option<FilmSeriesFilter> value) => Fill();

    partial void OnSelectedSeriesChanged(FilmSeriesRow? value) => HaveIt(null);

    partial void OnPickTextChanged(string value) => FillChoices();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            _overview = await _runner.RunAsync<GetFilmSeriesHandler, FilmSeriesOverview>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            var s = _overview.Summary;
            ShowFeatureState();
            IsSourceConfigured = !IsFeatureOn || _overview.SourceConfigured;
            SummaryText = string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_Summary, s.Checked, s.Films, s.Series, s.SeriesWithGaps, s.MissingFilms, s.ToConfirm + s.NotFound) +
                (s.FromServer > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_SummaryPlex, s.FromServer) : string.Empty) +
                (s.FilmsToCheckAgain + s.SeriesToCheckAgain > 0
                    ? string.Format(CultureInfo.CurrentCulture, Strings.TmdbAge_SummaryFilms, s.FilmsToCheckAgain, s.SeriesToCheckAgain)
                    : string.Empty);
            Fill();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the film series failed");
            _toasts.Show(ToastKind.Error, Strings.FilmSeries_Title, ex.Message);
        }
    }

    [RelayCommand]
    private Task CheckAsync() => RunCheckAsync(new CheckFilmSeriesCommand());

    [RelayCommand]
    private Task CheckAllAsync() => RunCheckAsync(new CheckFilmSeriesCommand(CheckAll: true));

    [RelayCommand]
    private void CancelCheck() => _checkCancellation?.Cancel();

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        try
        {
            var format = CsvFormat.ForCulture(CultureInfo.CurrentCulture);
            var result = await _runner.RunAsync<ExportFilmSeriesCsvHandler, ExportResult>(h => Task.Run(() => h.HandleAsync(CancellationToken.None, format))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Export_Title, string.Format(CultureInfo.CurrentCulture, Strings.Export_Done, result.Rows, result.MainFile));
            _dialogs.OpenInExplorer(result.MainFile);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Film series export failed");
            _toasts.Show(ToastKind.Error, Strings.Export_Title, ex.Message);
        }
    }

    [RelayCommand]
    private void OpenSeriesPage()
    {
        if (SelectedSeries is { Page: { } page })
        {
            _dialogs.OpenWebPage(page);
        }
    }

    [RelayCommand]
    private Task IgnoreSeriesAsync() => SelectedSeries is { } series ? IgnoreAsync(new SetFilmSeriesIgnoreCommand(series.Line.Service, series.Line.CollectionId, !series.Line.IsIgnored)) : Task.CompletedTask;

    [RelayCommand]
    private Task IgnoreFilmAsync(FilmPartRow? part) =>
        part is null ? Task.CompletedTask : IgnoreAsync(new SetFilmSeriesIgnoreCommand(part.Service, part.CollectionId, part.Part.State != FilmPartState.Ignored, part.Part.Part.Id));

    [RelayCommand]
    private Task ConfirmAsync(FilmCandidateRow? candidate) =>
        SelectedFilm is { } film && candidate is not null
            ? DecideAsync(new DecideFilmMatchCommand(film.Film.FilmKey, FilmMatchChoice.Confirm, candidate.Candidate.Id), film.Title)
            : Task.CompletedTask;

    [RelayCommand]
    private Task UseLinkAsync() =>
        SelectedFilm is { } film ? DecideAsync(new DecideFilmMatchCommand(film.Film.FilmKey, FilmMatchChoice.UseLink, Link: film.LinkText), film.Title) : Task.CompletedTask;

    [RelayCommand]
    private Task NotListedAsync() =>
        SelectedFilm is { } film ? DecideAsync(new DecideFilmMatchCommand(film.Film.FilmKey, FilmMatchChoice.NotListed), film.Title) : Task.CompletedTask;

    [RelayCommand]
    private Task SearchAgainAsync() =>
        SelectedFilm is { } film ? DecideAsync(new DecideFilmMatchCommand(film.Film.FilmKey, FilmMatchChoice.Reset), film.Title) : Task.CompletedTask;

    /// <summary><i>Not this film</i> on an owned film of a series.</summary>
    [RelayCommand]
    private Task NotThisFilmAsync(OwnedFilmRow? film) =>
        film is null ? Task.CompletedTask : DecideAsync(new DecideFilmMatchCommand(film.Film.FilmKey, FilmMatchChoice.Reject), film.Title);

    /// <summary>Opens (or closes) <i>I have it…</i> under a missing film.</summary>
    [RelayCommand]
    private void HaveIt(FilmPartRow? part)
    {
        var open = part is not null && !ReferenceEquals(part, _picking);
        if (_picking is { } previous)
        {
            previous.IsPicking = false;
        }

        _picking = open ? part : null;
        if (_picking is { } picking)
        {
            picking.IsPicking = true;
        }

        PickText = string.Empty;
        FillChoices();
    }

    /// <summary><i>This one</i>: the chosen film of the user is the series' film — their decision.</summary>
    [RelayCommand]
    private Task PickAsync(FilmChoiceRow? choice) =>
        _picking is { } part && choice is not null
            ? DecideAsync(new DecideFilmMatchCommand(choice.Film.FilmKey, FilmMatchChoice.Confirm, part.Part.Part.Id), choice.Title)
            : Task.CompletedTask;

    [RelayCommand]
    private void SearchTmdb()
    {
        if (SelectedFilm is { } film)
        {
            _dialogs.OpenWebPage(film.SearchPage);
        }
    }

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

        await RunCheckAsync(new CheckFilmSeriesCommand(), automatic: true).ConfigureAwait(true);
    }

    private async Task RunCheckAsync(CheckFilmSeriesCommand command, bool automatic = false)
    {
        if (IsChecking)
        {
            return;
        }

        IsChecking = true;
        CheckProgressValue = 0;
        CheckStatus = Strings.FilmSeries_Checking;
        _checkCancellation = new CancellationTokenSource();
        using var activity = _activities.Begin(ActivityKind.FilmSeriesCheck);
        var progress = new Progress<FilmSeriesCheckProgress>(p =>
        {
            CheckProgressValue = p.Total == 0 ? 100 : 100.0 * p.Processed / p.Total;
            CheckStatus = p.Current is null ? Strings.FilmSeries_Checking
                : string.Format(CultureInfo.CurrentCulture, p.Step == FilmSeriesCheckStep.Films ? Strings.FilmSeries_ProgressFilms : Strings.FilmSeries_ProgressSeries,
                    p.Processed + 1, p.Total, p.Current);
            activity.Report(CheckStatus, CheckProgressValue / 100);
        });

        try
        {
            var token = _checkCancellation.Token;
            var result = await _runner.RunAsync<CheckFilmSeriesHandler, Result<FilmSeriesCheckReport>>(h => Task.Run(() => h.HandleAsync(command, progress, token), token))
                .ConfigureAwait(true);
            if (result.IsFailure)
            {
                if (automatic && result.Error!.Code is CheckFilmSeriesHandler.NoKeyCode or MetadataSources.NoServiceCode)
                {
                    _logger.LogInformation("The film series check after the sync is skipped: {Error}", result.Error.Message);
                }
                else
                {
                    _toasts.Show(ToastKind.Error, Strings.FilmSeries_Title, result.Error!.Message);
                }
            }
            else if (automatic && result.Value.Checked == 0)
            {
                _logger.LogInformation("The film series check after the sync found nothing new");
            }
            else
            {
                var r = result.Value;
                _toasts.Show(r.Failed > 0 ? ToastKind.Warning : ToastKind.Success, Strings.FilmSeries_Title,
                    string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_CheckDone, r.Checked, r.Matched, r.NeedsConfirmation, r.NotFound, r.Failed, r.SeriesRead) +
                    (r.FromServer > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_CheckDonePlex, r.FromServer) : string.Empty));
            }
        }
        catch (OperationCanceledException)
        {
            _toasts.Show(ToastKind.Warning, Strings.FilmSeries_Title, Strings.FilmSeries_CheckCancelled);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Film series check failed");
            _toasts.Show(ToastKind.Error, Strings.FilmSeries_Title, ex.Message);
        }
        finally
        {
            IsChecking = false;
            _checkCancellation.Dispose();
            _checkCancellation = null;
            await RefreshAsync().ConfigureAwait(true);
            _changes.Notify("film series check");
        }
    }

    private async Task IgnoreAsync(SetFilmSeriesIgnoreCommand command)
    {
        var result = await _runner.RunAsync<SetFilmSeriesIgnoreHandler, Result>(h => h.HandleAsync(command, CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Strings.FilmSeries_Title, result.Error!.Message);
            return;
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    private async Task DecideAsync(DecideFilmMatchCommand command, string title)
    {
        var result = await _runner.RunAsync<DecideFilmMatchHandler, Result>(h => h.HandleAsync(command, CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Strings.FilmSeries_Title, result.Error!.Message);
            return;
        }

        _toasts.Show(ToastKind.Success, Strings.FilmSeries_Title, string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_Decided, title));
        await RefreshAsync().ConfigureAwait(true);
    }

    private void FillChoices()
    {
        PickChoices.Clear();
        if (_picking is { } part && _overview?.Films is { } films)
        {
            foreach (var film in FilmChoices.Rank(films, part.Part.Part.Title, part.Part.Part.ReleaseDate?.Year, PickText))
            {
                PickChoices.Add(new FilmChoiceRow(film));
            }
        }

        HasNoChoices = _picking is not null && PickChoices.Count == 0;
    }

    private void Fill()
    {
        _picking = null;
        var filter = SelectedFilter?.Value ?? FilmSeriesFilter.WithGaps;
        IsConfirmView = filter == FilmSeriesFilter.ToConfirm;
        var selectedSeries = SelectedSeries?.Line.CollectionId;
        var selectedFilm = SelectedFilm?.Film.FilmKey;
        Series.Clear();
        Unresolved.Clear();
        if (_overview is null)
        {
            IsEmpty = true;
            return;
        }

        foreach (var line in _overview.Series.Where(line => filter switch
                 {
                     FilmSeriesFilter.WithGaps => line.HasGaps,
                     FilmSeriesFilter.Complete => !line.IsIgnored && line.Missing == 0,
                     FilmSeriesFilter.Upcoming => !line.IsIgnored && line.Upcoming > 0,
                     FilmSeriesFilter.Ignored => line.IsIgnored,
                     FilmSeriesFilter.All => !line.IsIgnored,
                     _ => false,
                 }))
        {
            Series.Add(new FilmSeriesRow(line));
        }

        if (IsConfirmView)
        {
            foreach (var film in _overview.Unresolved)
            {
                Unresolved.Add(new UnresolvedFilmRow(film));
            }
        }

        SelectedSeries = Series.FirstOrDefault(row => row.Line.CollectionId == selectedSeries) ?? Series.FirstOrDefault();
        SelectedFilm = Unresolved.FirstOrDefault(row => row.Film.FilmKey == selectedFilm) ?? Unresolved.FirstOrDefault();
        IsEmpty = IsConfirmView ? Unresolved.Count == 0 : Series.Count == 0;
    }
}

/// <summary>One film series in the list.</summary>
/// <param name="line">The series.</param>
public sealed class FilmSeriesRow(FilmSeriesLine line)
{
    /// <summary>Gets the series.</summary>
    public FilmSeriesLine Line { get; } = line;

    /// <summary>Gets the name.</summary>
    public string Name { get; } = line.Name;

    /// <summary>Gets <c>owned / counted</c>.</summary>
    public string HaveText { get; } = string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_Have, line.Owned, line.Counted);

    /// <summary>Gets how many of the series' films are present (its own column —: sort by either number).</summary>
    public int HaveCount { get; } = line.Owned;

    /// <summary>Gets how many of the series' films are released.</summary>
    public int ReleasedCount { get; } = line.Counted;

    /// <summary>Gets the missing films' titles.</summary>
    public string MissingText { get; } = string.Join(", ", line.Parts.Where(part => part.State == FilmPartState.Missing).Select(part => FilmPartRow.TitleOf(part.Part)));

    /// <summary>Gets how many films are not released yet, or an empty text.</summary>
    public string UpcomingText { get; } = line.Upcoming > 0 ? line.Upcoming.ToString(CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>Gets a value indicating whether the series has gaps.</summary>
    public bool HasGaps { get; } = line.HasGaps;

    /// <summary>Gets the ignore button's text.</summary>
    public string IgnoreText { get; } = line.IsIgnored ? Strings.FilmSeries_ShowSeries : Strings.FilmSeries_IgnoreSeries;

    /// <summary>Gets the films.</summary>
    public IReadOnlyList<FilmPartRow> Parts { get; } = [.. line.Parts.Select(part => new FilmPartRow(part, line.Service, line.CollectionId))];

    /// <summary>Gets the series' page at its service, or <see langword="null"/>.</summary>
    public Uri? Page { get; } = ServicePages.Series(line.Service, line.CollectionId);
}

/// <summary>One film of a series in the detail panel.</summary>
/// <param name="part">The film.</param>
/// <param name="service">Its series' service.</param>
/// <param name="collectionId">Its series.</param>
public sealed partial class FilmPartRow(FilmSeriesPart part, ServiceId service, string collectionId) : ObservableObject
{
    /// <summary>Gets the film.</summary>
    public FilmSeriesPart Part { get; } = part;

    /// <summary>Gets the series' service.</summary>
    public ServiceId Service { get; } = service;

    /// <summary>Gets the series.</summary>
    public string CollectionId { get; } = collectionId;

    /// <summary>Gets <c>Title (year)</c>.</summary>
    public string Title { get; } = TitleOf(part.Part);

    /// <summary>Gets what it is for the user.</summary>
    public string StateText { get; } = part.State switch
    {
        FilmPartState.Owned => Strings.FilmSeries_StateOwned,
        FilmPartState.Missing => Strings.FilmSeries_StateMissing,
        FilmPartState.Upcoming => Strings.FilmSeries_StateUpcoming,
        _ => Strings.FilmSeries_StateIgnored,
    };

    /// <summary>Gets a value indicating whether the film is owned.</summary>
    public bool IsOwned { get; } = part.State == FilmPartState.Owned;

    /// <summary>Gets a value indicating whether the film is missing.</summary>
    public bool IsMissing { get; } = part.State == FilmPartState.Missing;

    /// <summary>Gets a value indicating whether the film is upcoming or ignored.</summary>
    public bool IsOther { get; } = part.State is FilmPartState.Upcoming or FilmPartState.Ignored;

    /// <summary>Gets the user's films matched to it (with <i>Not this film</i>).</summary>
    public IReadOnlyList<OwnedFilmRow> Owners { get; } = [.. part.Films.Select(film => new OwnedFilmRow(film))];

    /// <summary>Gets the question of <i>I have it…</i>.</summary>
    public string PickTitle { get; } = string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_PickTitle, TitleOf(part.Part));

    /// <summary>Gets or sets a value indicating whether <i>I have it…</i> is open under this film.</summary>
    [ObservableProperty]
    public partial bool IsPicking { get; set; }

    /// <summary>Gets a value indicating whether the film can be ignored or shown again (missing or ignored films).</summary>
    public bool CanToggleIgnore { get; } = part.State is FilmPartState.Missing or FilmPartState.Ignored;

    /// <summary>Gets the ignore button's text.</summary>
    public string IgnoreText { get; } = part.State == FilmPartState.Ignored ? Strings.FilmSeries_ShowFilm : Strings.FilmSeries_IgnoreFilm;

    /// <summary>Returns <c>Title (year)</c>, or <c>Title (—)</c> without a date.</summary>
    /// <param name="part">The film.</param>
    /// <returns>The text.</returns>
    public static string TitleOf(SeriesPart part) =>
        $"{part.Title} ({part.ReleaseDate?.Year.ToString(CultureInfo.InvariantCulture) ?? "—"})";
}

/// <summary>One of the user's films matched to a film of a series: <c>title (year) · libraries · source</c>.</summary>
/// <param name="film">The film.</param>
public sealed class OwnedFilmRow(OwnedPartFilm film)
{
    /// <summary>Gets the film.</summary>
    public OwnedPartFilm Film { get; } = film;

    /// <summary>Gets <c>Title (year)</c>.</summary>
    public string Title { get; } = film.Year is { } year ? $"{film.Title} ({year})" : film.Title;

    /// <summary>Gets <c>Title (year) · libraries · source</c>.</summary>
    public string Text { get; } = string.Join(" · ", new[]
    {
        film.Year is { } y ? $"{film.Title} ({y})" : film.Title,
        string.Join(", ", film.Libraries),
        film.Source switch
        {
            LinkSource.MediaServer => Strings.FilmSeries_SourcePlex,
            LinkSource.Owner => Strings.FilmSeries_SourceOwner,
            _ => string.Empty,
        },
    }.Where(text => text.Length > 0));
}

/// <summary>One of the user's films in <i>I have it…</i>: title, libraries and its match now.</summary>
/// <param name="film">The film.</param>
public sealed class FilmChoiceRow(FilmChoice film)
{
    /// <summary>Gets the film.</summary>
    public FilmChoice Film { get; } = film;

    /// <summary>Gets <c>Title (year)</c>.</summary>
    public string Title { get; } = film.Year is { } year ? $"{film.Title} ({year})" : film.Title;

    /// <summary>Gets <c>libraries · match</c>.</summary>
    public string DetailText { get; } = string.Join(" · ", string.Join(", ", film.Libraries), film.State switch
    {
        ShowMatchState.Matched or ShowMatchState.Confirmed => film.ExternalTitle is { } title
            ? string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_ChoiceNow, title)
            : Strings.TmdbAge_ChoiceCheckAgain, // its TMDB data was removed (too old): the next check reads it again
        ShowMatchState.NeedsConfirmation => Strings.FilmSeries_StateToConfirm,
        ShowMatchState.NotFound => Strings.FilmSeries_StateNotFound,
        ShowMatchState.NotListed => Strings.FilmSeries_StateNotListed,
        _ => Strings.FilmSeries_StateNotChecked,
    });
}

/// <summary>A film waiting for the user's TMDB decision.</summary>
/// <param name="film">The film.</param>
public sealed partial class UnresolvedFilmRow(UnresolvedFilm film) : ObservableObject
{
    /// <summary>Gets the film.</summary>
    public UnresolvedFilm Film { get; } = film;

    /// <summary>Gets <c>Title (year)</c>.</summary>
    public string Title { get; } = film.Year is { } year ? $"{film.Title} ({year})" : film.Title;

    /// <summary>Gets the libraries holding it.</summary>
    public string LibrariesText { get; } = string.Join(", ", film.Libraries);

    /// <summary>Gets to confirm / not found.</summary>
    public string StateText { get; } = film.State switch
    {
        ShowMatchState.NotFound => Strings.FilmSeries_StateNotFound,
        ShowMatchState.NotListed => Strings.FilmSeries_StateNotListed,
        _ => Strings.FilmSeries_StateToConfirm,
    };

    /// <summary>Gets the candidates.</summary>
    public IReadOnlyList<FilmCandidateRow> Candidates { get; } = [.. film.Candidates.Select(candidate => new FilmCandidateRow(candidate))];

    /// <summary>Gets the TMDB search page of the title.</summary>
    public Uri SearchPage { get; } = new($"https://www.themoviedb.org/search/movie?query={Uri.EscapeDataString(film.Title)}");

    /// <summary>Gets or sets the pasted link.</summary>
    [ObservableProperty]
    public partial string LinkText { get; set; } = string.Empty;
}

/// <summary>A candidate of a film to confirm.</summary>
/// <param name="candidate">The candidate.</param>
public sealed class FilmCandidateRow(LinkCandidate candidate)
{
    /// <summary>Gets the candidate.</summary>
    public LinkCandidate Candidate { get; } = candidate;

    /// <summary>Gets <c>Title (year)</c>.</summary>
    public string Title { get; } = candidate.Year is { } year ? $"{candidate.Name} ({year})" : candidate.Name;

    /// <summary>Gets how alike the titles are.</summary>
    public string SimilarityText { get; } = string.Format(CultureInfo.CurrentCulture, Strings.FilmSeries_Similarity, candidate.Similarity * 100);
}
