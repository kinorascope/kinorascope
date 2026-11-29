using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// Whether Claude can be used (the app is fully usable without Claude — Claude is an extra; its own parts hide,
/// its actions grey out): a way to Claude is ready — an Anthropic API key is stored and the API is on, or the Claude Code CLI is found and
/// signed in (Full edition) — <b>and the user agreed to send frames to Claude</b> (one consent for both ways). Checked in
/// the background at start (<c>claude --version</c> and <c>claude auth status</c> — no model call, no quota), again on Settings →
/// <i>Check again</i> and after the CLI path changed, and set off when a call reports the CLI missing or signed out. Until the first
/// check ends Claude counts as not connected. When Claude Code is ready and the user has not answered yet, the question is asked
/// once (<see cref="ClaudeConsentPolicy.ShouldAsk"/>); a sign-out seen by a check clears the answer, so the next sign-in asks again.
/// Changes are raised on the UI thread.
/// </summary>
/// <param name="runner">Use-case runner.</param>
/// <param name="settings">Settings (the stored answer).</param>
/// <param name="dialogs">Dialogs (the question).</param>
/// <param name="services">The online services: without a built-in AI service, or with it turned off, nothing is checked or asked.</param>
/// <param name="logger">Logger.</param>
public sealed partial class AiCapability(UseCaseRunner runner, ISettingsStore settings, DialogService dialogs, OnlineServiceRegistry services, ILogger<AiCapability> logger)
    : ObservableObject
{
    private Task<bool>? _check;
    private ProviderHealth? _health;
    private bool _asking;

    /// <summary>Gets a value indicating whether Claude assessments can run (ready and agreed).</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; private set; }

    /// <summary>Gets a value indicating whether a way to Claude is ready (whether or not the user agreed).</summary>
    [ObservableProperty]
    public partial bool IsReady { get; private set; }

    /// <summary>Gets a value indicating whether Claude Code answers with the plan's usage limits (the quota widget and card).</summary>
    [ObservableProperty]
    public partial bool HasPlanLimits { get; private set; }

    /// <summary>Gets a value indicating whether the Anthropic API is ready: on, with a key stored.</summary>
    [ObservableProperty]
    public partial bool IsApiReady { get; private set; }

    /// <summary>Gets a value indicating whether the user agreed to send frames to Claude.</summary>
    [ObservableProperty]
    public partial bool HasConsent { get; private set; }

    /// <summary>Gets a value indicating whether a check is running.</summary>
    [ObservableProperty]
    public partial bool IsChecking { get; private set; }

    /// <summary>Gets the state for Settings (connected, off until agreed, not found, not signed in, checking).</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; } = Strings.Claude_StatusChecking;

    /// <summary>Gets the consent line for Settings (agreed on a date, or off).</summary>
    [ObservableProperty]
    public partial string ConsentText { get; private set; } = string.Empty;

    /// <summary>Runs the first check, or returns the one that ran.</summary>
    /// <returns><see langword="true"/> when Claude is connected.</returns>
    public Task<bool> EnsureCheckedAsync() => _check ??= CheckCoreAsync();

    /// <summary>Checks again (Settings → <i>Check again</i>, a changed CLI path).</summary>
    /// <returns><see langword="true"/> when Claude is connected.</returns>
    public Task<bool> CheckAgainAsync() => _check = CheckCoreAsync();

    /// <summary>A call found the CLI missing or signed out: Claude is not connected until the next check.</summary>
    /// <param name="reason">What the call reported.</param>
    public void MarkUnavailable(string? reason)
    {
        if (!IsAvailable)
        {
            return;
        }

        // The call that reported it was Claude Code's; the API, when ready, keeps Claude available.
        logger.LogWarning("Claude Code is not connected any more: {Reason}", reason);
        HasPlanLimits = false;
        IsAvailable = IsApiReady && HasConsent;
        StatusText = Strings.Claude_StatusLost;
    }

    /// <summary>
    /// Asks whether frames may be sent to Claude (Settings → <i>Turn on Claude…</i>, or by itself after a check) and stores the answer.
    /// </summary>
    /// <param name="origin">Where the question came from (for the log).</param>
    /// <returns><see langword="true"/> when the user agreed.</returns>
    public async Task<bool> AskConsentAsync(string origin)
    {
        if (_asking)
        {
            return HasConsent;
        }

        _asking = true;
        try
        {
            // Several paragraphs: wrapped in the wide form of the message box (a plain string is sized for a one-line question).
            var text = new System.Windows.Controls.TextBlock { Text = ConsentQuestion(), TextWrapping = System.Windows.TextWrapping.Wrap };
            var agreed = await dialogs.ConfirmAsync(Strings.Consent_Title, text, Strings.Consent_Agree, Strings.Consent_NotNow).ConfigureAwait(true);
            await runner.RunAsync<SetClaudeConsentHandler>(handler =>
                handler.HandleAsync(agreed ? ClaudeConsentChoice.Give : ClaudeConsentChoice.Decline, origin, CancellationToken.None)).ConfigureAwait(true);
            Apply();
            return agreed;
        }
        finally
        {
            _asking = false;
        }
    }

    /// <summary>Turns Claude off (Settings): no further call goes to Claude until the user agrees again.</summary>
    /// <returns>A task.</returns>
    public async Task WithdrawConsentAsync()
    {
        await runner.RunAsync<SetClaudeConsentHandler>(handler =>
            handler.HandleAsync(ClaudeConsentChoice.Withdraw, "Settings", CancellationToken.None)).ConfigureAwait(true);
        Apply();
    }

    private async Task<bool> CheckCoreAsync()
    {
        if (services.State(AppFeature.AiVerdicts) == FeatureState.TurnedOff)
        {
            // The user turned the AI service off (Settings → Online services): nothing is checked or asked, Claude's parts hide.
            _health = null;
            Apply();
            StatusText = Strings.Claude_StatusTurnedOff;
            logger.LogInformation("Claude Code is turned off in Settings → Online services — Claude's parts are hidden");
            return false;
        }

        if (!services.Edition.Offers(AppFeature.AiVerdicts))
        {
            // No AI service is built into this edition: nothing to check, nothing to ask; Claude's parts stay hidden.
            Apply();
            StatusText = string.Empty;
            logger.LogInformation("No AI service is built into this edition — Claude's parts are hidden");
            return false;
        }

        IsChecking = true;
        StatusText = Strings.Claude_StatusChecking;
        try
        {
            // Claude Code is checked only where it is built in and on; the API needs no call — a stored key and the switch.
            _health = services.IsOn(ServiceId.ClaudeCode)
                ? await runner.RunAsync<CheckProviderHealthHandler, ProviderHealth>(handler => handler.HandleAsync(false, CancellationToken.None)).ConfigureAwait(true)
                : null;
            Apply();
            logger.LogInformation("Claude {State}", IsAvailable ? "is connected" : IsReady ? "is ready but off — the user has not agreed to send frames"
                : "is not connected — its parts are hidden and its actions off");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The Claude Code check failed — Claude Code counts as not connected");
            _health = null;
            Apply();
            StatusText = string.Format(CultureInfo.CurrentCulture, Strings.Claude_StatusNotWorking, ex.Message);
        }
        finally
        {
            IsChecking = false;
        }

        var claude = settings.Current.Claude;
        if (IsReady && claude.FramesConsentUtc is null && !claude.FramesConsentDeclined)
        {
            await AskConsentAsync("after the check").ConfigureAwait(true);
        }

        return IsAvailable;
    }

    /// <summary>The consent question's text, naming the ways to Claude that are on.</summary>
    private string ConsentQuestion()
    {
        var api = services.IsOn(ServiceId.AnthropicApi);
        var claudeCode = services.IsOn(ServiceId.ClaudeCode);
        var (way, cost) = (api, claudeCode) switch
        {
            (true, true) => (Strings.Consent_WayBoth, Strings.Consent_CostBoth),
            (false, true) => (Strings.Consent_WayClaudeCode, Strings.Consent_CostClaudeCode),
            _ => (Strings.Consent_WayApi, Strings.Consent_CostApi),
        };
        return string.Format(CultureInfo.CurrentCulture, Strings.Consent_Text, way, cost);
    }

    /// <summary>Shows the last check together with the stored answer.</summary>
    private void Apply()
    {
        var claude = settings.Current.Claude;
        HasConsent = ClaudeConsentPolicy.IsGiven(claude);
        ConsentText = claude.FramesConsentUtc is { } agreed
            ? string.Format(CultureInfo.CurrentCulture, Strings.Consent_Given, agreed.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
            : Strings.Consent_None;
        IsApiReady = services.IsOn(ServiceId.AnthropicApi) && !string.IsNullOrWhiteSpace(settings.Current.AnthropicApi.KeyProtected);
        var cliReady = _health?.IsAvailable == true;
        IsReady = cliReady || IsApiReady;
        IsAvailable = IsReady && HasConsent;
        HasPlanLimits = cliReady && HasConsent;
        if (_health is not { } health)
        {
            StatusText = IsApiReady ? (HasConsent ? Strings.Claude_StatusApiReady : Strings.Claude_StatusApiNoConsent) : Strings.Claude_StatusApiNoKey;
            return;
        }

        StatusText = health switch
        {
            { IsAvailable: true } when !HasConsent => string.Format(CultureInfo.CurrentCulture, Strings.Claude_StatusOffNoConsent, health.Version),
            { IsAvailable: true } => string.Format(CultureInfo.CurrentCulture, Strings.Claude_StatusConnected, health.Version, health.SubscriptionType ?? health.AuthMethod),
            { ExecutablePath: null } => Strings.Claude_StatusNotFound,
            { IsLoggedIn: false } => string.Format(CultureInfo.CurrentCulture, Strings.Claude_StatusNotSignedIn, health.Version ?? "?"),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.Claude_StatusNotWorking, string.Join(" ", health.Messages)),
        };
    }
}
