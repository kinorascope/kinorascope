using Kinorascope.Application.Settings;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>The theme choice: what shows, and what the switch in the navigation rail chooses.</summary>
public sealed class ThemePolicyTests
{
    [Theory]
    [InlineData(ThemeChoice.Light, false, false)]
    [InlineData(ThemeChoice.Light, true, false)]
    [InlineData(ThemeChoice.Dark, false, true)]
    [InlineData(ThemeChoice.Dark, true, true)]
    [InlineData(ThemeChoice.System, false, false)]
    [InlineData(ThemeChoice.System, true, true)]
    public void The_choice_and_windows_decide_whether_the_dark_theme_shows(ThemeChoice choice, bool windowsAppsDark, bool dark) =>
        ThemePolicy.IsDark(choice, windowsAppsDark).ShouldBe(dark);

    [Theory]
    [InlineData(ThemeChoice.Light, false, ThemeChoice.Dark)]
    [InlineData(ThemeChoice.Dark, false, ThemeChoice.Light)]
    [InlineData(ThemeChoice.System, false, ThemeChoice.Dark)]
    [InlineData(ThemeChoice.System, true, ThemeChoice.Light)]
    public void The_switch_chooses_the_other_of_what_shows_now(ThemeChoice choice, bool windowsAppsDark, ThemeChoice after) =>
        ThemePolicy.Toggle(choice, windowsAppsDark).ShouldBe(after);

    [Fact]
    public void A_new_installation_keeps_the_light_theme() => new AppSettings().General.Theme.ShouldBe(ThemeChoice.Light);
}
