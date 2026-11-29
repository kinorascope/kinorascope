using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Claude usage page: quota windows, capacity, context and token accounting.</summary>
public sealed partial class ClaudeUsageViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly ToastService _toasts;
    private readonly AiCapability _ai;
    private readonly ILogger<ClaudeUsageViewModel> _logger;

    /// <summary>Initializes a new instance of the <see cref="ClaudeUsageViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="quota">The quota widget (reused for the gauges).</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="ai">AI availability.</param>
    /// <param name="logger">Logger.</param>
    public ClaudeUsageViewModel(UseCaseRunner runner, QuotaWidgetViewModel quota, ToastService toasts, AiCapability ai, ILogger<ClaudeUsageViewModel> logger)
    {
        _runner = runner;
        Quota = quota;
        _toasts = toasts;
        _ai = ai;
        _logger = logger;
    }

    /// <summary>Gets the quota gauges.</summary>
    public QuotaWidgetViewModel Quota { get; }

    /// <summary>Gets whether Claude is connected (its actions are off without it).</summary>
    public AiCapability Ai => _ai;

    /// <summary>Gets the recent calls.</summary>
    public ObservableCollection<UsageCallLine> RecentCalls { get; } = [];

    /// <summary>Gets the quota history points (for the chart).</summary>
    public ObservableCollection<QuotaPoint> History { get; } = [];

    /// <summary>Gets or sets the last call line.</summary>
    [ObservableProperty]
    public partial string LastCallText { get; set; } = string.Empty;

    /// <summary>Gets or sets the today line.</summary>
    [ObservableProperty]
    public partial string TodayText { get; set; } = string.Empty;

    /// <summary>Gets or sets the week line.</summary>
    [ObservableProperty]
    public partial string WeekText { get; set; } = string.Empty;

    /// <summary>Gets or sets the per-model line.</summary>
    [ObservableProperty]
    public partial string PerModelText { get; set; } = string.Empty;

    /// <summary>Gets or sets the capacity line.</summary>
    [ObservableProperty]
    public partial string CapacityText { get; set; } = string.Empty;

    /// <summary>Gets or sets what the Anthropic API used today and this month against its limits.</summary>
    [ObservableProperty]
    public partial string ApiSpendingText { get; set; } = string.Empty;

    /// <inheritdoc />
    public override Task ActivateAsync() => RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var culture = CultureInfo.CurrentCulture;
            var statistics = await _runner.RunAsync<GetUsageStatisticsHandler, UsageStatistics>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
            var status = await _runner.RunAsync<GetQuotaStatusHandler, QuotaStatus>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
            var spending = await _runner.RunAsync<GetApiSpendingHandler, ApiSpendingStatus>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
            ApiSpendingText = SettingsViewModel.DescribeSpending(spending);

            LastCallText = statistics.LastCall is { } last
                ? string.Format(culture, Strings.Usage_LastCallLine, last.StartedAtUtc.ToLocalTime().ToString("g", culture), last.Purpose, last.Model,
                    last.Tokens.ContextTokens,
                    last.ContextWindow is { } window ? string.Format(culture, Strings.Usage_ContextOfWindow, window, last.ContextUsedFraction ?? 0) : string.Empty,
                    last.Tokens.OutputTokens, last.Tokens.ThinkingTokens, last.DurationMs / 1000.0, last.ListCostUsd ?? 0)
                : Strings.Common_None;
            TodayText = string.Format(culture, Strings.Usage_TotalsLine, statistics.TodayCalls, statistics.TodayTokens, statistics.TodayListCostUsd);
            WeekText = string.Format(culture, Strings.Usage_TotalsLine, statistics.WeekCalls, statistics.WeekTokens, statistics.WeekListCostUsd);
            PerModelText = statistics.CallsPerModel.Count == 0
                ? Strings.Common_None
                : string.Join(" · ", statistics.CallsPerModel.Select(p => string.Create(culture, $"{p.Key}: {p.Value:N0}")));
            CapacityText = status.Capacity.FiveHourCostPerItem is { } cost
                ? string.Format(culture, Strings.Usage_CapacityLine, cost * 100, status.Capacity.ItemsUntilFiveHourCeiling, status.Capacity.ItemsUntilWeeklyCeiling, status.Capacity.SampleSize)
                : string.Format(culture, Strings.Usage_CapacityUnknown, CapacityEstimator.MinimumSample);

            RecentCalls.Clear();
            foreach (var call in statistics.RecentCalls)
            {
                RecentCalls.Add(new UsageCallLine(call));
            }

            History.Clear();
            foreach (var snapshot in statistics.Snapshots)
            {
                History.Add(new QuotaPoint(snapshot.CapturedAtUtc.ToLocalTime(), (snapshot.FiveHour?.Utilization ?? 0) * 100, (snapshot.SevenDay?.Utilization ?? 0) * 100));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading Claude usage failed");
            _toasts.Show(ToastKind.Error, Strings.Usage_Title, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshQuotaAsync()
    {
        if (!_ai.HasPlanLimits)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _runner.RunAsync<RefreshQuotaHandler, Result<QuotaSnapshot>>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
            if (result.IsFailure)
            {
                _toasts.Show(ToastKind.Warning, Strings.Usage_Title, result.Error!.Message);
            }
        }
        finally
        {
            IsBusy = false;
        }

        await RefreshAsync().ConfigureAwait(true);
    }
}

/// <summary>One recent call in the usage list.</summary>
/// <param name="Record">The usage record.</param>
public sealed record UsageCallLine(AiUsageRecord Record)
{
    /// <summary>Gets the local start time.</summary>
    public string When => Record.StartedAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>Gets the token summary.</summary>
    public string Tokens => string.Format(CultureInfo.CurrentCulture, Strings.Usage_TokensInOut, Record.Tokens.ContextTokens, Record.Tokens.OutputTokens);

    /// <summary>Gets the 5-hour utilisation at the start of the call.</summary>
    public string FiveHour => Record.FiveHourAtStart is { } w ? string.Create(CultureInfo.CurrentCulture, $"{w.Percent:0} %") : "—";

    /// <summary>Gets the weekly utilisation at the start of the call.</summary>
    public string Weekly => Record.SevenDayAtStart is { } w ? string.Create(CultureInfo.CurrentCulture, $"{w.Percent:0} %") : "—";

    /// <summary>Gets the duration text.</summary>
    public string Duration => string.Create(CultureInfo.CurrentCulture, $"{Record.DurationMs / 1000.0:0.0} s");

    /// <summary>Gets the status text.</summary>
    public string Status => Record.Succeeded ? Strings.Usage_CallOk : Record.ErrorMessage ?? Strings.Usage_CallFailed;
}

/// <summary>One point of the quota history.</summary>
/// <param name="At">Local time.</param>
/// <param name="FiveHourPercent">5-hour utilisation.</param>
/// <param name="WeeklyPercent">Weekly utilisation.</param>
public sealed record QuotaPoint(DateTime At, double FiveHourPercent, double WeeklyPercent);
