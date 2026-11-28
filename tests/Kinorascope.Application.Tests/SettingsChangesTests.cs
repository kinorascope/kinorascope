using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>What the log says when the settings of a queue entry are saved.</summary>
public sealed class SettingsChangesTests
{
    [Fact]
    public void Every_changed_setting_is_named_with_its_old_and_new_value()
    {
        var before = TranscodeSettings.Default with { Quality = 20, Goal = TranscodeGoal.QualityTarget };

        SettingsChanges.Describe(before, before with { Quality = 21 }).ShouldBe("Quality 20 → 21");
        SettingsChanges.Describe(before, before).ShouldBe("no change");
        SettingsChanges.Describe(before, before with { Preset = X265Preset.Slower, Tune = "grain", ExcludedAudioLanguages = ["ger"] })
            .ShouldBe("Preset Slow → Slower; Tune - → grain; ExcludedAudioLanguages [] → [\"ger\"]");
        SettingsChanges.Describe(before, before with { TrackChoices = [new TrackChoice(3, TrackAction.Drop)] })
            .ShouldBe("TrackChoices [] → [{\"Index\":3,\"Action\":\"Drop\"}]");
    }
}
