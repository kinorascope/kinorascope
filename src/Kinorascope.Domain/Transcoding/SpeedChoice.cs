namespace Kinorascope.Domain.Transcoding;

/// <summary>
/// The speed of the simple settings and the preset behind it. A fixed speed is its preset (Fast = medium, Balanced = slow, Thorough =
/// slower), so stored settings show the speed of their preset again; <em>Fit in the time budget</em> is stored as
/// <see cref="TranscodeSettings.FitTimeBudget"/> and replaces the preset with the budget's only after the user changed the speed, the goal
/// or the encoder — reopening an entry and applying it never changes a preset nobody touched (a saved slow came back as medium before,
/// 2026-11-13).
/// </summary>
public static class SpeedChoice
{
    /// <summary>Returns the speed stored settings show.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns><see cref="EncodeSpeed.FitBudget"/> when stored so, otherwise the speed of the preset.</returns>
    public static EncodeSpeed Of(TranscodeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.FitTimeBudget ? EncodeSpeed.FitBudget : ForPreset(settings.Preset);
    }

    /// <summary>Returns the fixed speed whose preset this is — the nearest one for the presets set only by hand (fast, veryslow).</summary>
    /// <param name="preset">The preset.</param>
    /// <returns>The speed.</returns>
    public static EncodeSpeed ForPreset(X265Preset preset) => preset switch
    {
        X265Preset.Fast or X265Preset.Medium => EncodeSpeed.Fast,
        X265Preset.Slow => EncodeSpeed.Balanced,
        _ => EncodeSpeed.Thorough,
    };

    /// <summary>Returns the preset of a fixed speed.</summary>
    /// <param name="speed">The speed.</param>
    /// <returns>The preset, or <see langword="null"/> for <see cref="EncodeSpeed.FitBudget"/> (the budget decides).</returns>
    public static X265Preset? PresetOf(EncodeSpeed speed) => speed switch
    {
        EncodeSpeed.Fast => X265Preset.Medium,
        EncodeSpeed.Balanced => X265Preset.Slow,
        EncodeSpeed.Thorough => X265Preset.Slower,
        _ => null,
    };

    /// <summary>
    /// Returns the preset a preview uses: the budget's for <em>Fit in the time budget</em> once the user changed the speed, the goal or the
    /// encoder — not for Quick Sync (no presets) nor for <em>Found by Analyse &amp; suggest</em> (its CRF was measured at its preset and holds
    /// only there); otherwise the preset as it is.
    /// </summary>
    /// <param name="speed">The speed shown.</param>
    /// <param name="changedByUser">Whether the user changed the speed, the goal or the encoder since the settings were loaded.</param>
    /// <param name="current">The preset now.</param>
    /// <param name="budget">The slowest preset that fits the time budget.</param>
    /// <param name="encoder">The encoder.</param>
    /// <param name="goal">The goal.</param>
    /// <returns>The preset.</returns>
    public static X265Preset PreviewPreset(EncodeSpeed speed, bool changedByUser, X265Preset current, X265Preset budget, VideoEncoder encoder, TranscodeGoal goal) =>
        speed == EncodeSpeed.FitBudget && changedByUser && encoder != VideoEncoder.QuickSync && goal != TranscodeGoal.QualityTarget ? budget : current;
}
