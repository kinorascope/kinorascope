using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>
/// The speed of the simple settings: a stored speed reloads as the same choice, and reopening an entry and applying it never changes a
/// preset nobody touched (a saved Balanced came back as <em>Fit in the time budget</em> and the preview swapped slow for medium).
/// </summary>
public sealed class SpeedChoiceTests
{
    [Theory]
    [InlineData(EncodeSpeed.Fast)]
    [InlineData(EncodeSpeed.Balanced)]
    [InlineData(EncodeSpeed.Thorough)]
    public void A_fixed_speed_reloads_as_the_same_choice(EncodeSpeed speed)
    {
        var stored = TranscodeSettings.Default with { Preset = SpeedChoice.PresetOf(speed)!.Value, FitTimeBudget = false };

        SpeedChoice.Of(stored).ShouldBe(speed);
    }

    [Fact]
    public void A_stored_slow_is_balanced_not_the_time_budget()
    {
        SpeedChoice.Of(TranscodeSettings.Default with { Preset = X265Preset.Slow }).ShouldBe(EncodeSpeed.Balanced);

        // A new entry's defaults show the speed it will be encoded at.
        SpeedChoice.Of(TranscodeSettings.Default).ShouldBe(EncodeSpeed.Balanced);
    }

    [Theory]
    [InlineData(X265Preset.Fast)]
    [InlineData(X265Preset.Medium)]
    [InlineData(X265Preset.Slow)]
    [InlineData(X265Preset.Slower)]
    [InlineData(X265Preset.VerySlow)]
    public void Fit_in_the_time_budget_reloads_as_itself_whatever_preset_it_chose(X265Preset chosen) =>
        SpeedChoice.Of(TranscodeSettings.Default with { Preset = chosen, FitTimeBudget = true }).ShouldBe(EncodeSpeed.FitBudget);

    [Fact]
    public void The_presets_set_only_by_hand_show_the_nearest_speed()
    {
        SpeedChoice.ForPreset(X265Preset.Fast).ShouldBe(EncodeSpeed.Fast);
        SpeedChoice.ForPreset(X265Preset.VerySlow).ShouldBe(EncodeSpeed.Thorough);
        SpeedChoice.PresetOf(EncodeSpeed.FitBudget).ShouldBeNull();
    }

    [Fact]
    public void A_reloaded_time_budget_keeps_its_preset_until_the_user_changes_the_speed_goal_or_encoder()
    {
        // Stored with slow; the budget would now give medium (another film was measured, the budget changed).
        SpeedChoice.PreviewPreset(EncodeSpeed.FitBudget, changedByUser: false, X265Preset.Slow, X265Preset.Medium, VideoEncoder.X265, TranscodeGoal.Balanced)
            .ShouldBe(X265Preset.Slow);
        SpeedChoice.PreviewPreset(EncodeSpeed.FitBudget, changedByUser: true, X265Preset.Slow, X265Preset.Medium, VideoEncoder.X265, TranscodeGoal.Balanced)
            .ShouldBe(X265Preset.Medium);
    }

    [Theory]
    [InlineData(EncodeSpeed.Fast)]
    [InlineData(EncodeSpeed.Balanced)]
    [InlineData(EncodeSpeed.Thorough)]
    public void A_fixed_speed_never_takes_the_budgets_preset(EncodeSpeed speed)
    {
        var preset = SpeedChoice.PresetOf(speed)!.Value;

        SpeedChoice.PreviewPreset(speed, changedByUser: true, preset, X265Preset.Fast, VideoEncoder.X265, TranscodeGoal.Balanced).ShouldBe(preset);
    }

    [Fact]
    public void The_budget_leaves_quick_sync_and_a_measured_quality_target_alone()
    {
        SpeedChoice.PreviewPreset(EncodeSpeed.FitBudget, true, X265Preset.Slow, X265Preset.Medium, VideoEncoder.QuickSync, TranscodeGoal.Balanced).ShouldBe(X265Preset.Slow);
        SpeedChoice.PreviewPreset(EncodeSpeed.FitBudget, true, X265Preset.Slow, X265Preset.Medium, VideoEncoder.SvtAv1, TranscodeGoal.QualityTarget).ShouldBe(X265Preset.Slow);
        SpeedChoice.PreviewPreset(EncodeSpeed.FitBudget, true, X265Preset.Slow, X265Preset.Medium, VideoEncoder.SvtAv1, TranscodeGoal.Smaller).ShouldBe(X265Preset.Medium);
    }

    [Fact]
    public void Accepting_a_suggestion_shows_the_measured_preset_as_its_speed()
    {
        var current = TranscodeSettings.Default with { Preset = X265Preset.Medium, FitTimeBudget = true };
        var suggestion = SuggestionPolicyTests.Suggestion(TranscodeSettings.Default with { Preset = X265Preset.Slow });

        var accepted = SuggestionPolicy.Apply(current, suggestion);

        accepted.Preset.ShouldBe(X265Preset.Slow);
        accepted.FitTimeBudget.ShouldBeFalse();
        SpeedChoice.Of(accepted).ShouldBe(EncodeSpeed.Balanced);
    }

    [Fact]
    public void The_speed_choice_does_not_outdate_a_suggestion()
    {
        var current = TranscodeSettings.Default with { Quality = 20 };
        var suggestion = SuggestionPolicyTests.Suggestion(current);

        SuggestionPolicy.Status(current with { FitTimeBudget = true }, suggestion).ShouldBe(SuggestionStatus.Open);
    }
}
