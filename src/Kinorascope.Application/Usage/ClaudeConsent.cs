using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Settings;

namespace Kinorascope.Application.Usage;

/// <summary>What the user answered to the question whether frames may be sent to Claude.</summary>
public enum ClaudeConsentChoice
{
    /// <summary>Agreed: Claude is turned on.</summary>
    Give = 0,

    /// <summary><i>Not now</i>: Claude stays off and the app does not ask again by itself.</summary>
    Decline = 1,

    /// <summary>Turned Claude off after agreeing (Settings): no further call goes to Claude.</summary>
    Withdraw = 2,
}

/// <summary>
/// The user's opt-in before frames go to Anthropic (Microsoft Store policy 10.5.2): no call goes to Claude until the user agreed; the
/// question comes when Claude Code is found and signed in and the user has neither agreed nor said <i>Not now</i>; a sign-out seen by
/// the check clears both, so the next sign-in asks again (pure; tested).
/// </summary>
public static class ClaudeConsentPolicy
{
    /// <summary>Returns whether the user agreed to send frames to Claude.</summary>
    /// <param name="claude">The Claude settings.</param>
    /// <returns><see langword="true"/> when calls may go to Claude.</returns>
    public static bool IsGiven(ClaudeSettings claude)
    {
        ArgumentNullException.ThrowIfNull(claude);
        return claude.FramesConsentUtc is not null;
    }

    /// <summary>Returns whether the app should ask now.</summary>
    /// <param name="health">The last check of Claude Code.</param>
    /// <param name="claude">The Claude settings.</param>
    /// <returns><see langword="true"/> when Claude Code is ready and the user has not answered yet.</returns>
    public static bool ShouldAsk(ProviderHealth health, ClaudeSettings claude)
    {
        ArgumentNullException.ThrowIfNull(health);
        ArgumentNullException.ThrowIfNull(claude);
        return health.IsAvailable && claude.FramesConsentUtc is null && !claude.FramesConsentDeclined;
    }

    /// <summary>Returns whether a check clears the answer: Claude Code said it is signed out and an answer is stored.</summary>
    /// <param name="health">The check.</param>
    /// <param name="claude">The Claude settings.</param>
    /// <returns><see langword="true"/> when the stored answer is cleared.</returns>
    public static bool ClearsOnSignOut(ProviderHealth health, ClaudeSettings claude)
    {
        ArgumentNullException.ThrowIfNull(health);
        ArgumentNullException.ThrowIfNull(claude);
        return health.SignedOut && (claude.FramesConsentUtc is not null || claude.FramesConsentDeclined);
    }
}

/// <summary>Stores the user's answer at once (not with Settings → <i>Save</i>) and logs it.</summary>
/// <param name="settings">Settings store.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class SetClaudeConsentHandler(ISettingsStore settings, IClock clock, ILogger<SetClaudeConsentHandler> logger)
{
    /// <summary>Stores the answer.</summary>
    /// <param name="choice">The answer.</param>
    /// <param name="origin">Where it was given (for the log), e.g. <c>start question</c>, <c>Settings</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task HandleAsync(ClaudeConsentChoice choice, string origin, CancellationToken cancellationToken)
    {
        var current = settings.Current;
        switch (choice)
        {
            case ClaudeConsentChoice.Give:
                current.Claude.FramesConsentUtc = clock.UtcNow;
                current.Claude.FramesConsentDeclined = false;
                break;
            case ClaudeConsentChoice.Decline:
            case ClaudeConsentChoice.Withdraw:
                current.Claude.FramesConsentUtc = null;
                current.Claude.FramesConsentDeclined = true;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(choice), choice, null);
        }

        await settings.SaveAsync(current, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Claude consent: {Choice} ({Origin}) — {State}", choice, origin,
            choice == ClaudeConsentChoice.Give ? "frames may be sent to Claude" : "no call goes to Claude");
    }
}
