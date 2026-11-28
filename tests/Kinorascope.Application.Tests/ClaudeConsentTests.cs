using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Usage;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>The user's opt-in before frames go to Claude: asked once when Claude Code is ready, cleared by a sign-out.</summary>
public sealed class ClaudeConsentTests
{
    private static readonly ProviderHealth Ready = new(true, @"C:\Tools\claude.exe", "2.1.330", true, "claude.ai", "pro", null, []);

    private static readonly ProviderHealth SignedOut = new(false, @"C:\Tools\claude.exe", "2.1.330", false, "none", null, null, [], SignedOut: true);

    private static readonly ProviderHealth CheckFailed = new(false, @"C:\Tools\claude.exe", null, false, null, null, null, ["'claude --version' failed"]);

    [Fact]
    public void The_question_comes_only_when_claude_code_is_ready_and_the_user_has_not_answered()
    {
        var fresh = new Settings.ClaudeSettings();
        ClaudeConsentPolicy.IsGiven(fresh).ShouldBeFalse();
        ClaudeConsentPolicy.ShouldAsk(Ready, fresh).ShouldBeTrue();
        ClaudeConsentPolicy.ShouldAsk(SignedOut, fresh).ShouldBeFalse();
        ClaudeConsentPolicy.ShouldAsk(CheckFailed, fresh).ShouldBeFalse();

        var agreed = new Settings.ClaudeSettings { FramesConsentUtc = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc) };
        ClaudeConsentPolicy.IsGiven(agreed).ShouldBeTrue();
        ClaudeConsentPolicy.ShouldAsk(Ready, agreed).ShouldBeFalse();

        var notNow = new Settings.ClaudeSettings { FramesConsentDeclined = true };
        ClaudeConsentPolicy.ShouldAsk(Ready, notNow).ShouldBeFalse();
    }

    [Fact]
    public void Only_a_sign_out_said_by_claude_code_clears_the_answer_not_a_failed_check()
    {
        var agreed = new Settings.ClaudeSettings { FramesConsentUtc = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc) };
        var notNow = new Settings.ClaudeSettings { FramesConsentDeclined = true };

        ClaudeConsentPolicy.ClearsOnSignOut(SignedOut, agreed).ShouldBeTrue();
        ClaudeConsentPolicy.ClearsOnSignOut(SignedOut, notNow).ShouldBeTrue();
        ClaudeConsentPolicy.ClearsOnSignOut(SignedOut, new Settings.ClaudeSettings()).ShouldBeFalse();
        ClaudeConsentPolicy.ClearsOnSignOut(CheckFailed, agreed).ShouldBeFalse();
        ClaudeConsentPolicy.ClearsOnSignOut(Ready, agreed).ShouldBeFalse();
    }

    [Fact]
    public async Task The_answer_is_stored_at_once_and_withdrawing_stops_every_call()
    {
        var settings = new FakeSettings();
        var clock = new FakeClock { UtcNow = new DateTime(2026, 11, 22, 18, 30, 0, DateTimeKind.Utc) };
        var handler = new SetClaudeConsentHandler(settings, clock, NullLogger<SetClaudeConsentHandler>.Instance);

        await handler.HandleAsync(ClaudeConsentChoice.Give, "test", TestContext.Current.CancellationToken);
        settings.Current.Claude.FramesConsentUtc.ShouldBe(clock.UtcNow);
        settings.Current.Claude.FramesConsentDeclined.ShouldBeFalse();

        await handler.HandleAsync(ClaudeConsentChoice.Withdraw, "test", TestContext.Current.CancellationToken);
        settings.Current.Claude.FramesConsentUtc.ShouldBeNull();
        settings.Current.Claude.FramesConsentDeclined.ShouldBeTrue();
        ClaudeConsentPolicy.ShouldAsk(Ready, settings.Current.Claude).ShouldBeFalse();

        await handler.HandleAsync(ClaudeConsentChoice.Decline, "test", TestContext.Current.CancellationToken);
        settings.Current.Claude.FramesConsentUtc.ShouldBeNull();
        settings.Current.Claude.FramesConsentDeclined.ShouldBeTrue();
    }

    [Fact]
    public async Task A_check_runs_the_self_test_only_after_the_user_agreed()
    {
        var settings = new FakeSettings();
        var check = Substitute.For<IAiProviderHealthCheck>();
        check.CheckAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(Ready);
        var handler = new CheckProviderHealthHandler(check, settings, NullLogger<CheckProviderHealthHandler>.Instance);

        await handler.HandleAsync(true, TestContext.Current.CancellationToken);
        await check.Received(1).CheckAsync(false, Arg.Any<CancellationToken>());

        settings.Current.Claude.FramesConsentUtc = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
        await handler.HandleAsync(true, TestContext.Current.CancellationToken);
        await check.Received(1).CheckAsync(true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Signing_out_of_claude_code_clears_the_consent_so_the_next_sign_in_asks_again()
    {
        var settings = new FakeSettings();
        settings.Current.Claude.FramesConsentUtc = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
        var check = Substitute.For<IAiProviderHealthCheck>();
        check.CheckAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(CheckFailed, SignedOut, Ready);
        var handler = new CheckProviderHealthHandler(check, settings, NullLogger<CheckProviderHealthHandler>.Instance);

        // A failed check leaves the answer alone.
        await handler.HandleAsync(false, TestContext.Current.CancellationToken);
        settings.Current.Claude.FramesConsentUtc.ShouldNotBeNull();

        // Claude Code says it is signed out: the answer goes.
        await handler.HandleAsync(false, TestContext.Current.CancellationToken);
        settings.Current.Claude.FramesConsentUtc.ShouldBeNull();
        settings.Current.Claude.FramesConsentDeclined.ShouldBeFalse();

        // Signed in again: the question comes.
        var health = await handler.HandleAsync(false, TestContext.Current.CancellationToken);
        ClaudeConsentPolicy.ShouldAsk(health, settings.Current.Claude).ShouldBeTrue();
    }
}
