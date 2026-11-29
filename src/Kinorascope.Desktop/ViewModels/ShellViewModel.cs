using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Domain.Common;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Base class of every page shown in the shell's page host.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    /// <summary>Gets or sets a value indicating whether the page is loading or working.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>Called every time the page becomes visible.</summary>
    /// <returns>A task.</returns>
    public virtual Task ActivateAsync() => Task.CompletedTask;

    /// <summary>Gets or sets a value indicating whether the data changed since the page last loaded it (<see cref="Services.DataChangeHub"/>).</summary>
    public bool IsStale { get; set; }

    /// <summary>Called when the data changed while the page is on screen; the default reloads it as opening it does.</summary>
    /// <returns>A task.</returns>
    public virtual Task OnDataChangedAsync() => ActivateAsync();
}

/// <summary>One entry of the navigation rail.</summary>
public sealed partial class NavigationItem : ObservableObject
{
    /// <summary>Initializes a new instance of the <see cref="NavigationItem"/> class.</summary>
    /// <param name="glyph">Segoe Fluent Icons glyph.</param>
    /// <param name="label">Label.</param>
    /// <param name="page">The page.</param>
    public NavigationItem(string glyph, string label, PageViewModel page)
    {
        Glyph = glyph;
        Label = label;
        Page = page;
    }

    /// <summary>Gets the glyph.</summary>
    public string Glyph { get; }

    /// <summary>Gets the label.</summary>
    public string Label { get; }

    /// <summary>Gets the page.</summary>
    public PageViewModel Page { get; }

    /// <summary>Gets or sets the badge text (e.g. number of unreviewed suspects).</summary>
    [ObservableProperty]
    public partial string? Badge { get; set; }

    /// <summary>Gets or sets a value indicating whether the entry is shown (<i>Claude usage</i> only while Claude is connected).</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;
}

/// <summary>Lets pages navigate without depending on the shell (breaks the DI cycle).</summary>
public sealed class Navigator
{
    private ShellViewModel? _shell;

    /// <summary>Connects the navigator to the shell.</summary>
    /// <param name="shell">The shell.</param>
    public void Attach(ShellViewModel shell) => _shell = shell;

    /// <summary>Shows the detail page of an item.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="films">The list it was opened from, in its order on the screen (↑ ↓ go through it), or <see langword="null"/>.</param>
    /// <param name="back">Called on the way back with the film shown last (the list selects it).</param>
    public void ShowItemDetail(MediaItemId itemId, IReadOnlyList<MediaItemId>? films = null, Action<MediaItemId>? back = null) =>
        _shell?.ShowItemDetail(itemId, films, back);

    /// <summary>Returns to the selected navigation page.</summary>
    public void GoBack() => _shell?.GoBack();

    /// <summary>Opens the Analysis page with a new job for items chosen in the catalogue.</summary>
    /// <param name="items">The items.</param>
    /// <param name="isFilter"><see langword="true"/> when the items are the rows of a filter (series sampling applies).</param>
    public void ShowAnalysisFor(IReadOnlyList<MediaItemId> items, bool isFilter) => _shell?.ShowAnalysisFor(items, isFilter);

    /// <summary>Opens the Encode page and queues the given catalogue items.</summary>
    /// <param name="items">The items.</param>
    public void ShowEncodeFor(IReadOnlyList<MediaItemId> items) => _shell?.ShowEncodeFor(items);
}

/// <summary>The main window: navigation rail, page host, quota widget and toasts.</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly IServiceProvider _services;
    private readonly ILogger<ShellViewModel> _logger;
    private readonly System.Windows.Threading.DispatcherTimer _changes;
    private string _changeReasons = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="ShellViewModel"/> class.</summary>
    /// <param name="services">Service provider (creates detail pages).</param>
    /// <param name="navigator">Navigator.</param>
    /// <param name="quota">Quota widget.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="tray">The tray icon's tooltip.</param>
    /// <param name="changes">Tells when the data changed (the pages reload).</param>
    /// <param name="ai">Whether Claude is connected (its page and the quota show only then).</param>
    /// <param name="theme">The theme and its switch in the rail.</param>
    /// <param name="edition">The edition: a page whose feature no built-in service serves is not shown.</param>
    /// <param name="logger">Logger.</param>
    public ShellViewModel(IServiceProvider services, Navigator navigator, QuotaWidgetViewModel quota, ToastService toasts, TrayStatusViewModel tray,
        DataChangeHub changes, AiCapability ai, ThemeService theme, EditionInfo edition, ILogger<ShellViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(ai);
        ArgumentNullException.ThrowIfNull(edition);
        _services = services;
        _logger = logger;

        // A burst of changes (a sync, then its job, then a check) reloads the page on screen once, a second after the last one.
        _changes = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _changes.Tick += (_, _) => ReloadAfterChanges();
        changes.Changed += (_, reason) =>
        {
            _changeReasons = _changeReasons.Length == 0 ? reason : _changeReasons + "; " + reason;
            _changes.Stop();
            _changes.Start();
        };
        Quota = quota;
        Toasts = toasts;
        Tray = tray;
        Ai = ai;
        Theme = theme;
        navigator.Attach(this);

        Items =
        [
            new NavigationItem("", Strings.Nav_Dashboard, services.GetRequiredService<DashboardViewModel>()),
            new NavigationItem("", Strings.Nav_Catalog, services.GetRequiredService<CatalogViewModel>()),
            new NavigationItem("", Strings.Nav_Review, services.GetRequiredService<ReviewViewModel>()),
            new NavigationItem("", Strings.Nav_Analysis, services.GetRequiredService<AnalysisViewModel>()),
            new NavigationItem("", Strings.Nav_Libraries, services.GetRequiredService<LibrariesViewModel>()),
            new NavigationItem("", Strings.Nav_Completeness, services.GetRequiredService<CompletenessViewModel>()) { IsVisible = edition.Offers(AppFeature.SeriesCompleteness) },
            new NavigationItem("", Strings.Nav_Duplicates, services.GetRequiredService<DuplicatesViewModel>()),
            new NavigationItem("", Strings.Nav_FilmSeries, services.GetRequiredService<FilmSeriesViewModel>()) { IsVisible = edition.Offers(AppFeature.FilmSeries) },
            new NavigationItem("", Strings.Nav_Health, services.GetRequiredService<HealthViewModel>()),
            new NavigationItem("", Strings.Nav_Bitrate, services.GetRequiredService<BitratePageViewModel>()),
            new NavigationItem("", Strings.Nav_Encode, services.GetRequiredService<EncodeViewModel>()),
            new NavigationItem("", Strings.Nav_ClaudeUsage, services.GetRequiredService<ClaudeUsageViewModel>()) { IsVisible = false },
        ];
        FooterItems =
        [
            new NavigationItem("", Strings.Nav_Settings, services.GetRequiredService<SettingsViewModel>()),
            new NavigationItem("", Strings.Nav_About, services.GetRequiredService<AboutViewModel>()),
        ];

        // The page of Claude's usage is there only while Claude is connected; when it goes away on screen, the dashboard opens.
        ai.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(AiCapability.IsAvailable))
            {
                return;
            }

            var usage = Items.First(item => item.Page is ClaudeUsageViewModel);
            usage.IsVisible = ai.IsAvailable;
            if (!ai.IsAvailable && SelectedItem == usage)
            {
                SelectedItem = Items[0];
            }
        };
    }

    /// <summary>Gets the main navigation entries.</summary>
    public ObservableCollection<NavigationItem> Items { get; }

    /// <summary>Gets the bottom navigation entries (settings, about).</summary>
    public ObservableCollection<NavigationItem> FooterItems { get; }

    /// <summary>Gets the quota widget.</summary>
    public QuotaWidgetViewModel Quota { get; }

    /// <summary>Gets the toast service.</summary>
    public ToastService Toasts { get; }

    /// <summary>Gets the tray icon's tooltip (encode, analysis, quota).</summary>
    public TrayStatusViewModel Tray { get; }

    /// <summary>Gets the theme (the switch at the foot of the rail).</summary>
    public ThemeService Theme { get; }

    /// <summary>Gets whether Claude is connected (the quota widget shows only then).</summary>
    public AiCapability Ai { get; }

    /// <summary>Gets or sets the selected main entry.</summary>
    [ObservableProperty]
    public partial NavigationItem? SelectedItem { get; set; }

    /// <summary>Gets or sets the selected footer entry.</summary>
    [ObservableProperty]
    public partial NavigationItem? SelectedFooterItem { get; set; }

    /// <summary>Gets or sets the page shown in the host.</summary>
    [ObservableProperty]
    public partial PageViewModel? CurrentPage { get; set; }

    /// <summary>Selects the first page, checks in the background whether Claude is connected and starts the quota widget.</summary>
    /// <returns>A task.</returns>
    public async Task InitializeAsync()
    {
        SelectedItem = Items[0];
        _ = Ai.EnsureCheckedAsync();
        await Quota.InitializeAsync().ConfigureAwait(true);
    }

    /// <summary>Shows the detail page of an item.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="films">The list it was opened from, in its order on the screen, or <see langword="null"/>.</param>
    /// <param name="back">Called on the way back with the film shown last.</param>
    public void ShowItemDetail(MediaItemId itemId, IReadOnlyList<MediaItemId>? films = null, Action<MediaItemId>? back = null)
    {
        var detail = _services.GetRequiredService<ItemDetailViewModel>();
        detail.OpenedFrom(films, back);
        CurrentPage = detail;
        _ = detail.LoadAsync(itemId);
    }

    /// <summary>Returns to the page of the selected navigation entry.</summary>
    public void GoBack() => CurrentPage = (SelectedFooterItem ?? SelectedItem)?.Page;

    /// <summary>Selects the Encode page and queues the given catalogue items.</summary>
    /// <param name="items">The items.</param>
    public void ShowEncodeFor(IReadOnlyList<MediaItemId> items)
    {
        var entry = Items.FirstOrDefault(i => i.Page is EncodeViewModel);
        if (entry?.Page is EncodeViewModel encode)
        {
            SelectedItem = entry;
            _ = encode.AddItemsAsync(items);
        }
    }

    /// <summary>Selects the Analysis page and opens its new-job panel for the given items.</summary>
    /// <param name="items">The items.</param>
    /// <param name="isFilter"><see langword="true"/> when the items are the rows of a filter (series sampling applies).</param>
    public void ShowAnalysisFor(IReadOnlyList<MediaItemId> items, bool isFilter)
    {
        var entry = Items.FirstOrDefault(i => i.Page is AnalysisViewModel);
        if (entry?.Page is AnalysisViewModel analysis)
        {
            analysis.PrepareSelection(items, isFilter);
            SelectedItem = entry;
        }
    }

    /// <summary>Dismisses a toast.</summary>
    /// <param name="toast">The toast.</param>
    [RelayCommand]
    private void DismissToast(Toast toast) => Toasts.Dismiss(toast);

    partial void OnSelectedItemChanged(NavigationItem? value)
    {
        if (value is null)
        {
            return;
        }

        SelectedFooterItem = null;
        Show(value.Page);
    }

    partial void OnSelectedFooterItemChanged(NavigationItem? value)
    {
        if (value is null)
        {
            return;
        }

        SelectedItem = null;
        Show(value.Page);
    }

    private void Show(PageViewModel page)
    {
        CurrentPage = page;
        _ = page.ActivateAsync();
    }

    /// <summary>The data changed: the page on screen reloads now, every other page when it is opened.</summary>
    private void ReloadAfterChanges()
    {
        _changes.Stop();
        _logger.LogInformation("Data changed ({Reasons}); the page on screen reloads, the others when opened", _changeReasons);
        _changeReasons = string.Empty;
        foreach (var page in Items.Concat(FooterItems).Select(item => item.Page))
        {
            page.IsStale = true;
        }

        if (CurrentPage is { } current)
        {
            _ = current.OnDataChangedAsync();
        }
    }
}
