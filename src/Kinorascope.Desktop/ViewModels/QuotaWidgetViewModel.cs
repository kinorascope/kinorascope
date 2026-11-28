using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Usage;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Themes;
using Kinorascope.Desktop.Services;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// The always-visible quota widget in the nav-rail footer: 5-hour and weekly utilisation with reset
/// countdowns, coloured against the configured ceilings.
/// </summary>
public sealed partial class QuotaWidgetViewModel : ObservableObject
{

    private readonly QuotaTracker _tracker;
    private readonly UseCaseRunner _runner;
    private readonly ILogger<QuotaWidgetViewModel> _logger;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private QuotaStatus? _status;

    /// <summary>Initializes a new instance of the <see cref="QuotaWidgetViewModel"/> class.</summary>
    /// <param name="tracker">Quota tracker.</param>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="logger">Logger.</param>
    public QuotaWidgetViewModel(QuotaTracker tracker, UseCaseRunner runner, ILogger<QuotaWidgetViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        _tracker = tracker;
        _runner = runner;
        _logger = logger;
        _tracker.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(async () => await RefreshAsync().ConfigureAwait(true));
        _timer.Tick += async (_, _) => await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>Gets or sets a value indicating whether a snapshot is known.</summary>
    [ObservableProperty]
    public partial bool IsKnown { get; set; }

    /// <summary>Gets or sets the 5-hour utilisation in percent.</summary>
    [ObservableProperty]
    public partial double FiveHourPercent { get; set; }

    /// <summary>Gets or sets the weekly utilisation in percent.</summary>
    [ObservableProperty]
    public partial double WeeklyPercent { get; set; }

    /// <summary>Gets or sets the 5-hour text, e.g. <c>23 %</c>.</summary>
    [ObservableProperty]
    public partial string FiveHourText { get; set; } = string.Empty;

    /// <summary>Gets or sets the weekly text.</summary>
    [ObservableProperty]
    public partial string WeeklyText { get; set; } = string.Empty;

    /// <summary>Gets or sets the 5-hour reset text.</summary>
    [ObservableProperty]
    public partial string FiveHourReset { get; set; } = string.Empty;

    /// <summary>Gets or sets the weekly reset text.</summary>
    [ObservableProperty]
    public partial string WeeklyReset { get; set; } = string.Empty;

    /// <summary>Gets or sets the 5-hour bar brush.</summary>
    [ObservableProperty]
    public partial Brush FiveHourBrush { get; set; } = AppTheme.Brush(ThemeKeys.StatusSuccess);

    /// <summary>Gets or sets the weekly bar brush.</summary>
    [ObservableProperty]
    public partial Brush WeeklyBrush { get; set; } = AppTheme.Brush(ThemeKeys.StatusSuccess);

    /// <summary>Gets or sets the pause text when the Quota Guard blocks AI work.</summary>
    [ObservableProperty]
    public partial string? PauseText { get; set; }

    /// <summary>Gets or sets the tooltip with details (ceilings, capacity estimate).</summary>
    [ObservableProperty]
    public partial string Details { get; set; } = string.Empty;

    /// <summary>Loads the latest snapshot and starts the countdown timer.</summary>
    /// <returns>A task.</returns>
    public async Task InitializeAsync()
    {
        _timer.Start();
        await RefreshAsync().ConfigureAwait(true);
    }

    private async Task RefreshAsync()
    {
        try
        {
            _status = await _runner.RunAsync<GetQuotaStatusHandler, QuotaStatus>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
            Apply(_status);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Quota widget refresh failed");
        }
    }

    private void Apply(QuotaStatus status)
    {
        var now = DateTime.UtcNow;
        var fiveHour = status.Latest?.FiveHour is { } f && !f.HasResetBy(now) ? f : status.Latest?.FiveHour is not null ? new QuotaWindow(0, null) : null;
        var weekly = status.Latest?.SevenDay is { } w && !w.HasResetBy(now) ? w : status.Latest?.SevenDay is not null ? new QuotaWindow(0, null) : null;
        IsKnown = fiveHour is not null || weekly is not null;

        FiveHourPercent = (fiveHour?.Utilization ?? 0) * 100;
        WeeklyPercent = (weekly?.Utilization ?? 0) * 100;
        FiveHourText = string.Create(CultureInfo.CurrentCulture, $"{FiveHourPercent:0} %");
        WeeklyText = string.Create(CultureInfo.CurrentCulture, $"{WeeklyPercent:0} %");
        FiveHourReset = ResetText(fiveHour?.ResetsAtUtc, now);
        WeeklyReset = ResetText(weekly?.ResetsAtUtc, now);
        FiveHourBrush = BrushFor(fiveHour?.Utilization ?? 0, status.Policy.FiveHourCeiling);
        WeeklyBrush = BrushFor(weekly?.Utilization ?? 0, status.Policy.WeeklyCeiling);
        PauseText = status.Decision.IsAllowed || status.Decision.ResumeAtUtc is null
            ? null
            : string.Format(CultureInfo.CurrentCulture, Strings.Quota_Paused, status.Decision.ResumeAtUtc.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));

        var capacity = status.Capacity.ItemsUntilFiveHourCeiling is { } items && items != int.MaxValue
            ? string.Format(CultureInfo.CurrentCulture, Strings.Quota_Capacity, items)
            : string.Empty;
        Details = string.Format(CultureInfo.CurrentCulture, Strings.Quota_Details, status.Policy.FiveHourCeiling * 100, status.Policy.WeeklyCeiling * 100,
            capacity, status.Decision.Reason);
    }

    private static string ResetText(DateTime? resetUtc, DateTime nowUtc)
    {
        if (resetUtc is not { } reset)
        {
            return string.Empty;
        }

        var local = reset.ToLocalTime();
        var remaining = reset - nowUtc;
        // Numeric day and month (no weekday names: they would follow the Windows language, not the English UI).
        // Note: "ddd t" is a custom format in which "t" is the AM/PM designator, not the short time.
        var time = local.ToString("t", CultureInfo.CurrentCulture);
        var when = remaining.TotalHours < 24 ? time : $"{local.ToString(DayMonthPattern(), CultureInfo.CurrentCulture)} {time}";
        var left = remaining.TotalHours >= 24
            ? string.Create(CultureInfo.CurrentCulture, $"{(int)remaining.TotalDays} d") // exact date/time is shown; keeps the rail line short
            : string.Create(CultureInfo.CurrentCulture, $"{(int)remaining.TotalHours} h {remaining.Minutes} min");
        return string.Format(CultureInfo.CurrentCulture, Strings.Quota_ResetsAt, $"{when} ({left})");
    }

    /// <summary>The culture's short date pattern without the year (dd.MM.yyyy → dd.MM, M/d/yyyy → M/d).</summary>
    private static string DayMonthPattern() =>
        Regex.Replace(CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern, "[^dM]*y+[^dM]*", string.Empty);

    private static Brush BrushFor(double utilization, double ceiling)
    {
        var ratio = ceiling <= 0 ? 1 : utilization / ceiling;
        return AppTheme.Brush(ratio >= 0.9 ? ThemeKeys.StatusError : ratio >= 0.5 ? ThemeKeys.StatusWarning : ThemeKeys.StatusSuccess);
    }

}
