using Kinorascope.Infrastructure.ClaudeCli.Protocol;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.ClaudeCli;

public sealed class LimitErrorTextParserTests
{
    private static readonly DateTime Afternoon = new(2026, 10, 4, 14, 0, 0, DateTimeKind.Local);

    [Theory]
    [InlineData("You've hit your session limit · resets 3:45pm", true)]
    [InlineData("Claude usage limit reached. Your limit will reset at 5pm", true)]
    [InlineData("You've reached your weekly limit · resets Oct 7, 9am", true)]
    [InlineData("OK", false)]
    [InlineData("Clean widescreen frame, no theater artifacts.", false)]
    [InlineData(null, false)]
    public void Recognises_limit_messages(string? text, bool expected) =>
        LimitErrorTextParser.IsLimitMessage(text).ShouldBe(expected);

    [Fact]
    public void Reset_later_today()
    {
        LimitErrorTextParser.ParseResetUtc("You've hit your session limit · resets 3:45pm", Afternoon)
            .ShouldBe(new DateTime(2026, 10, 4, 15, 45, 0, DateTimeKind.Local).ToUniversalTime());
    }

    [Fact]
    public void Reset_time_already_passed_today_means_tomorrow()
    {
        LimitErrorTextParser.ParseResetUtc("resets 1am", Afternoon)
            .ShouldBe(new DateTime(2026, 10, 5, 1, 0, 0, DateTimeKind.Local).ToUniversalTime());
    }

    [Fact]
    public void Reset_with_an_explicit_date()
    {
        LimitErrorTextParser.ParseResetUtc("You've reached your weekly limit · resets Oct 7, 9am", Afternoon)
            .ShouldBe(new DateTime(2026, 10, 7, 9, 0, 0, DateTimeKind.Local).ToUniversalTime());
    }

    [Fact]
    public void Twelve_am_and_pm_are_handled()
    {
        LimitErrorTextParser.ParseResetUtc("resets 12pm", new DateTime(2026, 10, 4, 8, 0, 0, DateTimeKind.Local))
            .ShouldBe(new DateTime(2026, 10, 4, 12, 0, 0, DateTimeKind.Local).ToUniversalTime());
        LimitErrorTextParser.ParseResetUtc("resets 12am", Afternoon)
            .ShouldBe(new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Local).ToUniversalTime());
    }

    [Fact]
    public void No_time_gives_null()
    {
        LimitErrorTextParser.ParseResetUtc("You've hit your session limit", Afternoon).ShouldBeNull();
    }
}
