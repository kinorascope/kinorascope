using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kinorascope.Application.Usage;
using Kinorascope.Desktop.Resources;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Settings → <i>Claude &amp; quota</i> → <i>Anthropic API</i>: the user's own key, its test, the spending limits.</summary>
public sealed partial class SettingsViewModel
{
    /// <summary>Gets the units the limits can count.</summary>
    public IReadOnlyList<Option<SpendingUnit>> ApiUnits { get; } =
        [new(SpendingUnit.Dollars, Strings.Api_UnitDollars), new(SpendingUnit.Tokens, Strings.Api_UnitTokens)];

    /// <summary>Gets a value indicating whether Claude Code is built in (its status, path, image transport, check and the plan's ceilings).</summary>
    public bool ShowsClaudeCodeSettings { get; private set; }

    /// <summary>Gets or sets a newly typed API key, or the stored one while it is shown (encrypted on Save).</summary>
    [ObservableProperty]
    public partial string ApiKeyInput { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the API key is shown in plain text (the eye button).</summary>
    [ObservableProperty]
    public partial bool IsApiKeyShown { get; set; }

    /// <summary>Gets or sets the API key's status line.</summary>
    [ObservableProperty]
    public partial string ApiKeyStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets the result of the key test.</summary>
    [ObservableProperty]
    public partial string ApiTestText { get; set; } = string.Empty;

    /// <summary>Gets or sets what the API used today and this month against the limits.</summary>
    [ObservableProperty]
    public partial string ApiSpendingText { get; set; } = string.Empty;

    /// <summary>Gets or sets the unit the limits count.</summary>
    public Option<SpendingUnit> SelectedApiUnit
    {
        get => ApiUnits.First(option => option.Value == Settings.AnthropicApi.Unit);
        set
        {
            if (value is null || value.Value == Settings.AnthropicApi.Unit)
            {
                return;
            }

            Settings.AnthropicApi.Unit = value.Value;
            OnApiUnitChanged();
        }
    }

    /// <summary>Gets a value indicating whether the limits are in dollars.</summary>
    public bool ApiLimitsInDollars => Settings.AnthropicApi.Unit == SpendingUnit.Dollars;

    /// <summary>Gets a value indicating whether the limits are in tokens.</summary>
    public bool ApiLimitsInTokens => !ApiLimitsInDollars;

    /// <summary>Formats a use or a limit in the unit chosen.</summary>
    /// <param name="value">Dollars or tokens.</param>
    /// <param name="dollars">Whether it is dollars.</param>
    /// <returns>The text.</returns>
    internal static string FormatSpending(double value, bool dollars) =>
        dollars ? "$" + value.ToString("0.00", CultureInfo.CurrentCulture) : value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>Sets the API's part of the page from the stored settings (start, <i>Cancel</i>).</summary>
    private void ResetApi()
    {
        ApiKeyInput = string.Empty;
        IsApiKeyShown = false;
        ApiTestText = string.Empty;
        UpdateApiKeyStatus();
        OnApiUnitChanged();
    }

    private void OnApiUnitChanged()
    {
        OnPropertyChanged(nameof(SelectedApiUnit));
        OnPropertyChanged(nameof(ApiLimitsInDollars));
        OnPropertyChanged(nameof(ApiLimitsInTokens));
    }

    partial void OnApiKeyInputChanged(string value) => UpdateApiKeyStatus();

    /// <summary>Shows or hides the API key: shown, the box holds what was typed or, when nothing was, the stored key decrypted for this Windows user.</summary>
    [RelayCommand]
    private void ShowApiKey()
    {
        IsApiKeyShown = !IsApiKeyShown;
        if (IsApiKeyShown && string.IsNullOrWhiteSpace(ApiKeyInput) && _secrets.Unprotect(Settings.AnthropicApi.KeyProtected) is { Length: > 0 } stored)
        {
            ApiKeyInput = stored;
        }
    }

    private void UpdateApiKeyStatus() => ApiKeyStatus =
        !string.IsNullOrWhiteSpace(ApiKeyInput) && ApiKeyInput.Trim() != _secrets.Unprotect(Settings.AnthropicApi.KeyProtected) ? Strings.Api_KeyNew
        : Settings.AnthropicApi.KeyProtected is not null ? Strings.Api_KeyStored
        : _store.Current.AnthropicApi.KeyProtected is not null ? Strings.Api_KeyRemoved
        : Strings.Api_KeyNone;

    /// <summary>Removes the stored API key from the edited settings (takes effect on Save).</summary>
    [RelayCommand]
    private void RemoveApiKey()
    {
        Settings.AnthropicApi.KeyProtected = null;
        ApiKeyInput = string.Empty;
        IsApiKeyShown = false;
        UpdateApiKeyStatus();
    }

    /// <summary>Tests the typed key (or the stored one) — Anthropic's list of models, a call that costs nothing.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task TestApiKeyAsync()
    {
        ApiTestText = Strings.Common_Working;
        var candidate = string.IsNullOrWhiteSpace(ApiKeyInput) ? null : ApiKeyInput.Trim();
        var result = await _runner.RunAsync<TestAnthropicKeyHandler, ApiKeyTestResult>(handler =>
            Task.Run(() => handler.HandleAsync(candidate, CancellationToken.None))).ConfigureAwait(true);
        ApiTestText = result.Message;
    }

    /// <summary>Reads what the API used today and this month.</summary>
    /// <returns>A task.</returns>
    private async Task RefreshApiSpendingAsync()
    {
        if (!ShowsClaudeSettings)
        {
            return;
        }

        var status = await _runner.RunAsync<GetApiSpendingHandler, ApiSpendingStatus>(handler =>
            Task.Run(() => handler.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
        ApiSpendingText = DescribeSpending(status);
    }

    /// <summary>Puts a typed key into the edited settings, encrypted (called by Save).</summary>
    private void TakeTypedApiKey()
    {
        if (!string.IsNullOrWhiteSpace(ApiKeyInput))
        {
            // The key is only ever stored encrypted for this Windows user.
            Settings.AnthropicApi.KeyProtected = _secrets.Protect(ApiKeyInput.Trim());
            ApiKeyInput = string.Empty;
            IsApiKeyShown = false;
        }
    }

    /// <summary>Words the spending: today and this month against the limits, in the unit chosen.</summary>
    /// <param name="status">The spending.</param>
    /// <returns>The text.</returns>
    internal static string DescribeSpending(ApiSpendingStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        var limits = status.Limits;
        var dollars = limits.Unit == SpendingUnit.Dollars;
        double Used(UsageTotals totals) => dollars ? totals.CostUsd : totals.Tokens;
        return string.Format(CultureInfo.CurrentCulture, Strings.Api_Spending,
                   FormatSpending(Used(status.Today), dollars), FormatSpending(dollars ? limits.DailyLimitUsd : limits.DailyLimitTokens, dollars),
                   FormatSpending(Used(status.Month), dollars), FormatSpending(dollars ? limits.MonthlyLimitUsd : limits.MonthlyLimitTokens, dollars)) +
               " · " + string.Format(CultureInfo.CurrentCulture, Strings.Api_Calls, status.Today.Calls, status.Month.Calls);
    }
}
