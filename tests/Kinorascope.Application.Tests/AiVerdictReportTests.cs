using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>A report of a wrong AI verdict: the verdict, model and version only — opened as an e-mail or a GitHub issue.</summary>
public sealed class AiVerdictReportTests
{
    private static VerdictView Verdict(string reason = "Shaky picture with a dark band at the bottom, like a recording of a screen.") => new(
        QualityScore.FromTenths(21), SourceType.Cam, 0.62, QualityFlags.None, reason, "claude-sonnet-5-5", "v7", false, true,
        new DateTime(2026, 11, 22, 20, 15, 0, DateTimeKind.Utc), null, [new FrameNote(2, 2.0, "Heads of an audience in front of the screen.")]);

    [Fact]
    public void The_report_holds_the_verdict_model_and_version_but_no_title_or_path()
    {
        var body = AiVerdictReport.Body(Verdict(), "0.1.230");

        body.ShouldStartWith("What is wrong with this verdict:");
        body.ShouldContain("Score: 2.1 / 10");
        body.ShouldContain("class: Cam");
        body.ShouldContain("Reason: Shaky picture");
        body.ShouldContain("Frame 2: Heads of an audience");
        body.ShouldContain("Model: claude-sonnet-5-5 · prompt v7 · assessed 2026-11-22 (UTC)");
        body.ShouldContain("App: 0.1.230");
        body.ShouldNotContain(@":\");
        AiVerdictReport.Subject("0.1.230").ShouldBe("Wrong AI verdict (0.1.230)");
    }

    [Fact]
    public void A_long_reason_is_shortened_so_the_mail_link_stays_short()
    {
        var body = AiVerdictReport.Body(Verdict(new string('x', 3000)), "0.1.230");
        var mail = AiVerdictReport.Mail("support@example.org", AiVerdictReport.Subject("0.1.230"), body);

        body.Length.ShouldBeLessThan(1200);
        mail.ShouldNotBeNull().AbsoluteUri.Length.ShouldBeLessThan(2000);
    }

    [Fact]
    public void The_links_open_only_with_a_set_address_and_an_https_repository()
    {
        var body = AiVerdictReport.Body(Verdict(), "0.1.230");

        AiVerdictReport.Mail(string.Empty, "s", body).ShouldBeNull();
        AiVerdictReport.Mail("not an address", "s", body).ShouldBeNull();
        var mail = AiVerdictReport.Mail("support@example.org", "Wrong AI verdict (0.1.230)", body).ShouldNotBeNull();
        mail.Scheme.ShouldBe(Uri.UriSchemeMailto);
        mail.AbsoluteUri.ShouldStartWith("mailto:support@example.org?subject=Wrong%20AI%20verdict%20%280.1.230%29&body=");

        AiVerdictReport.Issue(string.Empty, "t", body).ShouldBeNull();
        AiVerdictReport.Issue("http://github.com/someone/app/issues", "t", body).ShouldBeNull();
        var issue = AiVerdictReport.Issue("https://github.com/someone/app/issues/", "Wrong AI verdict", body).ShouldNotBeNull();
        issue.AbsoluteUri.ShouldStartWith("https://github.com/someone/app/issues/new?template=ai-verdict.md&title=Wrong%20AI%20verdict&body=");
        issue.AbsoluteUri.ShouldEndWith("&labels=ai-verdict");
    }
}
