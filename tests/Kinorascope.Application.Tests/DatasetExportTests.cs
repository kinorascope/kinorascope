using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

public sealed class DatasetExportTests
{
    private static readonly DateTime Now = new(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Export_writes_current_analysis_history_rejections_and_linked_calls()
    {
        var seed = Seed();
        var store = new FakeStore();
        store.Libraries.Add(seed.Library);
        var writer = new MemoryExportWriter();
        var source = new DatasetSourceItem(
            seed.Item, seed.Library.Name, seed.Library.Kind, seed.Current, [seed.Current, seed.Older], [seed.OlderCall, seed.CurrentCall]);
        var handler = new ExportAnalysisDatasetHandler(
            store, new ListSource([source]), writer, new FakeClock { UtcNow = Now }, NullLogger<ExportAnalysisDatasetHandler>.Instance);

        var report = await handler.HandleAsync(new ExportAnalysisDatasetCommand(null, "dataset-test"), null, TestContext.Current.CancellationToken);

        report.Items.ShouldBe(1);
        report.Frames.ShouldBe(3);       // 2 current + 1 superseded
        report.Rejections.ShouldBe(1);
        report.AiCalls.ShouldBe(2);
        writer.Files.Keys.ShouldBe(["items.jsonl", "items.csv", "frames.csv", "rejections.csv", "ai-calls.csv", "README.md"], ignoreOrder: true);

        var json = writer.Files["items.jsonl"].Trim();
        json.ShouldNotContain("\n");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        root.GetProperty("schema").GetString().ShouldBe(DatasetItemRecord.CurrentSchema);
        var analysis = root.GetProperty("analysis");
        analysis.GetProperty("isCurrent").GetBoolean().ShouldBeTrue();
        analysis.GetProperty("metrics").GetProperty("policyVersion").GetString().ShouldBe(MetricsScoringPolicy.Version);
        analysis.GetProperty("scoreBreakdown").GetProperty("capApplied").GetDouble().ShouldBe(2.5);
        analysis.GetProperty("verdicts")[0].GetProperty("sourceType").GetString().ShouldBe("Cam");
        analysis.GetProperty("verdicts")[0].GetProperty("isEffective").GetBoolean().ShouldBeTrue();
        var history = root.GetProperty("history").EnumerateArray().ShouldHaveSingleItem();
        history.GetProperty("status").GetString().ShouldBe("Superseded");
        history.GetProperty("rejections")[0].GetProperty("reason").GetString().ShouldBe("DecodeArtefact");
        root.GetProperty("seekStatus").GetString().ShouldBe("Broken");
        root.GetProperty("aiCalls")[0].GetProperty("analysisId").GetGuid().ShouldBe(seed.Older.Id.Value);   // linked via its verdict
        root.GetProperty("aiCalls")[1].GetProperty("analysisId").GetGuid().ShouldBe(seed.Current.Id.Value); // from its trace
        root.GetProperty("aiCalls")[1].GetProperty("trace").GetProperty("promptText").GetString().ShouldBe("Movie: Movie (2009)");
        root.GetProperty("priority").GetProperty("signals").EnumerateArray().Select(e => e.GetString()).ShouldContain("LiftedBlacksEverywhere");
        root.GetProperty("technical").GetProperty("policyVersion").GetString().ShouldBe(TechnicalScoringPolicy.Version);
        root.GetProperty("files")[0].GetProperty("profile").GetProperty("container").GetString().ShouldBe("avi");

        var itemCsv = writer.Lines("items.csv");
        itemCsv.Count.ShouldBe(2);
        itemCsv[0].ShouldStartWith("item_id,library,kind,title");
        itemCsv[0].Split(',').Length.ShouldBe(DatasetRecordBuilder.ItemColumns.Count);
        itemCsv[1].ShouldContain("Movie (2009)");
        itemCsv[1].ShouldContain(",Cam,");
        itemCsv[1].ShouldEndWith(",Broken,0,0,0,1"); // seek status, hybrid frames, rejections (current), decode artefacts, earlier analyses
        writer.Lines("frames.csv").Count.ShouldBe(4);
        var rejections = writer.Lines("rejections.csv");
        rejections.Count.ShouldBe(2);
        rejections[1].ShouldContain(",false,Sampled,"); // not current
        var callCsv = writer.Lines("ai-calls.csv");
        callCsv[2].ShouldContain("Base64StreamJson");
        callCsv[2].ShouldContain(",27062,"); // image bytes
        writer.Files["README.md"].ShouldContain("metrics-v1");
        writer.Files["README.md"].ShouldContain("From Text/CSV");
    }

    [Fact]
    public void Item_without_analysis_has_empty_analysis_columns()
    {
        var seed = Seed();
        var record = DatasetRecordBuilder.Build(new DatasetSourceItem(seed.Item, "Movies DivX", LibraryKind.Movies, null, [], []));

        record.Analysis.ShouldBeNull();
        record.SeekStatus.ShouldBeNull();
        DatasetRecordBuilder.ItemRow(record).ShouldEndWith(",0,,,,,,,,0"); // 0 calls, then empty tokens/cost/seek/hybrid/rejections, 0 history
    }

    [Fact]
    public void Csv_quotes_separators_and_uses_invariant_numbers()
    {
        Csv.Line("A, B", 4.5, "say \"hi\"", null, true, new DateTime(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc))
            .ShouldBe("\"A, B\",4.5,\"say \"\"hi\"\"\",,true,2026-10-04T12:00:00Z");
    }

    private static Seeded Seed()
    {
        var library = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, Now);
        var candidate = LibraryLayoutInterpreter.Interpret(
            new LibraryListing([new ScannedFile(@"Movie (2009)\Movie (2009).avi", 700, Now)], [], []), LibraryKind.Movies, ScanOptions.Default).Single();
        var item = MediaItem.Discover(library.Id, candidate, Now);
        item.RecordProbe(item.MainFile.Id, Profiles.Divx(), Now);
        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, Now);

        // Older analysis: one decode-artefact rejection, a verdict produced by a call recorded before traces existed.
        var older = QualityAnalysis.Start(item.Id, 0, item.TechnicalScore, Now.AddHours(-2));
        older.RecordRejection(new FrameRejection(FrameKind.Sampled, 1, 1, 783.8, FrameRejectionReason.DecodeArtefact,
            new FrameMetrics(128, 98, 181, 0.2, 2.1, 13.9), FrameSeekMode.Fast, null));
        older.AddFrame(FrameSample.Create(FrameKind.Sampled, 1, item.MainFile.Id, 1, TimeSpan.FromSeconds(800),
            "o\\f1.jpg", null, "o\\thumbs\\f1.jpg", 720, 288, new FrameMetrics(70, 10, 230, 8, 5.0, 1.8), TonemapMethod.None, Now.AddHours(-2)));
        older.MarkFramesCaptured(MetricsScoringPolicy.Default.Evaluate(older.SampledFrames.Select(f => f.Metrics).ToList(), ResolutionClass.Sd), Now.AddHours(-2));
        var olderCall = AiUsageRecord.Create(Now.AddHours(-2), AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", item.Id, new TokenUsage(2, 0, 3500, 240, 0),
            1_000_000, 0.013, 2600, 2, true, null, null, null);
        older.RecordAiVerdict(AiVerdict.Create(QualityScore.From(4.8), SourceType.DvdRip, 0.5, QualityFlags.None, "soft", [], "claude-sonnet-5-5", "v1",
            false, olderCall.Id, Now.AddHours(-2)), Now.AddHours(-2));
        older.Score(ScoringPolicy.Default, library.ScoringWeights, Now.AddHours(-2));
        older.Supersede(Now.AddHours(-1));

        var current = QualityAnalysis.Start(item.Id, 1, item.TechnicalScore, Now);
        foreach (var index in new[] { 1, 2 })
        {
            current.AddFrame(FrameSample.Create(FrameKind.Sampled, index, item.MainFile.Id, 1, TimeSpan.FromSeconds(600 * index),
                $"a\\f{index}.jpg", null, $"a\\thumbs\\f{index}.jpg", 720, 288, new FrameMetrics(60, 40, 150, 6, 5.5, 2.4), TonemapMethod.None, Now));
        }

        current.MarkFramesCaptured(MetricsScoringPolicy.Default.Evaluate(current.SampledFrames.Select(f => f.Metrics).ToList(), ResolutionClass.Sd), Now);
        var trace = AiCallTrace.Create("sonnet", "low", "Base64StreamJson", true, current.Id.Value, "Movie: Movie (2009)",
            [new AiImageTrace(FrameKind.Sampled, 1, 600, 720, 288, 27_062)], "{}");
        var currentCall = AiUsageRecord.Create(Now, AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", item.Id, new TokenUsage(2, 0, 4000, 250, 0),
            1_000_000, 0.0136, 2700, 2, true, null, new QuotaWindow(0.3, Now.AddHours(2)), new QuotaWindow(0.4, Now.AddDays(2)), trace);
        current.RecordAiVerdict(AiVerdict.Create(QualityScore.From(4.0), SourceType.Cam, 0.9, QualityFlags.AudienceSilhouettes, "heads",
            [new FrameNote(1, 1.0, "heads")], "claude-sonnet-5-5", "v1", false, currentCall.Id, Now), Now);
        current.Score(ScoringPolicy.Default, library.ScoringWeights, Now);
        item.ApplyQualitySummary(QualitySummary.From(current), Now);
        return new Seeded(library, item, current, older, currentCall, olderCall);
    }

    private sealed record Seeded(
        Library Library, MediaItem Item, QualityAnalysis Current, QualityAnalysis Older, AiUsageRecord CurrentCall, AiUsageRecord OlderCall);

    private sealed class ListSource(IReadOnlyList<DatasetSourceItem> items) : IAnalysisDatasetSource
    {
        public async IAsyncEnumerable<DatasetSourceItem> ReadAsync(LibraryId libraryId, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var item in items.Where(i => i.Item.LibraryId == libraryId))
            {
                await Task.Yield();
                yield return item;
            }
        }
    }

    internal sealed class MemoryExportWriter : IExportWriter
    {
        public Dictionary<string, string> Files { get; } = [];

        public List<(string Source, string Target)> Copies { get; } = [];

        public List<string> Lines(string file) => Files[file].Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

        public IExportFolder CreateFolder(string folderName) => new Folder(this, folderName);

        private sealed class Folder(MemoryExportWriter owner, string name) : IExportFolder
        {
            public string AbsolutePath => @"I:\exports\" + name;

            public TextWriter CreateText(string fileName, bool byteOrderMark = false) => new CapturingWriter(text => owner.Files[fileName] = text);

            public string CopyInto(string sourcePath, string subfolder, string fileName)
            {
                owner.Copies.Add((sourcePath, $"{subfolder}/{fileName}"));
                return $"{subfolder}/{fileName}";
            }
        }

        private sealed class CapturingWriter : StringWriter
        {
            private readonly Action<string> _onDispose;

            public CapturingWriter(Action<string> onDispose)
            {
                _onDispose = onDispose;
                NewLine = "\n";
            }

            protected override void Dispose(bool disposing)
            {
                _onDispose(ToString());
                base.Dispose(disposing);
            }
        }
    }
}
