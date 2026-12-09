using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Catalog;

public sealed class CatalogAggregateTests
{
    [Fact]
    public void Library_normalises_root_and_applies_profile_defaults()
    {
        var divx = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, TestData.Now);
        var hd = Library.Create("Movies HD", @"D:\Movies HD\", LibraryKind.Movies, ScoringProfile.HighDefinition, TestData.Now);

        divx.RootPath.ShouldBe(@"D:\Movies DivX\");
        divx.AnalysisPolicy.AiMode.ShouldBe(AiMode.AllItems);
        divx.AnalysisPolicy.Priority.ShouldBe(LibraryPriority.High);
        divx.ScoringWeights.ShouldBe(ScoringWeights.StandardDefinition);
        hd.AnalysisPolicy.AiMode.ShouldBe(AiMode.SuspectsOnly);
        hd.ScoringWeights.Ai.ShouldBe(0.50);
        divx.AnalysisPolicy.ModelAlias.ShouldBeNull("a new library follows the default model of the settings");
        divx.AnalysisPolicy.ModelOr("opus").ShouldBe("opus");
        AnalysisPolicy.Create(AiMode.AllItems, 5, "haiku", LibraryPriority.High, SeriesSamplingMode.OnePerEncodeGroup).ModelOr("opus").ShouldBe("haiku");
        Should.Throw<DomainException>(() => AnalysisPolicy.Create(AiMode.AllItems, 5, " ", LibraryPriority.High, SeriesSamplingMode.OnePerEncodeGroup));
        divx.Contains(@"D:\Movies DivX\Hazelmere Rise (1979)\Hazelmere Rise (1979).avi").ShouldBeTrue();
        divx.Contains(@"D:\Movies HD\x.mkv").ShouldBeFalse();
    }

    [Fact]
    public void Library_rejects_relative_paths_and_utc_violations()
    {
        Should.Throw<DomainException>(() => Library.Create("x", @"Movies", LibraryKind.Movies, ScoringProfile.StandardDefinition, TestData.Now));
        Should.Throw<DomainException>(() => Library.Create("x", @"D:\Movies", LibraryKind.Movies, ScoringProfile.StandardDefinition, DateTime.Now));
    }

    [Theory]
    [InlineData(@"D:\Movies DivX\", @"D:\Movies DivX\Sub\", true)]
    [InlineData(@"D:\Movies DivX\", @"d:\movies divx", true)]
    [InlineData(@"D:\Movies DivX\", @"D:\Movies HD\", false)]
    [InlineData(@"D:\Movies\", @"D:\Movies DivX\", false)]
    [InlineData(@"F:\KinorascopeData\", @"D:\Movies DivX\", false)]
    [InlineData(@"F:\", @"F:\KinorascopeData\", true)]
    public void Path_overlap_rules(string first, string second, bool overlaps) =>
        LibraryPathRules.Overlaps(first, second).ShouldBe(overlaps);

    [Fact]
    public void Media_item_sync_detects_added_changed_and_removed_files()
    {
        var item = TestData.Movie("Movie (2000)", "Movie (2000) CD1.avi", "Movie (2000) CD2.avi");
        var originalCd1 = item.Files[0];
        item.RecordProbe(originalCd1.Id, TestData.DivxProfile(), TestData.Now);

        var rescan = new Kinorascope.Domain.Catalog.Scanning.MediaItemCandidate(
            MediaItemKind.Movie,
            item.ItemKey,
            item.RelativeFolder,
            item.Title,
            null,
            [
                new(TestData.File(@"Movie (2000)\Movie (2000) CD1.avi", size: 1), 1),
                new(TestData.File(@"Movie (2000)\Movie (2000) CD3.avi"), 3),
            ],
            [],
            null);

        var result = item.ApplyScan(rescan, TestData.Now.AddDays(1));

        result.ShouldBe(new FileSyncResult(Added: 1, Changed: 1, Removed: 1));
        item.Files.Select(f => f.PartNumber).ShouldBe([1, 3]);
        item.Files[0].TechnicalProfile.ShouldBeNull("a changed file must be probed again");
        item.Files[0].NeedsProbe.ShouldBeTrue();
        item.TotalSizeBytes.ShouldBe(1 + 700_000_000);
    }

    [Fact]
    public void Unchanged_rescan_reports_no_changes_and_keeps_profile()
    {
        var item = TestData.Movie();
        item.RecordProbe(item.MainFile.Id, TestData.DivxProfile(), TestData.Now);

        var result = item.ApplyScan(TestData.MovieCandidate("Hazelmere Rise (1979)", "Hazelmere Rise (1979).avi"), TestData.Now.AddDays(1));

        result.HasChanges.ShouldBeFalse();
        item.MainFile.TechnicalProfile.ShouldNotBeNull();
        item.LastSeenAtUtc.ShouldBe(TestData.Now.AddDays(1));
    }

    [Fact]
    public void Technical_facts_are_denormalised_from_the_main_file()
    {
        var item = TestData.Movie();
        item.RecordProbe(item.MainFile.Id, TestData.DivxProfile(), TestData.Now);

        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, TestData.Now);

        item.ResolutionClass.ShouldBe(ResolutionClass.Sd);
        item.FormatLabel.ShouldBe("288p");
        item.VideoCodec.ShouldBe("mpeg4");
        item.TechnicalScore.ShouldNotBeNull();
        item.DurationSeconds!.Value.ShouldBe(7039.72, 0.01);
        item.HasProbeError.ShouldBeFalse();
    }

    [Fact]
    public void A_main_file_of_a_verified_encodes_size_is_scored_with_its_measurement()
    {
        var item = TestData.Movie("Lantern Quay (2014)", "Lantern Quay (2014).mkv");
        item.RecordProbe(item.MainFile.Id, new TechnicalProfile("matroska,webm", TimeSpan.FromHours(2), 900_000,
            TestData.Video("hevc", 1280, 536, 23.976, 10, HdrFormat.Sdr, bitrate: 522_000), [], 0), TestData.Now);

        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, VerifiedEncodes.From([(item.MainFile.SizeBytes + 1, 95.6)]), TestData.Now);
        item.TechnicalScore.ShouldBe(QualityScore.From(6.3));

        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, VerifiedEncodes.From([(item.MainFile.SizeBytes, 95.6)]), TestData.Now);
        item.TechnicalScore.ShouldBe(QualityScore.From(7.3));

        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, TestData.Now);
        item.TechnicalScore.ShouldBe(QualityScore.From(6.3));
    }

    [Fact]
    public void Probe_failure_is_remembered_until_the_file_changes()
    {
        var item = TestData.Movie();
        item.RecordProbeFailure(item.MainFile.Id, "Invalid data found", TestData.Now);
        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, TestData.Now);

        item.MainFile.NeedsProbe.ShouldBeFalse();
        item.HasProbeError.ShouldBeTrue();
        item.TechnicalScore.ShouldBeNull();
    }

    [Fact]
    public void User_verdict_and_presence_lifecycle()
    {
        var item = TestData.Movie();

        item.SetUserVerdict(UserVerdictKind.ConfirmedBad, "  CAM, audience visible ", TestData.Now);
        item.UserVerdict!.Kind.ShouldBe(UserVerdictKind.ConfirmedBad);
        item.UserVerdict.Note.ShouldBe("CAM, audience visible");

        item.MarkMissing(TestData.Now);
        item.Presence.ShouldBe(ItemPresence.Missing);

        item.ClearUserVerdict(TestData.Now);
        item.UserVerdict.ShouldBeNull();
    }

    [Theory]
    [InlineData(720, 288, ResolutionClass.Sd)]
    [InlineData(512, 384, ResolutionClass.SubSd)]
    [InlineData(1280, 534, ResolutionClass.Hd720)]
    [InlineData(1920, 804, ResolutionClass.Fhd1080)]
    [InlineData(1440, 1080, ResolutionClass.Fhd1080)]
    [InlineData(3840, 1600, ResolutionClass.Uhd2160)]
    public void Resolution_classes(int width, int height, ResolutionClass expected) =>
        ResolutionClassifier.Classify(width, height).ShouldBe(expected);

    [Fact]
    public void Format_labels_show_hdr_and_dolby_vision_profile()
    {
        TestData.UhdHdr10Profile().FormatLabel.ShouldBe("2160p HDR10");
        TestData.Video("hevc", 3840, 2160, 25, 10, HdrFormat.DolbyVision, dvProfile: 7).FormatLabel.ShouldBe("2160p DV P7");
        TestData.Av1FullHdProfile().FormatLabel.ShouldBe("1080p");
    }
}
