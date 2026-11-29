using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Reports;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;

using Kinorascope.Desktop.Themes;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// Dashboard: cards the user arranges (remove what is not needed, add new ones — combinations of the score
/// distribution and the source types, the worst per library — or make the cards from scratch). <i>Customize</i> gives each card its tools (earlier, later, width, edit, remove) and opens the card form: a card of the
/// list (also limited to one library or to films or episodes) or an own card — a measure (titles, size, average score) of the titles
/// grouped by library, source type, tier, score, resolution, HDR, codec, decade, the user's decision or kind, as bars, a list or one
/// number. The layout is kept in the settings; without one the page shows <see cref="DashboardCards.DefaultLayout"/>.
/// </summary>
/// <param name="runner">Use-case runner.</param>
/// <param name="quota">The quota widget (gauges).</param>
/// <param name="settings">Settings (tier bands for the bar colours, the layout).</param>
/// <param name="toasts">Toasts.</param>
/// <param name="dialogs">Dialogs (opens the written report, confirms a reset).</param>
/// <param name="ai">Whether Claude is connected (the quota card shows only then).</param>
/// <param name="logger">Logger.</param>
public sealed partial class DashboardViewModel(
    UseCaseRunner runner, QuotaWidgetViewModel quota, ISettingsStore settings, ToastService toasts, DialogService dialogs, AiCapability ai,
    ILogger<DashboardViewModel> logger)
    : PageViewModel
{
    /// <summary>The one colour of an own card's bars where the groups carry no meaning of their own (codecs, libraries, decades …).</summary>

    private DashboardStatistics? _stats;
    private List<DashboardCardSettings> _layout = [];
    private bool _followsAi;

    /// <summary>Gets the cards in their order.</summary>
    public ObservableCollection<DashboardCardView> Cards { get; } = [];

    /// <summary>Gets the quota gauges.</summary>
    public QuotaWidgetViewModel Quota { get; } = quota;

    /// <summary>Gets or sets a value indicating whether the cards can be arranged (<i>Customize</i>).</summary>
    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    /// <summary>Gets the kinds of cards the form offers (the quota only while Claude is connected).</summary>
    public IReadOnlyList<Option<DashboardCardKind>> KindOptions =>
        [.. Enum.GetValues<DashboardCardKind>().Where(Shown).Select(kind => new Option<DashboardCardKind>(kind, DisplayFormat.Enum("DashboardCardKind", kind)))];

    /// <summary>Gets the libraries a card can be limited to (the first is every library).</summary>
    public ObservableCollection<Option<string?>> LibraryOptions { get; } = [new(null, Strings.Dashboard_AllLibraries)];

    /// <summary>Gets the kinds of titles a card can be limited to.</summary>
    public IReadOnlyList<Option<MediaItemKind?>> ItemKindOptions { get; } =
    [
        new(null, Strings.Dashboard_FilmsAndEpisodes),
        new(MediaItemKind.Movie, Strings.Dashboard_FilmsOnly),
        new(MediaItemKind.Episode, Strings.Dashboard_EpisodesOnly),
    ];

    /// <summary>Gets the measures of an own card.</summary>
    public IReadOnlyList<Option<DashboardMeasure>> MeasureOptions { get; } =
        [.. Enum.GetValues<DashboardMeasure>().Select(value => new Option<DashboardMeasure>(value, DisplayFormat.Enum("DashboardMeasure", value)))];

    /// <summary>Gets the groupings of an own card.</summary>
    public IReadOnlyList<Option<DashboardGrouping>> GroupingOptions { get; } =
        [.. Enum.GetValues<DashboardGrouping>().Select(value => new Option<DashboardGrouping>(value, DisplayFormat.Enum("DashboardGrouping", value)))];

    /// <summary>Gets the displays of an own card.</summary>
    public IReadOnlyList<Option<DashboardDisplay>> DisplayOptions { get; } =
        [.. Enum.GetValues<DashboardDisplay>().Select(value => new Option<DashboardDisplay>(value, DisplayFormat.Enum("DashboardDisplay", value)))];

    /// <summary>Gets the widths of a card.</summary>
    public IReadOnlyList<Option<DashboardCardSize>> SizeOptions { get; } =
        [.. Enum.GetValues<DashboardCardSize>().Select(value => new Option<DashboardCardSize>(value, DisplayFormat.Enum("DashboardCardSize", value)))];

    /// <summary>Gets or sets the form's kind of card.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormIsCustom), nameof(FormHasLibrary), nameof(FormHasItemKind), nameof(FormHasTop), nameof(FormShowsGrouping))]
    public partial Option<DashboardCardKind>? FormKind { get; set; }

    /// <summary>Gets or sets the form's library.</summary>
    [ObservableProperty]
    public partial Option<string?>? FormLibrary { get; set; }

    /// <summary>Gets or sets the form's kind of titles.</summary>
    [ObservableProperty]
    public partial Option<MediaItemKind?>? FormItemKind { get; set; }

    /// <summary>Gets or sets the form's measure.</summary>
    [ObservableProperty]
    public partial Option<DashboardMeasure>? FormMeasure { get; set; }

    /// <summary>Gets or sets the form's grouping.</summary>
    [ObservableProperty]
    public partial Option<DashboardGrouping>? FormGrouping { get; set; }

    /// <summary>Gets or sets the form's display.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormHasTop), nameof(FormShowsGrouping))]
    public partial Option<DashboardDisplay>? FormDisplay { get; set; }

    /// <summary>Gets or sets the form's width.</summary>
    [ObservableProperty]
    public partial Option<DashboardCardSize>? FormSize { get; set; }

    /// <summary>Gets or sets how many lines or bars the card lists.</summary>
    [ObservableProperty]
    public partial double FormTop { get; set; } = 8;

    /// <summary>Gets or sets the card's own title (empty for the generated one).</summary>
    [ObservableProperty]
    public partial string FormTitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the id of the card being edited, or <see langword="null"/> while adding.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormButtonText), nameof(FormHeader))]
    public partial string? EditingCardId { get; set; }

    /// <summary>Gets a value indicating whether the form is for an own card.</summary>
    public bool FormIsCustom => FormKind?.Value == DashboardCardKind.Custom;

    /// <summary>Gets a value indicating whether the form's card can be limited to a library.</summary>
    public bool FormHasLibrary => FormKind?.Value is not (DashboardCardKind.Libraries or DashboardCardKind.Quota or DashboardCardKind.LastJob or DashboardCardKind.WorstSeasons);

    /// <summary>Gets a value indicating whether the form's card can be limited to films or episodes.</summary>
    public bool FormHasItemKind => FormKind?.Value is DashboardCardKind.Items or DashboardCardKind.ToReplace or DashboardCardKind.SourceTypes or
        DashboardCardKind.WorstTitles or DashboardCardKind.BestTitles or DashboardCardKind.Custom;

    /// <summary>Gets a value indicating whether the form's card lists a number of lines.</summary>
    public bool FormHasTop => FormKind?.Value is DashboardCardKind.WorstTitles or DashboardCardKind.BestTitles or DashboardCardKind.WorstSeasons ||
        (FormIsCustom && FormDisplay?.Value != DashboardDisplay.Figure);

    /// <summary>Gets a value indicating whether the form's own card groups the titles (not as one number).</summary>
    public bool FormShowsGrouping => FormIsCustom && FormDisplay?.Value != DashboardDisplay.Figure;

    /// <summary>Gets the form's header.</summary>
    public string FormHeader => EditingCardId is null ? Strings.Dashboard_AddCard : Strings.Dashboard_EditCard;

    /// <summary>Gets the form button's text.</summary>
    public string FormButtonText => EditingCardId is null ? Strings.Dashboard_AddCardButton : Strings.Dashboard_SaveCardButton;

    /// <inheritdoc />
    public override Task ActivateAsync() => RefreshAsync();

    /// <summary>Reloads the statistics.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            _stats = await runner.RunAsync<GetDashboardHandler, DashboardStatistics>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
            foreach (var library in _stats.Libraries)
            {
                if (LibraryOptions.All(option => option.Value != library.Id.ToString()))
                {
                    LibraryOptions.Add(new Option<string?>(library.Id.ToString(), library.Name));
                }
            }

            _layout = settings.Current.Dashboard?.Cards is { Count: > 0 } cards ? [.. cards.Select(card => card.Copy())] : DashboardCards.DefaultLayout();
            if (FormKind is null)
            {
                ClearForm();
            }

            Build();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Loading the dashboard failed");
            toasts.Show(ToastKind.Error, Strings.Dashboard_Title, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Customize()
    {
        IsEditing = !IsEditing;
        if (!IsEditing)
        {
            ClearForm();
        }
    }

    [RelayCommand]
    private Task SaveCardAsync()
    {
        var card = (EditingCardId is { } id ? _layout.FirstOrDefault(c => c.Id == id)?.Copy() : null) ?? new DashboardCardSettings();
        card.Kind = FormKind?.Value ?? DashboardCardKind.Custom;
        card.Size = FormSize?.Value ?? DashboardCardSize.Third;
        card.LibraryId = FormHasLibrary ? FormLibrary?.Value : null;
        card.ItemKind = FormHasItemKind ? FormItemKind?.Value : null;
        card.Measure = FormMeasure?.Value ?? DashboardMeasure.Count;
        card.Grouping = FormGrouping?.Value ?? DashboardGrouping.SourceType;
        card.Display = FormDisplay?.Value ?? DashboardDisplay.Bars;
        card.Top = (int)Math.Clamp(Math.Round(double.IsNaN(FormTop) ? 8 : FormTop), 1, DashboardCardSettings.MaximumTop);
        card.Title = string.IsNullOrWhiteSpace(FormTitle) ? null : FormTitle.Trim();
        var index = _layout.FindIndex(c => c.Id == card.Id);
        if (index >= 0)
        {
            _layout[index] = card;
        }
        else
        {
            _layout.Add(card);
        }

        ClearForm();
        return SaveLayoutAsync();
    }

    [RelayCommand]
    private void EditCard(DashboardCardView? view)
    {
        if (view is null)
        {
            return;
        }

        var card = view.Settings;
        EditingCardId = card.Id;
        FormKind = KindOptions.First(option => option.Value == card.Kind);
        FormLibrary = LibraryOptions.FirstOrDefault(option => option.Value == card.LibraryId) ?? LibraryOptions[0];
        FormItemKind = ItemKindOptions.First(option => option.Value == card.ItemKind);
        FormMeasure = MeasureOptions.First(option => option.Value == card.Measure);
        FormGrouping = GroupingOptions.First(option => option.Value == card.Grouping);
        FormDisplay = DisplayOptions.First(option => option.Value == card.Display);
        FormSize = SizeOptions.FirstOrDefault(option => option.Value == card.Size) ?? SizeOptions[1];
        FormTop = card.Top;
        FormTitle = card.Title ?? string.Empty;
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelForm() => ClearForm();

    [RelayCommand]
    private Task RemoveCardAsync(DashboardCardView? view)
    {
        if (view is null)
        {
            return Task.CompletedTask;
        }

        _layout.RemoveAll(card => card.Id == view.Settings.Id);
        if (EditingCardId == view.Settings.Id)
        {
            ClearForm();
        }

        return SaveLayoutAsync();
    }

    [RelayCommand]
    private Task MoveEarlierAsync(DashboardCardView? view) => MoveAsync(view, -1);

    [RelayCommand]
    private Task MoveLaterAsync(DashboardCardView? view) => MoveAsync(view, +1);

    [RelayCommand]
    private Task ResizeCardAsync(DashboardCardView? view)
    {
        var index = view is null ? -1 : _layout.FindIndex(card => card.Id == view.Settings.Id);
        if (index < 0)
        {
            return Task.CompletedTask;
        }

        // Each click the next width: ¼ → ⅓ → ½ → ⅔ → ¾ → full → ¼.
        var sizes = Enum.GetValues<DashboardCardSize>();
        var card = _layout[index].Copy();
        card.Size = sizes[(Array.IndexOf(sizes, card.Size) + 1) % sizes.Length];
        _layout[index] = card;
        return SaveLayoutAsync();
    }

    [RelayCommand]
    private async Task ResetLayoutAsync()
    {
        if (!await dialogs.ConfirmAsync(Strings.Dashboard_ResetTitle, Strings.Dashboard_ResetText, Strings.Dashboard_ResetYes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            return;
        }

        _layout = DashboardCards.DefaultLayout();
        ClearForm();
        await SaveLayoutAsync(reset: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task ExportReportAsync() =>
        ExportAsync(() => runner.RunAsync<ExportReplaceReportHandler, ExportResult>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))));

    [RelayCommand]
    private Task ExportSeriesAsync() =>
        ExportAsync(() => runner.RunAsync<ExportSeriesRollupHandler, ExportResult>(h =>
            Task.Run(() => h.HandleAsync(null, CancellationToken.None, CsvFormat.ForCulture(CultureInfo.CurrentCulture)))));

    private Task MoveAsync(DashboardCardView? view, int step)
    {
        var index = view is null ? -1 : _layout.FindIndex(card => card.Id == view.Settings.Id);
        if (index < 0 || index + step < 0 || index + step >= _layout.Count)
        {
            return Task.CompletedTask;
        }

        (_layout[index], _layout[index + step]) = (_layout[index + step], _layout[index]);
        return SaveLayoutAsync();
    }

    private void ClearForm()
    {
        EditingCardId = null;
        FormKind = KindOptions.First(option => option.Value == DashboardCardKind.Custom);
        FormLibrary = LibraryOptions[0];
        FormItemKind = ItemKindOptions[0];
        FormMeasure = MeasureOptions[0];
        FormGrouping = GroupingOptions.First(option => option.Value == DashboardGrouping.SourceType);
        FormDisplay = DisplayOptions[0];
        FormSize = SizeOptions.First(option => option.Value == DashboardCardSize.Third);
        FormTop = 8;
        FormTitle = string.Empty;
    }

    private async Task SaveLayoutAsync(bool reset = false)
    {
        Build();
        var current = settings.Current;
        current.Dashboard ??= new DashboardSettings();
        current.Dashboard.Cards = reset ? null : [.. _layout.Select(card => card.Copy())];
        try
        {
            await settings.SaveAsync(current).ConfigureAwait(true);
            logger.LogInformation("Dashboard layout saved: {Cards}", reset ? "the default" : string.Join(", ", _layout.Select(card => $"{card.Kind} {card.Size}")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The dashboard layout could not be saved");
            toasts.Show(ToastKind.Error, Strings.Dashboard_Title, ex.Message);
        }
    }

    /// <summary>Builds the cards of the layout from the statistics; the quota card stays in the layout but shows only with Claude.</summary>
    private void Build()
    {
        if (!_followsAi)
        {
            _followsAi = true;
            ai.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AiCapability.HasPlanLimits))
                {
                    OnPropertyChanged(nameof(KindOptions));
                    Build();
                }
            };
        }

        Cards.Clear();
        if (_stats is null)
        {
            return;
        }

        var bands = settings.Current.Scoring.ToPolicy().Bands;
        foreach (var card in _layout.Where(card => Shown(card.Kind)))
        {
            Cards.Add(DashboardCardView.Create(card, _stats, Quota, bands, Name(card.LibraryId)));
        }
    }

    private bool Shown(DashboardCardKind kind) => kind != DashboardCardKind.Quota || ai.HasPlanLimits;

    private string? Name(string? libraryId) => libraryId is null ? null : _stats?.Libraries.FirstOrDefault(library => library.Id.ToString() == libraryId)?.Name ?? "?";

    private async Task ExportAsync(Func<Task<ExportResult>> export)
    {
        IsBusy = true;
        try
        {
            var result = await export().ConfigureAwait(true);
            toasts.Show(ToastKind.Success, Strings.Export_Title, string.Format(CultureInfo.CurrentCulture, Strings.Export_Done, result.Rows, result.MainFile));
            dialogs.OpenInExplorer(result.MainFile);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Export failed");
            toasts.Show(ToastKind.Error, Strings.Export_Title, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The bars' colour of an own card's group: tiers and scores in the tier colours, source types as on the page, else one colour.</summary>
    /// <param name="grouping">The grouping.</param>
    /// <param name="key">The group's key.</param>
    /// <param name="bands">The tier bands.</param>
    /// <returns>The brush.</returns>
    internal static Brush GroupBrush(DashboardGrouping grouping, string key, TierBands bands) => grouping switch
    {
        _ when key is DashboardCards.NoValue or DashboardCards.Other => DisplayFormat.TierBrush(null),
        DashboardGrouping.Tier when Enum.TryParse<QualityTier>(key, out var tier) => DisplayFormat.TierBrush(tier),
        DashboardGrouping.ScoreBand when int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var band) =>
            DisplayFormat.TierBrush(bands.Classify(QualityScore.FromTenths((band * 10) + 5))),
        DashboardGrouping.SourceType when Enum.TryParse<SourceType>(key, out var source) => SourceBrush(source),
        _ => AppTheme.Brush(ThemeKeys.ChartBar),
    };

    /// <summary>The colour of a source type.</summary>
    /// <param name="sourceType">The source type.</param>
    /// <returns>The brush.</returns>
    internal static Brush SourceBrush(SourceType sourceType) => sourceType switch
    {
        SourceType.Cam or SourceType.Telesync => DisplayFormat.TierBrush(QualityTier.Bad),
        SourceType.Screener or SourceType.Vhs or SourceType.TvRip => DisplayFormat.TierBrush(QualityTier.Poor),
        SourceType.DvdRip => DisplayFormat.TierBrush(QualityTier.Standard),
        SourceType.Unknown => DisplayFormat.TierBrush(null),
        _ => DisplayFormat.TierBrush(QualityTier.Good),
    };
}

/// <summary>One card of the dashboard: its settings, title and what it shows (<see cref="Body"/> — one of the card bodies below).</summary>
/// <param name="Settings">The card's settings.</param>
/// <param name="Title">Its title.</param>
/// <param name="Subtitle">What it is limited to (library, films or episodes), or an empty text.</param>
/// <param name="Body">What it shows.</param>
public sealed record DashboardCardView(DashboardCardSettings Settings, string Title, string Subtitle, object Body)
{
    /// <summary>Gets the columns (of twelve) the card takes.</summary>
    public int Span => (int)Settings.Size;

    /// <summary>Gets the width's name (the width tool's text).</summary>
    public string SizeText => DisplayFormat.Enum("DashboardCardSize", Settings.Size);

    /// <summary>Gets the width tool's tooltip.</summary>
    public string ResizeToolTip => string.Format(CultureInfo.CurrentCulture, Strings.Dashboard_Resize, SizeText);

    /// <summary>Gets a value indicating whether the card has a subtitle.</summary>
    public bool HasSubtitle => Subtitle.Length > 0;

    /// <summary>Builds a card.</summary>
    /// <param name="card">The settings.</param>
    /// <param name="stats">The statistics.</param>
    /// <param name="quota">The quota gauges.</param>
    /// <param name="bands">The tier bands.</param>
    /// <param name="libraryName">The library the card is limited to, or <see langword="null"/>.</param>
    /// <returns>The card.</returns>
    public static DashboardCardView Create(DashboardCardSettings card, DashboardStatistics stats, QuotaWidgetViewModel quota, TierBands bands, string? libraryName)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(stats);
        var c = CultureInfo.CurrentCulture;
        var rows = DashboardCards.Filter(stats.Items ?? [], card).ToList();
        var summaries = stats.Libraries.Where(library => card.LibraryId is null || library.Id.ToString() == card.LibraryId).ToList();
        var subtitle = string.Join(" · ", new[]
        {
            libraryName,
            card.ItemKind switch { MediaItemKind.Movie => Strings.Dashboard_FilmsOnly, MediaItemKind.Episode => Strings.Dashboard_EpisodesOnly, _ => null },
        }.Where(part => part is not null));
        object body;
        string title;
        switch (card.Kind)
        {
            case DashboardCardKind.Items:
                title = Strings.Dashboard_Items;
                body = new FigureCardBody(rows.Count.ToString("N0", c), card.LibraryId is null ? string.Format(c, Strings.Dashboard_ItemsDetail, stats.Libraries.Count) : summaries.FirstOrDefault()?.RootPath);
                break;
            case DashboardCardKind.Analysed:
            {
                title = Strings.Dashboard_Analysed;
                var items = summaries.Sum(s => s.ItemCount);
                var analysed = summaries.Sum(s => s.AnalyzedCount);
                var percent = items == 0 ? 0 : 100.0 * analysed / items;
                body = new FigureCardBody(string.Create(c, $"{percent:0} %"), string.Format(c, Strings.Dashboard_AnalysedDetail, analysed.ToString("N0", c), items.ToString("N0", c)), percent);
                break;
            }

            case DashboardCardKind.CamSuspects:
                title = Strings.Dashboard_CamSuspects;
                body = new FigureCardBody(summaries.Sum(s => s.CamSuspectCount).ToString("N0", c),
                    string.Format(c, Strings.Dashboard_CamSuspectsDetail, summaries.Sum(s => s.AssessedCount).ToString("N0", c)), Alert: true);
                break;
            case DashboardCardKind.ToReplace:
                title = Strings.Dashboard_ToReplace;
                body = new FigureCardBody(rows.Count(row => row.UserVerdict == UserVerdictKind.ToReplace).ToString("N0", c), Strings.Dashboard_ToReplaceDetail);
                break;
            case DashboardCardKind.Libraries:
                title = Strings.Dashboard_Libraries;
                body = new LinesCardBody([.. stats.Libraries.Select(s => new CardLine(s.Name, null, string.Format(c, Strings.Dashboard_LibraryLine, s.ItemCount.ToString("N0", c),
                    s.AnalyzedCount.ToString("N0", c), s.CamSuspectCount, s.AverageFinalScore?.ToString("0.0", c) ?? Strings.Common_None) + " · " + s.RootPath))], null);
                break;
            case DashboardCardKind.ScoreDistribution:
                title = Strings.Dashboard_Distribution;
                body = new DistributionCardBody([.. stats.Distributions.Where(d => card.LibraryId is null || d.LibraryId.ToString() == card.LibraryId)
                    .Select(d => DistributionView.Create(d, bands))]);
                break;
            case DashboardCardKind.SourceTypes:
                title = Strings.Dashboard_SourceTypes;
                body = Bars(DashboardCards.Group(rows.Where(row => row.SourceType is not null), DashboardGrouping.SourceType, DashboardMeasure.Count, DashboardCardSettings.MaximumTop),
                    DashboardGrouping.SourceType, DashboardMeasure.Count, bands, Strings.Dashboard_NoSourceTypes);
                break;
            case DashboardCardKind.Quota:
                title = Strings.Quota_Header;
                body = new QuotaCardBody(quota);
                break;
            case DashboardCardKind.LastJob:
                title = Strings.Dashboard_LastJob;
                body = stats.LastJob is { } job
                    ? new JobCardBody(job.Name, string.Format(c, Strings.Dashboard_LastJobLine, DisplayFormat.Enum("JobStatus", job.Status), job.Done + job.Failed + job.Skipped, job.Total,
                        job.Failed, job.CreatedAtUtc.ToLocalTime().ToString("g", c)))
                    : new JobCardBody(Strings.Common_None, Strings.Dashboard_NoJob);
                break;
            case DashboardCardKind.WorstSeasons:
                title = Strings.Dashboard_WorstSeasons;
                body = new LinesCardBody([.. stats.WorstSeasons.Take(card.Top).Select(season => new CardLine(
                    string.Format(c, Strings.Dashboard_SeasonLine, season.ShowYear is { } year ? $"{season.Show} ({year})" : season.Show, season.Season, season.Minimum, season.Average,
                        season.Analysed, season.Episodes), null, null))], Strings.Dashboard_NoSeasons);
                break;
            case DashboardCardKind.WorstTitles:
            case DashboardCardKind.BestTitles:
                title = card.Kind == DashboardCardKind.WorstTitles ? Strings.Dashboard_WorstTitles : Strings.Dashboard_BestTitles;
                body = new LinesCardBody([.. DashboardCards.Ranked(rows, card.Top, card.Kind == DashboardCardKind.BestTitles).Select(row => new CardLine(
                    row.DisplayTitle,
                    string.Create(c, $"{row.FinalScore!.Value.Value:0.0}") + (row.SourceType is { } source and not SourceType.Unknown ? " · " + DisplayFormat.Enum("Source", source) : string.Empty),
                    card.LibraryId is null ? row.LibraryName : null,
                    DisplayFormat.TierBrush(row.Tier)))], Strings.Dashboard_NothingScored);
                break;
            default:
                title = CustomTitle(card);
                body = Custom(card, rows, bands);
                break;
        }

        return new DashboardCardView(card, card.Title ?? title, subtitle, body);
    }

    /// <summary>Returns the generated title of an own card (<c>Titles by codec</c>, <c>Size</c>).</summary>
    /// <param name="card">The card.</param>
    /// <returns>The title.</returns>
    internal static string CustomTitle(DashboardCardSettings card) =>
        card.Display == DashboardDisplay.Figure
            ? DisplayFormat.Enum("DashboardMeasure", card.Measure)
            : string.Format(CultureInfo.CurrentCulture, Strings.Dashboard_CustomTitle, DisplayFormat.Enum("DashboardMeasure", card.Measure),
                DisplayFormat.Enum("DashboardGroupingBy", card.Grouping));

    /// <summary>Returns a group's label.</summary>
    /// <param name="grouping">The grouping.</param>
    /// <param name="key">The key.</param>
    /// <returns>The label.</returns>
    internal static string Label(DashboardGrouping grouping, string key) => key switch
    {
        DashboardCards.Other => Strings.Dashboard_GroupOther,
        DashboardCards.NoValue => DisplayFormat.Enum("DashboardNoValue", grouping),
        _ => grouping switch
        {
            DashboardGrouping.Tier => DisplayFormat.Enum("Tier", key),
            DashboardGrouping.ScoreBand => int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var band) ? $"{band}–{band + 1}" : key,
            DashboardGrouping.Resolution => DisplayFormat.Enum("DashboardResolution", key),
            DashboardGrouping.Hdr => DisplayFormat.Enum("DashboardHdr", key),
            DashboardGrouping.Decade => key + "s",
            DashboardGrouping.Verdict => DisplayFormat.Enum("Verdict", key),
            DashboardGrouping.ItemKind => DisplayFormat.Enum("DashboardItemKind", key),
            DashboardGrouping.VideoCodec => key.ToUpperInvariant(),
            DashboardGrouping.SourceType => DisplayFormat.Enum("Source", key),
            _ => key,
        },
    };

    /// <summary>Formats a measure's value (<c>1,234</c>, <c>2.41 TB</c>, <c>6.8</c>).</summary>
    /// <param name="measure">The measure.</param>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    internal static string Value(DashboardMeasure measure, double value) => measure switch
    {
        DashboardMeasure.Size => value >= 1e12 ? string.Create(CultureInfo.CurrentCulture, $"{value / 1e12:0.00} TB") : string.Create(CultureInfo.CurrentCulture, $"{value / 1e9:0.0} GB"),
        DashboardMeasure.AverageScore => value.ToString("0.0", CultureInfo.CurrentCulture),
        _ => value.ToString("N0", CultureInfo.CurrentCulture),
    };

    private static object Custom(DashboardCardSettings card, IReadOnlyList<CatalogRow> rows, TierBands bands)
    {
        if (card.Display == DashboardDisplay.Figure)
        {
            var total = DashboardCards.Measure(rows, card.Measure);
            return new FigureCardBody(total is { } value ? Value(card.Measure, value) : Strings.Common_None,
                string.Format(CultureInfo.CurrentCulture, Strings.Dashboard_FigureDetail, rows.Count));
        }

        var groups = DashboardCards.Group(rows, card.Grouping, card.Measure, card.Top);
        return card.Display == DashboardDisplay.List
            ? new LinesCardBody([.. groups.Select(group => new CardLine(Label(card.Grouping, group.Key), Value(card.Measure, group.Value),
                card.Measure == DashboardMeasure.Count ? null : string.Format(CultureInfo.CurrentCulture, Strings.Dashboard_GroupTitles, group.Titles), GroupBrushOf(card, group, bands)))],
                Strings.Dashboard_NothingToShow)
            : Bars(groups, card.Grouping, card.Measure, bands, Strings.Dashboard_NothingToShow);
    }

    private static Brush GroupBrushOf(DashboardCardSettings card, DashboardGroup group, TierBands bands) => DashboardViewModel.GroupBrush(card.Grouping, group.Key, bands);

    private static BarsCardBody Bars(IReadOnlyList<DashboardGroup> groups, DashboardGrouping grouping, DashboardMeasure measure, TierBands bands, string empty)
    {
        var max = groups.Count == 0 ? 1 : Math.Max(groups.Max(group => group.Value), 1e-9);
        return new BarsCardBody([.. groups.Select(group => new CardBar(Label(grouping, group.Key), Value(measure, group.Value), group.Value / max,
            DashboardViewModel.GroupBrush(grouping, group.Key, bands),
            string.Format(CultureInfo.CurrentCulture, Strings.Dashboard_BarTip, Label(grouping, group.Key), Value(measure, group.Value), group.Titles)))], empty);
    }
}

/// <summary>A card with one number.</summary>
/// <param name="Figure">The number.</param>
/// <param name="Detail">The line under it, or <see langword="null"/>.</param>
/// <param name="Percent">A progress bar (0–100), or <see langword="null"/> for none.</param>
/// <param name="Alert">Whether the number is a warning (red).</param>
public sealed record FigureCardBody(string Figure, string? Detail, double? Percent = null, bool Alert = false)
{
    /// <summary>Gets a value indicating whether the card has a progress bar.</summary>
    public bool HasPercent => Percent is not null;
}

/// <summary>One bar of a card.</summary>
/// <param name="Label">The group.</param>
/// <param name="ValueText">Its value.</param>
/// <param name="Fraction">Its length against the longest bar (0–1).</param>
/// <param name="Brush">Its colour.</param>
/// <param name="ToolTip">Every value of the bar.</param>
public sealed record CardBar(string Label, string ValueText, double Fraction, Brush Brush, string ToolTip)
{
    /// <summary>Gets the bar's share of the row.</summary>
    public GridLength BarWidth => new(Math.Max(Fraction, 0.004), GridUnitType.Star);

    /// <summary>Gets the rest of the row.</summary>
    public GridLength RestWidth => new(Math.Max(1 - Fraction, 0.004), GridUnitType.Star);
}

/// <summary>A card of horizontal bars.</summary>
/// <param name="Bars">The bars.</param>
/// <param name="EmptyText">The text when there are none.</param>
public sealed record BarsCardBody(IReadOnlyList<CardBar> Bars, string EmptyText)
{
    /// <summary>Gets a value indicating whether there are no bars.</summary>
    public bool IsEmpty => Bars.Count == 0;
}

/// <summary>One line of a card.</summary>
/// <param name="Text">The text.</param>
/// <param name="Value">The value on the right, or <see langword="null"/>.</param>
/// <param name="Detail">A second line, or <see langword="null"/>.</param>
/// <param name="Brush">A colour mark, or <see langword="null"/>.</param>
public sealed record CardLine(string Text, string? Value, string? Detail, Brush? Brush = null)
{
    /// <summary>Gets a value indicating whether the line has a detail.</summary>
    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    /// <summary>Gets a value indicating whether the line has a colour mark.</summary>
    public bool HasBrush => Brush is not null;
}

/// <summary>A card of lines.</summary>
/// <param name="Lines">The lines.</param>
/// <param name="EmptyText">The text when there are none, or <see langword="null"/>.</param>
public sealed record LinesCardBody(IReadOnlyList<CardLine> Lines, string? EmptyText)
{
    /// <summary>Gets a value indicating whether there are no lines.</summary>
    public bool IsEmpty => Lines.Count == 0 && EmptyText is not null;
}

/// <summary>A card of score distributions (one per library, side by side).</summary>
/// <param name="Distributions">The distributions.</param>
public sealed record DistributionCardBody(IReadOnlyList<DistributionView> Distributions);

/// <summary>The quota card.</summary>
/// <param name="Quota">The gauges.</param>
public sealed record QuotaCardBody(QuotaWidgetViewModel Quota);

/// <summary>The last job card.</summary>
/// <param name="Name">The job.</param>
/// <param name="Detail">Its state.</param>
public sealed record JobCardBody(string Name, string Detail);

/// <summary>One library line on the dashboard.</summary>
/// <param name="Name">Name.</param>
/// <param name="RootPath">Root.</param>
/// <param name="Statistics">Statistics text.</param>
public sealed record LibraryLine(string Name, string RootPath, string Statistics);

/// <summary>One bar of a chart.</summary>
/// <param name="Label">Label.</param>
/// <param name="Count">Value.</param>
/// <param name="Fraction">Length relative to the longest bar (0–1).</param>
/// <param name="Brush">Fill.</param>
public sealed record BarView(string Label, int Count, double Fraction, Brush Brush)
{
    /// <summary>Gets the bar height in a 120 px chart.</summary>
    public double Height => Math.Max(Count > 0 ? 2 : 0, Fraction * 120);

    /// <summary>Gets the bar width in a 260 px chart.</summary>
    public double Width => Math.Max(Count > 0 ? 2 : 0, Fraction * 260);

    /// <summary>Gets the value text.</summary>
    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);
}

/// <summary>Score distribution of one library as ten vertical bars.</summary>
/// <param name="LibraryName">Library name.</param>
/// <param name="Bars">Ten bars 0–1 … 9–10.</param>
/// <param name="Summary">Scored / unscored line.</param>
public sealed record DistributionView(string LibraryName, IReadOnlyList<BarView> Bars, string Summary)
{
    /// <summary>Creates the view of a distribution.</summary>
    /// <param name="distribution">The distribution.</param>
    /// <param name="bands">The tier bands (bar colours).</param>
    /// <returns>The view.</returns>
    public static DistributionView Create(ScoreDistribution distribution, TierBands bands)
    {
        ArgumentNullException.ThrowIfNull(distribution);
        ArgumentNullException.ThrowIfNull(bands);
        var max = Math.Max(1, distribution.Buckets.Max());
        var bars = distribution.Buckets
            .Select((count, i) => new BarView(
                i.ToString(CultureInfo.CurrentCulture), count, (double)count / max,
                DisplayFormat.TierBrush(bands.Classify(QualityScore.FromTenths((i * 10) + 5)))))
            .ToList();
        var summary = string.Format(CultureInfo.CurrentCulture, Strings.Dashboard_DistributionSummary, distribution.Scored, distribution.Unscored);
        return new DistributionView(distribution.LibraryName, bars, summary);
    }
}

/// <summary>The About page.</summary>
/// <param name="dataFolder">Data folder.</param>
/// <param name="edition">The edition (named under the version; the notices of the services it built in).</param>
public sealed class AboutViewModel(Kinorascope.Application.Abstractions.IDataFolder dataFolder, EditionInfo edition) : PageViewModel
{
    /// <summary>Gets the version text.</summary>
    public string VersionText { get; } = string.Format(CultureInfo.CurrentCulture, Strings.About_Version,
        typeof(AboutViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.1.0");

    /// <summary>Gets the edition's name.</summary>
    public string EditionText { get; } = edition.Edition == AppEdition.Full ? Strings.About_EditionFull : Strings.About_EditionStore;

    /// <summary>Gets the data folder text.</summary>
    public string DataFolderText { get; } = string.Format(CultureInfo.CurrentCulture, Strings.About_DataFolder, dataFolder.Root);

    /// <summary>Gets a value indicating whether TMDB is built in (its logo and notice are shown).</summary>
    public bool ShowsTmdb { get; } = edition.Has(ServiceId.Tmdb);

    /// <summary>Gets a value indicating whether TVmaze is built in (its credit is shown — its data is CC BY-SA 4.0).</summary>
    public bool ShowsTvMaze { get; } = edition.Has(ServiceId.TvMaze);

    /// <summary>Gets a value indicating whether Wikidata is built in (its credit is shown — its data is CC0).</summary>
    public bool ShowsWikidata { get; } = edition.Has(ServiceId.Wikidata);

    /// <summary>Gets the tools line — Claude Code named only where it is built in.</summary>
    public string ToolsText { get; } = edition.Has(ServiceId.ClaudeCode) ? Strings.About_Tools + " " + Strings.About_ToolsClaudeCode : Strings.About_Tools;

    /// <summary>Gets the AI verdict's notice — the ways to Claude the edition has (the API in both, Claude Code in the Full one).</summary>
    public string ClaudeNoticeText { get; } = edition.Has(ServiceId.ClaudeCode) ? Strings.About_NoticeClaude : Strings.About_NoticeAnthropicApi;

    /// <summary>Gets what the app does, one short line each — only what the edition offers.</summary>
    public IReadOnlyList<string> Features { get; } =
    [
        Strings.About_FeatureCatalogue,
        Strings.About_FeatureQuality,
        Strings.About_FeatureReview,
        .. edition.Offers(AppFeature.FilmSeries) ? [Strings.About_FeatureCollections]
            : edition.Offers(AppFeature.SeriesCompleteness) ? [Strings.About_FeatureEpisodes] : Array.Empty<string>(),
        Strings.About_FeatureHealth,
        Strings.About_FeatureEncode,
        Strings.About_FeatureDashboard,
        Strings.About_FeatureBackground,
    ];
}
