using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Tests;

/// <summary>Builders for domain test data based on real files measured on.</summary>
internal static class TestData
{
    public static readonly DateTime Now = new(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc);

    /// <summary><c>Hazelmere Rise (1979).avi</c>: MPEG-4 ASP 720×288, 25 fps, 827 kbps, 1 h 57 min.</summary>
    public static TechnicalProfile DivxProfile() => new(
        "avi",
        TimeSpan.FromSeconds(7039.72),
        826_923,
        Video("mpeg4", 720, 288, 25, 8, HdrFormat.Sdr, bitrate: 693_075),
        [new AudioStreamInfo("mp3", 2, null)],
        0);

    /// <summary><c>Copperline (2019).mkv</c>: AV1 Main 10-bit 1920×804, 23.976 fps, 3.1 Mbps, SDR.</summary>
    public static TechnicalProfile Av1FullHdProfile() => new(
        "matroska,webm",
        TimeSpan.FromSeconds(7139.5),
        3_098_417,
        Video("av1", 1920, 804, 23.976, 10, HdrFormat.Sdr),
        [new AudioStreamInfo("eac3", 6, "eng")],
        2);

    /// <summary><c>The Glass Orchard (2010).mkv</c>: HEVC Main 10 3840×1600 HDR10, ~18 Mbps.</summary>
    public static TechnicalProfile UhdHdr10Profile(long bitrate = 18_400_000) => new(
        "matroska,webm",
        TimeSpan.FromSeconds(8880),
        bitrate,
        Video("hevc", 3840, 1600, 23.976, 10, HdrFormat.Hdr10, colorTransfer: "smpte2084"),
        [new AudioStreamInfo("truehd", 8, "eng")],
        3);

    public static VideoStreamInfo Video(
        string codec, int width, int height, double fps, int bitDepth, HdrFormat hdr,
        long? bitrate = null, string? colorTransfer = null, int? dvProfile = null) =>
        new(codec, null, width, height, fps, bitDepth, null, null, colorTransfer, hdr, dvProfile, null, null, "progressive", bitrate);

    public static ScannedFile File(string relativePath, long size = 700_000_000, DateTime? written = null) =>
        new(relativePath, size, written ?? new DateTime(2020, 7, 14, 10, 0, 0, DateTimeKind.Utc));

    public static MediaItemCandidate MovieCandidate(string folder, params string[] fileNames)
    {
        var listing = new LibraryListing(fileNames.Select(f => File($@"{folder}\{f}")).ToList(), [], []);
        return LibraryLayoutInterpreter.Interpret(listing, LibraryKind.Movies, ScanOptions.Default).Single();
    }

    public static MediaItem Movie(string folder = "Hazelmere Rise (1979)", params string[] fileNames) =>
        MediaItem.Discover(LibraryId.New(), MovieCandidate(folder, fileNames.Length == 0 ? [$"{folder}.avi"] : fileNames), Now);

    public static AiVerdict Verdict(double score, SourceType sourceType, double confidence = 0.9, string model = "claude-sonnet-5-5", DateTime? at = null,
        string prompt = "v1") =>
        AiVerdict.Create(QualityScore.From(score), sourceType, confidence, QualityFlags.None, "test", null, model, prompt, false, null, at ?? Now);

    public static MetricsEvaluation Metrics(double score, double lowestLuma = 8, double range = 200) =>
        new(score, 5, 1.8, 5.2, lowestLuma + 2, lowestLuma, range, 9.0, 6.0, 7.0, 0, 0, MetricsScoringPolicy.Version);

    public static FrameSample Frame(int index, MediaFileId fileId, double block = 1.5, double blur = 5.0) =>
        FrameSample.Create(
            FrameKind.Sampled, index, fileId, 1, TimeSpan.FromMinutes(index * 10),
            $@"frames\f{index}.jpg", null, $@"frames\thumbs\f{index}.jpg", 720, 288,
            new FrameMetrics(90, 8, 240, 10, blur, block), TonemapMethod.None, Now);
}
