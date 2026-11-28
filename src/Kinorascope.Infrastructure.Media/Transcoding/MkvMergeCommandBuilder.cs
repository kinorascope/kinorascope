using System.Globalization;
using System.Xml.Linq;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>
/// Builds the last stage of an encode: mkvmerge puts the encoded video, every prepared audio and subtitle
/// track (each from its own file, in the source's order) and the source's chapters, attachments (fonts) and global tags into the
/// <c>.partial.mkv</c>. mkvmerge interleaves the tracks by time — audio is stored next to its video, so a player that seeks finds
/// both (FFmpeg's join with the subtitles read from the same input stored the audio of one film up to
/// 85 s ahead) — writes the index (cues) and fresh track statistics. Pure.
/// </summary>
internal static class MkvMergeCommandBuilder
{
    /// <summary>The GoPro clip's telemetry and timecode in the work folder.</summary>
    internal const string TelemetryFile = "telemetry.mov";

    /// <summary>The GoPro clip's global tags in the work folder.</summary>
    internal const string TagsFile = "gopro-tags.xml";

    /// <summary>The GoPro clip's HiLight marks as Matroska chapters in the work folder.</summary>
    internal const string ChaptersFile = "gopro-chapters.xml";

    /// <summary>Writes frame times in mkvmerge's timestamp format v2 (one time in milliseconds per frame, ascending).</summary>
    /// <param name="seconds">The frame times in seconds, ascending.</param>
    /// <returns>The file's text.</returns>
    public static string TimestampsV2(IEnumerable<double> seconds)
    {
        ArgumentNullException.ThrowIfNull(seconds);
        var text = new System.Text.StringBuilder("# timestamp format v2\n");
        foreach (var time in seconds)
        {
            text.Append((time * 1000).ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Builds mkvpropedit's arguments that set the video track's default duration (the frame rate players and FFprobe read).</summary>
    /// <param name="file">The file to edit (the <c>.partial.mkv</c>).</param>
    /// <param name="timing">The source's frame rate.</param>
    /// <returns>The arguments, or <see langword="null"/> without a frame rate.</returns>
    public static IReadOnlyList<string>? DefaultDuration(string file, VideoTiming? timing) =>
        timing is { RateNumerator: > 0, RateDenominator: > 0 }
            ? [file, "--edit", "track:v1", "--set", string.Create(CultureInfo.InvariantCulture, $"default-duration={Math.Round(1e9 * timing.RateDenominator / timing.RateNumerator):0}")]
            : null;

    /// <summary>The raw video's frame times for mkvmerge (timestamp format v2) in the work folder.</summary>
    internal const string VideoTimestampsFile = "video-timestamps.txt";

    /// <summary>Builds the arguments.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="video">The encoded video: <c>video.mkv</c>, or the raw HEVC with the converted Dolby Vision metadata.</param>
    /// <param name="rawVideo">
    /// Whether <paramref name="video"/> is a raw HEVC stream: it gets its frame times from <paramref name="videoTimestamps"/> (every frame
    /// at its own time), or — without them — the frame rate and the video's offset (every frame on the regular rhythm).
    /// </param>
    /// <param name="tracks">The prepared tracks in the source's order (audio first, then subtitles).</param>
    /// <param name="outputPath">The <c>.partial.mkv</c>.</param>
    /// <param name="videoTimestamps">The raw video's frame times (<see cref="VideoTimestampsFile"/>, absolute — the video's offset included), or <see langword="null"/>.</param>
    /// <returns>The arguments (without the executable).</returns>
    public static IReadOnlyList<string> Build(TranscodePlan plan, string video, bool rawVideo, IReadOnlyList<TrackFile> tracks, string outputPath, string? videoTimestamps = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(tracks);
        var args = new List<string> { "--gui-mode", "--output", outputPath };
        if (rawVideo && videoTimestamps is not null)
        {
            // Measured (2026-11-24): a fixed frame duration put an off-grid source's frames back on the grid (8 ms); the timestamp
            // file keeps each frame's own time, its offset included (--sync is not applied to a timestamp file). mkvmerge then writes
            // no default duration — mkvpropedit sets it afterwards (FfmpegTranscoder), or the frame rate would read 500/21.
            args.AddRange(["--timestamps", "0:" + videoTimestamps]);
        }
        else if (rawVideo && plan.Source.Timing is { RateNumerator: > 0, RateDenominator: > 0 } timing)
        {
            args.AddRange(["--default-duration", string.Create(CultureInfo.InvariantCulture, $"0:{timing.RateNumerator}/{timing.RateDenominator}p")]);
            if (timing.VideoOffsetSeconds > 0)
            {
                args.AddRange(["--sync", string.Create(CultureInfo.InvariantCulture, $"0:{Math.Round(timing.VideoOffsetSeconds * 1000)}")]);
            }
        }

        args.Add(video);
        foreach (var track in tracks)
        {
            // Language and title travel in the track's file; the flags are set here so no file's default decides: the default from the
            // plan (one per kind), forced from the source.
            args.AddRange(["--default-track-flag", Flag(track.Plan.IsDefault), "--forced-display-flag", Flag(track.Plan.Track.IsForced), track.FileName]);
        }

        if (TakesExtrasFromSource(plan.Source))
        {
            args.AddRange(["--no-video", "--no-audio", "--no-subtitles", "--no-buttons", "--no-track-tags", plan.Source.Path]);
        }

        // A GoPro clip: the recording date as the file's date, the date and the camera as global tags, the telemetry attached.
        if (plan.GoPro is { } goPro)
        {
            if (goPro.Date is { } date)
            {
                args.AddRange(["--date", date.FileDateUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)]);
            }

            if (goPro.Tags.Count > 0)
            {
                args.AddRange(["--global-tags", TagsFile]);
            }

            if (goPro.HasHiLights)
            {
                args.AddRange(["--chapters", ChaptersFile]);
            }

            args.AddRange(["--attachment-name", GoProPolicy.TelemetryAttachmentName, "--attachment-mime-type", "video/quicktime",
                "--attachment-description", GoProPolicy.TelemetryAttachmentDescription, "--attach-file", TelemetryFile]);
        }

        return args;
    }

    /// <summary>Returns the Matroska global tags of a GoPro encode (target 50, the whole file).</summary>
    /// <param name="goPro">The GoPro output.</param>
    /// <returns>The XML.</returns>
    internal static string TagsXml(GoProOutput goPro)
    {
        ArgumentNullException.ThrowIfNull(goPro);
        var tags = new XElement("Tags", new XElement("Tag",
            new XElement("Targets", new XElement("TargetTypeValue", 50)),
            goPro.Tags.Select(pair => new XElement("Simple", new XElement("Name", pair.Key), new XElement("String", pair.Value)))));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + Environment.NewLine + tags;
    }

    /// <summary>Returns the HiLight marks of a GoPro encode as Matroska chapters (<c>HiLight 1</c>, <c>HiLight 2</c>, … at their starts).</summary>
    /// <param name="goPro">The GoPro output.</param>
    /// <returns>The XML.</returns>
    internal static string ChaptersXml(GoProOutput goPro)
    {
        ArgumentNullException.ThrowIfNull(goPro);
        var chapters = new XElement("Chapters", new XElement("EditionEntry",
            (goPro.HiLights ?? []).Select((start, i) => new XElement("ChapterAtom",
                new XElement("ChapterTimeStart", start.ToString(@"hh\:mm\:ss\.fffffff", CultureInfo.InvariantCulture) + "00"),
                new XElement("ChapterDisplay",
                    new XElement("ChapterString", string.Create(CultureInfo.InvariantCulture, $"HiLight {i + 1}")),
                    new XElement("ChapterLanguage", "und"))))));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + Environment.NewLine + chapters;
    }

    /// <summary>
    /// Returns whether the source is read for its chapters, attachments, global tags and title: a Matroska source always, any other
    /// one only when it has chapters or attachments (an AVI gives nothing, and a container mkvmerge cannot read would stop the mux); never a
    /// GoPro clip — mkvmerge does not read its HiLight marks, which come as their own chapters file.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <returns><see langword="true"/> to add the source as the last input.</returns>
    internal static bool TakesExtrasFromSource(TranscodeSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.GoPro is null &&
               (source.Container.Contains("matroska", StringComparison.OrdinalIgnoreCase) || source.ChapterCount > 0 || source.AttachmentCount > 0);
    }

    private static string Flag(bool value) => value ? "0:1" : "0:0";
}
