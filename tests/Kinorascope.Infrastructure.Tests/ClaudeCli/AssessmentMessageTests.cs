using System.Text.Json;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Assessment;
using Kinorascope.Infrastructure.ClaudeCli.Discovery;
using Kinorascope.Infrastructure.Vision;
using Kinorascope.Infrastructure.Vision.Prompts;
using Kinorascope.Infrastructure.ClaudeCli.Usage;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.ClaudeCli;

public sealed class AssessmentMessageTests
{
    private static VisionAssessmentRequest Request(string? title = "Hazelmere Rise", HdrFormat hdr = HdrFormat.Sdr, bool tonemapped = false) =>
        new(
            MediaItemId.New(),
            "sonnet",
            "low",
            [
                new VisionImage(@"I:\f\1.jpg", FrameKind.Sampled, 1, TimeSpan.FromSeconds(754)),
                new VisionImage(@"I:\f\2.jpg", FrameKind.Sampled, 2, TimeSpan.FromSeconds(3725)),
                new VisionImage(@"I:\f\c1.jpg", FrameKind.NativeCrop, 1, TimeSpan.FromSeconds(3725)),
            ],
            new VisionMetadata(title, title is null ? null : 1979, LibraryKind.Movies, "avi", "mpeg4", 720, 288, 25, 827, 0.16, 121.6, hdr, tonemapped, 2),
            AiCallPurpose.Assessment);

    [Fact]
    public void Stream_json_message_holds_one_image_block_per_frame_then_the_text()
    {
        var line = VisionMessageBuilder.BuildStreamJsonMessage(Request(), _ => [0xFF, 0xD8, 0xFF]);

        line.ShouldNotContain("\n");
        using var document = JsonDocument.Parse(line);
        var content = document.RootElement.GetProperty("message").GetProperty("content");
        content.GetArrayLength().ShouldBe(4);
        content[0].GetProperty("type").GetString().ShouldBe("image");
        content[0].GetProperty("source").GetProperty("data").GetString().ShouldBe("/9j/");
        content[3].GetProperty("type").GetString().ShouldBe("text");
    }

    [Fact]
    public void Text_contains_title_technical_context_and_image_legend()
    {
        var text = VisionText.Build(Request(), includePaths: false);

        text.ShouldContain("Movie: Hazelmere Rise (1979)");
        text.ShouldContain("avi, mpeg4, 720x288, 25 fps, 827 kbps, 0.160 bits/pixel, 122 min, 2 parts.");
        text.ShouldContain("1. full frame at 12:34");
        text.ShouldContain("2. full frame at 1:02:05");
        text.ShouldContain("3. native 1:1 crop at 1:02:05");
        text.ShouldNotContain(@"I:\f\1.jpg");
        text.ShouldNotContain("HDR");
    }

    [Fact]
    public void Withheld_title_hdr_note_and_file_paths_for_the_read_tool_fallback()
    {
        var text = VisionText.Build(Request(title: null, hdr: HdrFormat.Hdr10, tonemapped: true), includePaths: true);

        text.ShouldContain("Movie: (title withheld)");
        text.ShouldContain("HDR: Hdr10; the frames were tonemapped to SDR.");
        text.ShouldContain(@"I:\f\1.jpg");
        text.ShouldContain("Read tool");
    }

    [Fact]
    public void Structured_output_of_the_sample_becomes_a_verdict()
    {
        var transcript = StreamJsonParserTests.ParseSample("image-schema-sonnet.stream.jsonl");

        var verdict = StructuredVerdictParser.Parse(transcript.Result!.StructuredOutput, "claude-sonnet-5-5", "v1").ShouldNotBeNull();

        verdict.Score.ShouldBe(5.0);
        verdict.SourceType.ShouldBe(SourceType.DvdRip);
        verdict.Confidence.ShouldBe(0.6);
        verdict.Flags.ShouldBe(QualityFlags.None);
        verdict.Reason.ShouldStartWith("Clean widescreen frame");
        verdict.ModelId.ShouldBe("claude-sonnet-5-5");
        verdict.PromptVersion.ShouldBe("v1");
    }

    [Fact]
    public void Verdict_parser_maps_flags_frames_and_tolerates_unknown_values()
    {
        const string json = """
            {"score":1.84,"sourceType":"HDCAM","confidence":1.7,"flags":["TheaterScreenEdges","audiencesilhouettes","Sparkles"],
             "reason":" Filmed in a cinema. ","frames":[{"index":2,"score":11,"note":"heads at the bottom"},{"index":3,"note":""}]}
            """;

        var verdict = StructuredVerdictParser.Parse(json, "m", "v1").ShouldNotBeNull();

        verdict.Score.ShouldBe(1.8);
        verdict.SourceType.ShouldBe(SourceType.Unknown);
        verdict.Confidence.ShouldBe(1.0);
        verdict.Flags.ShouldBe(QualityFlags.TheaterScreenEdges | QualityFlags.AudienceSilhouettes);
        verdict.Reason.ShouldBe("Filmed in a cinema.");
        verdict.FrameNotes.Count.ShouldBe(1);
        verdict.FrameNotes[0].ShouldBe(new FrameNote(2, 10, "heads at the bottom"));
    }

    [Theory]
    [InlineData("{\"sourceType\":\"CAM\"}")]
    [InlineData("{\"score\":\"high\"}")]
    [InlineData("not json at all")]
    [InlineData("")]
    public void Verdict_without_a_numeric_score_is_rejected(string json) =>
        StructuredVerdictParser.Parse(json, "m", "v1").ShouldBeNull();

    [Fact]
    public void Verdict_inside_a_markdown_fence_is_accepted()
    {
        StructuredVerdictParser.Parse("```json\n{\"score\":6,\"sourceType\":\"dvdrip\",\"confidence\":0.8,\"flags\":[],\"reason\":\"ok\"}\n```", "m", "v1")!
            .SourceType.ShouldBe(SourceType.DvdRip);
    }

    [Fact]
    public void Prompt_library_embeds_rubric_and_a_compact_schema()
    {
        PromptLibrary.CurrentVersion.ShouldBe("v3");
        PromptLibrary.CurrentRubric.ShouldContain("Return ONLY the structured output");
        PromptLibrary.CurrentRubric.ShouldContain("Never lower the score for a low or modest bitrate by itself");
        PromptLibrary.CurrentRubric.ShouldContain("A 10 is a reference copy: nothing would be gained by getting another release of this film.");
        PromptLibrary.CurrentRubric.ShouldContain("also of a film mastered in 2K");
        PromptLibrary.CurrentSchema.ShouldNotContain("\n");
        using var schema = JsonDocument.Parse(PromptLibrary.CurrentSchema);
        schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ShouldContain("score");
        var sourceTypes = schema.RootElement.GetProperty("properties").GetProperty("sourceType").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()!).ToList();
        sourceTypes.Where(s => !Enum.TryParse<SourceType>(s, true, out var _)).ShouldBeEmpty();
        var flags = schema.RootElement.GetProperty("properties").GetProperty("flags").GetProperty("items").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()!).ToList();
        flags.Where(f => !Enum.TryParse<QualityFlags>(f, false, out var _)).ShouldBeEmpty();
    }

    [Fact]
    public void Health_check_parsers_read_version_and_only_the_needed_auth_fields()
    {
        ClaudeCliHealthCheck.ParseVersion("2.1.289 (Claude Code)\n").ShouldBe("2.1.289");
        ClaudeCliHealthCheck.ParseVersion("command not found").ShouldBeNull();

        var (loggedIn, method, subscription) = ClaudeCliHealthCheck.ParseAuthStatus(
            """{"loggedIn":true,"authMethod":"claude.ai","apiProvider":"firstParty","email":"someone@example.com","subscriptionType":"max"}""");
        loggedIn.ShouldBeTrue();
        method.ShouldBe("claude.ai");
        subscription.ShouldBe("max");
        ClaudeCliHealthCheck.ParseAuthStatus("Not logged in").LoggedIn.ShouldBeFalse();
    }

    [Fact]
    public void Only_claude_codes_own_signed_out_answer_counts_as_a_sign_out()
    {
        // What 'claude auth status' 2.1.330 prints (exit code 1) without a sign-in — paths left out.
        const string signedOut = """
            {
              "loggedIn": false,
              "authMethod": "none",
              "apiProvider": "firstParty",
              "analyticsDisabled": false,
              "loginExpiresAt": null,
              "consoleProfileSignInOffered": true
            }
            """;
        ClaudeCliHealthCheck.SaysSignedOut(signedOut).ShouldBeTrue();
        ClaudeCliHealthCheck.ParseAuthStatus(signedOut).LoggedIn.ShouldBeFalse();
        ClaudeCliHealthCheck.SaysSignedOut("""{"loggedIn":true,"authMethod":"claude.ai","subscriptionType":"max"}""").ShouldBeFalse();
        ClaudeCliHealthCheck.SaysSignedOut(string.Empty).ShouldBeFalse();
        ClaudeCliHealthCheck.SaysSignedOut("Not logged in").ShouldBeFalse();
        ClaudeCliHealthCheck.SaysSignedOut("{ broken").ShouldBeFalse();
    }

    [Theory]
    [InlineData("anthropic.claude-code-2.1.289-win32-x64", "2.1.289")]
    [InlineData("anthropic.claude-code-2.10.0-win32-x64", "2.10.0")]
    [InlineData("ms-python.python-2026.1.0", null)]
    public void Extension_folder_versions_are_parsed(string folder, string? expected) =>
        (ClaudeExecutableLocator.ParseVersion(folder)?.ToString()).ShouldBe(expected);
}
