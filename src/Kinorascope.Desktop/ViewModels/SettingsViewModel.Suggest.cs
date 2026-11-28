using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// Settings → Encode → <i>How Analyse &amp; suggest chooses</i>: the weakest sample, the suggested point,
/// balancing, and what the finished encodes taught — the aim of each encoder from the verifications (C1) and the threshold learned from
/// the user's choices (C2), which he can forget.
/// </summary>
public sealed partial class SettingsViewModel
{
    /// <summary>Gets the points the suggestion can be.</summary>
    public IReadOnlyList<SuggestChoice> SuggestChoices { get; } = [SuggestChoice.Balanced, SuggestChoice.Smallest];

    /// <summary>Gets or sets what the verifications teach (the aim of each encoder), or why nothing yet.</summary>
    [ObservableProperty]
    public partial string CalibrationText { get; set; } = string.Empty;

    /// <summary>Gets or sets what was learned from the user's choices, or how many are still needed.</summary>
    [ObservableProperty]
    public partial string LearnedText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether there are choices to forget.</summary>
    [ObservableProperty]
    public partial bool CanForgetChoices { get; set; }

    /// <summary>Reads what the finished encodes taught (C1, C2).</summary>
    /// <returns>A task.</returns>
    private async Task RefreshTuningAsync()
    {
        try
        {
            var tuning = await _runner.RunAsync<GetSuggestionTuningHandler, SuggestionTuning>(handler => handler.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
            var c = CultureInfo.CurrentCulture;
            CalibrationText = tuning.Aims.Count > 0
                ? string.Format(c, Strings.Settings_EncodeCalibrated,
                    string.Join(", ", tuning.Aims.Where(aim => aim.Encoder != VideoEncoder.QuickSync || tuning.Aims.Count == 1)
                        .Select(aim => string.Format(c, Strings.Settings_EncodeAimItem, QualityPolicy.EncoderName(aim.Encoder), aim.Offset))),
                    tuning.VerifiedEncodes)
                : string.Format(c, Strings.Settings_EncodeCalibratedNone, tuning.VerifiedEncodes);
            LearnedText = tuning.LearnedPerDoubling is { } learned
                ? string.Format(c, Strings.Settings_EncodeLearned, tuning.Choices, learned)
                : string.Format(c, Strings.Settings_EncodeLearnedNotYet, tuning.Choices);
            CanForgetChoices = tuning.Choices > 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _logger.LogWarning(ex, "What the finished encodes taught Analyse & suggest could not be read");
            CalibrationText = string.Empty;
            LearnedText = string.Empty;
        }
    }

    /// <summary>Forgets the user's choices so far: only their next encodes count (stored at once).</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task ForgetChoicesAsync()
    {
        if (!await _dialogs.ConfirmAsync(Strings.Settings_EncodeLearnReset, Strings.Settings_EncodeLearnResetQuestion, Strings.Settings_EncodeLearnReset, Strings.Common_Cancel)
                .ConfigureAwait(true))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var stored = Clone(_store.Current);
        stored.Encode.LearnSinceUtc = now;
        await _store.SaveAsync(stored).ConfigureAwait(true);
        Settings.Encode.LearnSinceUtc = now;
        _logger.LogInformation("Analyse & suggest: the user's choices before {Since:u} are forgotten", now);
        await RefreshTuningAsync().ConfigureAwait(true);
    }
}
