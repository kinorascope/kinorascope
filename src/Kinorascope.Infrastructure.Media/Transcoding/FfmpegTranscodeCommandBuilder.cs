using System.Globalization;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>Which FFmpeg run of an encode is built.</summary>
internal enum TranscodePass
{
    /// <summary>The only run of a constant-quality encode.</summary>
    Single = 0,

    /// <summary>First pass of a two-pass encode (video only, statistics, no output file).</summary>
    First = 1,

    /// <summary>Second pass of a two-pass encode (the real output).</summary>
    Second = 2,
}

/// <summary>Paths a command refers to.</summary>
/// <param name="SourcePath">Source (read only).</param>
/// <param name="OutputPath">Output file (the <c>.partial.mkv</c> in the encode folder, or a sample in the data folder).</param>
/// <param name="StatsPath">Two-pass statistics file (data folder), when two passes run.</param>
/// <param name="Hdr10PlusJsonName">File name (relative to the working directory) of the HDR10+ metadata, when it is kept.</param>
internal sealed record TranscodePaths(string SourcePath, string OutputPath, string? StatsPath, string? Hdr10PlusJsonName);

/// <summary>A cut of the source for test segments and verification samples.</summary>
/// <param name="Start">Start in the source.</param>
/// <param name="Duration">Length.</param>
internal sealed record TranscodeCut(TimeSpan Start, TimeSpan Duration);

/// <summary>One audio or subtitle track prepared on its own: its plan and its file in the work folder.</summary>
/// <param name="Plan">The track's plan.</param>
/// <param name="FileName">File name relative to the work folder (<c>audio-01.mka</c>, <c>subtitles-03.mks</c>).</param>
internal sealed record TrackFile(TrackPlan Plan, string FileName)
{
    /// <summary>Returns the file name of a track.</summary>
    /// <param name="plan">The track's plan.</param>
    /// <returns>The file name.</returns>
    public static TrackFile For(TrackPlan plan) =>
        new(plan, plan.Track.Kind == TrackKind.Audio
            ? string.Create(CultureInfo.InvariantCulture, $"audio-{plan.Track.Index:00}.mka")
            : string.Create(CultureInfo.InvariantCulture, $"subtitles-{plan.Track.Index:00}.mks"));
}

/// <summary>
/// Builds the FFmpeg argument lists of an encode from a <see cref="TranscodePlan"/> (pure):
/// the video alone (in one piece or one part at a time) and the join of the parts, every kept audio and subtitle track into a file
/// of its own; mkvmerge puts them together (<see cref="MkvMergeCommandBuilder"/>). Every path is a separate argument; paths never go
/// into filter or <c>-x265-params</c> values (the <c>:</c> of <c>I:\</c> would split them) — the HDR10+ file is passed relative to
/// the working directory and the two-pass statistics through <c>-x265-stats</c>.
/// </summary>
internal static partial class FfmpegTranscodeCommandBuilder
{
    private const string ResetTime = "setpts=PTS-STARTPTS";

    /// <summary>
    /// The side branch of a part's filter that writes the time of its first picture into the log: one line per part, and the
    /// encoded frames stay the same (compared frame by frame).
    /// </summary>
    private const string FirstPictureReport = "split[part][first];[first]select='eq(n\\,0)',showinfo,nullsink;[part]";

    /// <summary>Longest distance between two AV1 keyframes in seconds (a player seeks as with x265).</summary>
    internal const double Av1KeyframeSeconds = 10;

    /// <summary>
    /// The encoder counts on the source's clock (Matroska: milliseconds) instead of its own frame rate: a frame keeps its source time
    /// even where the source is off the frame-rate grid. Measured on a concert film (2026-11-24): from frame 72 every
    /// frame sits 8 ms later than <c>n / 24</c>; with the frame-rate time base FFmpeg rounded them back onto the grid (3.000 instead of
    /// 3.008 s) — in parts and in one piece alike — the joined video failed its 5 ms check and 12:43 h of parts were thrown away.
    /// The frame rate the encoder works with stays the stream's (x265 / SVT-AV1: 24 / 1).
    /// </summary>
    internal static readonly string[] SourceClock = ["-enc_time_base:v:0", "demux"];

    // Statistics tags copied from a Matroska source would describe the old stream; they are cleared on every re-encoded stream.
    private static readonly string[] StatisticsTags =
    [
        "BPS", "DURATION", "NUMBER_OF_FRAMES", "NUMBER_OF_BYTES", "_STATISTICS_TAGS", "_STATISTICS_WRITING_APP", "_STATISTICS_WRITING_DATE_UTC",
    ];

    /// <summary>
    /// Builds a run of the video in one piece (the whole film, or a cut for test segments): the video stream alone, its timestamps
    /// kept (<c>-fps_mode passthrough</c>) so it lines up with the separately prepared tracks.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="paths">Paths (output = <c>video.mkv</c> in the work folder, or a sample).</param>
    /// <param name="pass">Which run.</param>
    /// <param name="cut">A cut of the source (test segment), or <see langword="null"/> for the whole film.</param>
    /// <param name="film">
    /// Whether this is the film's own video (not a test segment): its encoder then counts on the source's clock
    /// (<see cref="SourceClock"/>). Test segments keep their command — their measured samples are stored under it.
    /// </param>
    /// <returns>The arguments (without the executable).</returns>
    public static IReadOnlyList<string> Build(TranscodePlan plan, TranscodePaths paths, TranscodePass pass, TranscodeCut? cut = null, bool film = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(paths);
        var args = Header(verboseLog: cut is null);
        if (cut is not null)
        {
            args.AddRange(["-ss", Seconds(cut.Start)]);
        }

        args.AddRange(["-i", paths.SourcePath]);
        if (cut is not null)
        {
            args.AddRange(["-t", Seconds(cut.Duration)]);
        }

        args.AddRange(["-map", $"0:{plan.Source.VideoIndex}", "-map_metadata", "-1", "-map_chapters", "-1",
            "-c", "copy", "-max_muxing_queue_size", "4096", "-fps_mode:v:0", "passthrough"]);

        // A copied video (a GoPro clip that does not pay off) stays "-c copy": every packet as in the source (measured: the same MD5).
        if (!plan.Settings.CopyVideo)
        {
            if (film)
            {
                args.AddRange(SourceClock);
            }

            AddVideo(args, plan, paths, pass);
        }

        if (pass == TranscodePass.First)
        {
            args.AddRange(["-f", "null", "NUL"]);
        }
        else
        {
            args.AddRange(["-f", "matroska", paths.OutputPath]);
        }

        return args;
    }

    /// <summary>
    /// Builds the run that prepares audio or subtitle tracks: one read of the source, every track into a Matroska file of
    /// its own — copied, or audio converted as planned (MP4 text subtitles become SRT). Language, title and flags come along with
    /// the stream; a converted track gets its new title. Timestamps stay on the source's clock (counted from the file start, like
    /// the video), so mkvmerge lines everything up.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="tracks">The tracks and their files (relative to the working directory).</param>
    /// <returns>The arguments.</returns>
    public static IReadOnlyList<string> BuildTracks(TranscodePlan plan, IReadOnlyList<TrackFile> tracks)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(tracks);
        var args = Header(verboseLog: true);
        args.AddRange(["-i", plan.Source.Path]);
        foreach (var track in tracks)
        {
            // "-map_metadata -1" alone drops the stream's language and title too (measured) — they are mapped back explicitly.
            var index = track.Plan.Track.Index.ToString(CultureInfo.InvariantCulture);
            args.AddRange(["-map", $"0:{index}", "-map_metadata", "-1", "-map_metadata:s:0", $"0:s:{index}", "-map_chapters", "-1", "-c", "copy"]);
            AddTrack(args, track.Plan);
            args.AddRange(["-f", "matroska", track.FileName]);
        }

        return args;
    }

    /// <summary>
    /// Builds the run that keeps a GoPro clip's telemetry: the GPMF track (first, so it is stream 0 for the check) and the
    /// timecode track copied into a QuickTime file of their own — the attachment of the encode. MOV takes both tracks as they are (an MP4
    /// refuses the timecode track — FFmpeg ticket #8338, measured with 8.1); the packets keep their times, so the telemetry can be put back
    /// into a GoPro-style MP4 (measured: every packet identical).
    /// </summary>
    /// <param name="plan">The plan (with its GoPro output).</param>
    /// <param name="fileName">The file in the working directory.</param>
    /// <returns>The arguments.</returns>
    public static IReadOnlyList<string> BuildTelemetry(TranscodePlan plan, string fileName)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var goPro = plan.GoPro ?? throw new ArgumentException("The plan keeps no GoPro telemetry.", nameof(plan));
        var args = Header(verboseLog: true);
        args.AddRange(["-i", plan.Source.Path, "-map", $"0:{goPro.TelemetryIndex.ToString(CultureInfo.InvariantCulture)}"]);
        if (goPro.TimecodeIndex is { } timecode)
        {
            args.AddRange(["-map", $"0:{timecode.ToString(CultureInfo.InvariantCulture)}"]);
        }

        args.AddRange(["-c", "copy", "-copy_unknown", "-map_metadata", "0", "-f", "mov", fileName]);
        return args;
    }

    /// <summary>
    /// Builds the join of the finished video parts (concat list with each part's length, no re-encode) into the video of the encode.
    /// The video keeps its place on the source's clock (<c>-itsoffset</c> = the video's start after the file start).
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="concatListPath">The concat list of the finished parts (work folder).</param>
    /// <param name="outputPath">The joined video (<c>video.mkv</c> in the work folder).</param>
    /// <param name="videoStart">The first frame's time after the file start as measured on the source, or <see langword="null"/> for the probed start.</param>
    /// <returns>The arguments.</returns>
    public static IReadOnlyList<string> BuildVideoJoin(TranscodePlan plan, string concatListPath, string outputPath, double? videoStart = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var args = Header(verboseLog: true);
        args.AddRange(["-f", "concat", "-safe", "0"]);
        if ((videoStart ?? plan.Source.Timing?.VideoOffsetSeconds) is > 0.0005 and var offset)
        {
            args.AddRange(["-itsoffset", Precise(offset)]);
        }

        args.AddRange(["-i", concatListPath, "-map", "0:v:0", "-map_metadata", "-1", "-map_chapters", "-1", "-c", "copy"]);
        ClearStatistics(args, "v:0");
        args.AddRange(["-f", "matroska", outputPath]);
        return args;
    }

    /// <summary>
    /// Builds the run of one part of an encode in parts: video only, input seek to half a frame before the part's first
    /// frame (frame-exact), stopped after the part's frame count; the last part runs to the end of the film.
    /// </summary>
    /// <param name="plan">The plan (the source must have a constant frame rate — <see cref="PartPolicy.OnePieceReason"/>).</param>
    /// <param name="paths">Paths (output = the part file in the work folder).</param>
    /// <param name="part">The part.</param>
    /// <param name="runUp">
    /// Seconds decoded before the part's seek point and cut off again: for a part that started late with the plain seek. 0 for
    /// the plain seek.
    /// </param>
    /// <returns>The arguments.</returns>
    public static IReadOnlyList<string> BuildPart(TranscodePlan plan, TranscodePaths paths, EncodePart part, double runUp = 0)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(part);
        var timing = plan.Source.Timing ?? throw new InvalidOperationException("Encoding in parts needs the source's frame timing.");
        var args = Header(verboseLog: true);
        var filter = ResetTime;
        if (PartPolicy.SeekSeconds(part, timing) is { } seek)
        {
            var back = EffectiveRunUp(seek, runUp);
            args.AddRange(["-ss", Precise(seek - back)]);
            filter = (back > 0 ? $"trim=start={Precise(back)}," : string.Empty) + FirstPictureReport + ResetTime;
        }

        // Every part starts at time 0: after the half-frame seek the frames would sit on half-frame times, which the encoder rounds
        // into duplicates (measured: decode errors at every join); reset, they are exact multiples of the frame time again.
        args.AddRange(["-i", paths.SourcePath, "-map", $"0:{plan.Source.VideoIndex}", "-map_metadata", "-1", "-map_chapters", "-1",
            "-c", "copy", "-max_muxing_queue_size", "4096", "-fps_mode:v:0", "passthrough", "-filter:v:0", filter, .. SourceClock]);
        AddVideo(args, plan, paths, TranscodePass.Single);
        if (part.Frames is { } frames)
        {
            args.AddRange(["-frames:v:0", frames.ToString(CultureInfo.InvariantCulture)]);
        }

        args.AddRange(["-f", "matroska", paths.OutputPath]);
        return args;
    }

    /// <summary>
    /// Builds the short run that tells where a part's first picture really lies: decoded from further back and cut at the seek
    /// point by time, which does not depend on the key frame a plain seek lands on.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="seek">The part's seek point.</param>
    /// <param name="back">Seconds before it to start decoding (<see cref="EffectiveRunUp"/>).</param>
    /// <returns>The arguments; the picture's time, less <paramref name="back"/>, is read with <see cref="ParseFirstPicture"/>.</returns>
    public static IReadOnlyList<string> BuildFirstPictureProbe(TranscodePlan plan, double seek, double back)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return ["-hide_banner", "-nostdin", "-loglevel", "info", "-ss", Precise(seek - back), "-i", plan.Source.Path, "-map", $"0:{plan.Source.VideoIndex}", "-an", "-sn",
            "-frames:v", "1", "-filter:v", $"trim=start={Precise(back)},showinfo", "-f", "null", "-"];
    }

    /// <summary>Returns how many seconds of a run-up fit before a seek point (the film starts at 0).</summary>
    /// <param name="seek">The part's seek point.</param>
    /// <param name="runUp">The run-up asked for.</param>
    /// <returns>The run-up used.</returns>
    public static double EffectiveRunUp(double seek, double runUp) => Math.Clamp(runUp, 0, Math.Max(0, seek));

    /// <summary>
    /// Reads the time of a part's first picture from FFmpeg's log (<see cref="FirstPictureReport"/>): seconds after the point the run
    /// started reading from.
    /// </summary>
    /// <param name="line">A line of FFmpeg's log.</param>
    /// <returns>The time, or <see langword="null"/> for any other line.</returns>
    public static double? ParseFirstPicture(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!line.Contains("Parsed_showinfo", StringComparison.Ordinal) || FirstPictureLine().Match(line) is not { Success: true } match)
        {
            return null;
        }

        return double.TryParse(match.Groups["time"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var time) ? time : null;
    }

    /// <summary>
    /// Returns the concat list of finished parts with their lengths: measured on the source's frame times (a part ends where the
    /// next one starts), or frames ÷ frame rate.
    /// </summary>
    /// <param name="parts">File names (relative to the list) and lengths in seconds, in order.</param>
    /// <returns>The list content.</returns>
    public static string ConcatList(IEnumerable<(string FileName, double Seconds)> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var text = new System.Text.StringBuilder("ffconcat version 1.0\n");
        foreach (var (fileName, seconds) in parts)
        {
            // The part files are the app's own simple names (part-0001.mkv); a quote would end the quoted name.
            text.Append("file '").Append(fileName.Replace("'", string.Empty, StringComparison.Ordinal)).Append("'\n");
            text.Append("duration ").Append(Precise(seconds)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Returns the x265 parameters of a plan (recommended set + HDR signalling + the user's extras).</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="paths">Paths (HDR10+ metadata name).</param>
    /// <param name="pass">Which run.</param>
    /// <returns>The <c>-x265-params</c> value.</returns>
    public static string X265Params(TranscodePlan plan, TranscodePaths paths, TranscodePass pass)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(paths);
        var settings = plan.Settings;
        var recommended = settings.UseRecommendedParams ? QualityPolicy.RecommendedParams(plan.Hdr.IsHdr) : [];
        var hdr = new List<KeyValuePair<string, string>>();
        if (plan.Hdr.BaseFormat == HdrFormat.Hdr10)
        {
            hdr.Add(new("colorprim", "bt2020"));
            hdr.Add(new("transfer", "smpte2084"));
            hdr.Add(new("colormatrix", "bt2020nc"));
            if (plan.Source.Hdr10?.MasterDisplay is { } masterDisplay)
            {
                hdr.Add(new("master-display", masterDisplay));
            }

            if (plan.Source.Hdr10?.MaxCll is { } maxCll)
            {
                hdr.Add(new("max-cll", maxCll));
            }

            if (plan.Hdr.Mode == HdrMode.KeepHdr10Plus && paths.Hdr10PlusJsonName is { } json)
            {
                hdr.Add(new("dhdr10-info", json));
            }
        }
        else if (plan.Hdr.BaseFormat == HdrFormat.Hlg)
        {
            hdr.Add(new("colorprim", "bt2020"));
            hdr.Add(new("transfer", "arib-std-b67"));
            hdr.Add(new("colormatrix", "bt2020nc"));
        }

        var pass1 = pass == TranscodePass.First ? new List<KeyValuePair<string, string>> { new("slow-firstpass", "0") } : [];
        return X265ParamsPolicy.Merge(recommended, hdr, X265ParamsPolicy.Parse(settings.ExtraX265Params), pass1);
    }

    private static List<string> Header(bool verboseLog)
    {
        // The full encode logs at "verbose" (≈ 90 lines per run: stream mapping, x265 settings, frame statistics) for the encode log.
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-nostats", "-progress", "pipe:1", "-stats_period", "1" };
        if (verboseLog)
        {
            args.AddRange(["-loglevel", "level+verbose"]);
        }

        return args;
    }

    private static void AddVideo(List<string> args, TranscodePlan plan, TranscodePaths paths, TranscodePass pass)
    {
        var settings = plan.Settings;
        if (settings.Encoder == VideoEncoder.QuickSync)
        {
            args.AddRange(["-c:v:0", "hevc_qsv", "-preset", "veryslow", "-profile:v:0", "main10", "-pix_fmt:v:0", "p010le"]);
            if (settings.RateControl == RateControlMode.Bitrate && plan.VideoKbps is { } qsvKbps)
            {
                args.AddRange(["-b:v:0", Kbps(qsvKbps)]);
            }
            else
            {
                args.AddRange(["-global_quality:v:0", Number(settings.Quality), "-look_ahead_depth", "40", "-extbrc", "1"]);
            }

            AddColourTags(args, plan.Hdr);
            ClearStatistics(args, "v:0");
            return;
        }

        if (settings.Encoder == VideoEncoder.SvtAv1)
        {
            AddAv1(args, plan);
            return;
        }

        args.AddRange(["-c:v:0", "libx265", "-preset:v:0", QualityPolicy.Name(settings.Preset), "-pix_fmt:v:0", "yuv420p10le", "-profile:v:0", "main10"]);
        if (plan.IsTwoPass && plan.VideoKbps is { } kbps)
        {
            args.AddRange(["-b:v:0", Kbps(kbps), "-pass", pass == TranscodePass.First ? "1" : "2", "-x265-stats", paths.StatsPath ?? "x265-stats.log"]);
        }
        else
        {
            args.AddRange(["-crf:v:0", Number(settings.Quality)]);
        }

        if (plan.Vbv is { } vbv)
        {
            args.AddRange(["-maxrate:v:0", Kbps(vbv.Maxrate), "-bufsize:v:0", Kbps(vbv.Bufsize)]);
        }

        if (settings.Tune is { } tune)
        {
            args.AddRange(["-tune:v:0", tune]);
        }

        // Dolby Vision profile 8.x is re-created from the decoder's per-frame RPUs (FFmpeg ≥ 7.1 libx265 "dolbyvision"; "auto" never
        // triggers from the command line, so it is forced); everything else is written without DV signalling.
        if (plan.Hdr.Mode == HdrMode.KeepDolbyVision && pass != TranscodePass.First)
        {
            args.AddRange(["-dolbyvision:v:0", "1"]);
        }

        args.AddRange(["-x265-params:v:0", X265Params(plan, paths, pass)]);
        AddColourTags(args, plan.Hdr);
        ClearStatistics(args, "v:0");
    }

    /// <summary>
    /// SVT-AV1: 10-bit, the speed's preset, CRF (capped by the VBV maximum rate — SVT-AV1's capped CRF) or a
    /// one-pass VBR bitrate (no two-pass in FFmpeg's wrapper), keyframes at most 10 s apart. HDR10's static metadata comes from the
    /// decoded frames (measured: mastering display and content light reach the output); Dolby Vision is never written.
    /// </summary>
    private static void AddAv1(List<string> args, TranscodePlan plan)
    {
        var settings = plan.Settings;
        args.AddRange(["-c:v:0", "libsvtav1", "-preset:v:0", QualityPolicy.SvtAv1Preset(settings.Preset).ToString(CultureInfo.InvariantCulture), "-pix_fmt:v:0", "yuv420p10le"]);
        if (plan.VideoKbps is { } kbps)
        {
            args.AddRange(["-b:v:0", Kbps(kbps)]);
        }
        else
        {
            // libsvtav1's CRF is a whole number.
            args.AddRange(["-crf:v:0", Number(Math.Round(settings.Quality, MidpointRounding.AwayFromZero))]);
            if (plan.Vbv is { } vbv)
            {
                args.AddRange(["-maxrate:v:0", Kbps(vbv.Maxrate), "-bufsize:v:0", Kbps(vbv.Bufsize)]);
            }
        }

        var frameRate = plan.Source.Video.FrameRate > 0 ? plan.Source.Video.FrameRate : 24;
        args.AddRange(["-g:v:0", Math.Max(1, (int)Math.Round(frameRate * Av1KeyframeSeconds)).ToString(CultureInfo.InvariantCulture)]);

        // "auto" would carry a Dolby Vision source's RPUs into AV1 (profile 10) — the plan keeps the HDR10 base only.
        args.AddRange(["-dolbyvision:v:0", "0"]);
        AddColourTags(args, plan.Hdr);
        ClearStatistics(args, "v:0");
    }

    private static void AddColourTags(List<string> args, HdrPlan hdr)
    {
        switch (hdr.BaseFormat)
        {
            case HdrFormat.Hdr10:
                args.AddRange(["-color_primaries:v:0", "bt2020", "-color_trc:v:0", "smpte2084", "-colorspace:v:0", "bt2020nc"]);
                break;
            case HdrFormat.Hlg:
                args.AddRange(["-color_primaries:v:0", "bt2020", "-color_trc:v:0", "arib-std-b67", "-colorspace:v:0", "bt2020nc"]);
                break;
        }
    }

    private static void AddTrack(List<string> args, TrackPlan track)
    {
        if (track.Track.Kind == TrackKind.Audio)
        {
            const string spec = "a:0";
            if (track.Action == TrackAction.Convert && track.Codec is { } codec && track.Kbps is { } kbps && track.Channels is { } channels)
            {
                args.AddRange([$"-c:{spec}", EncoderName(codec), $"-b:{spec}", Kbps(kbps), $"-ac:{spec}", channels.ToString(CultureInfo.InvariantCulture)]);
                if (codec == AudioCodec.Opus)
                {
                    // libopus maps 5.1(side) only with the surround mapping family and a 5.1 layout.
                    args.AddRange([$"-mapping_family:{spec}", channels > 2 ? "1" : "0"]);
                    if (channels == 6)
                    {
                        args.AddRange([$"-filter:{spec}", "aformat=channel_layouts=5.1"]);
                    }
                }

                if (track.Title is { } title)
                {
                    args.AddRange([$"-metadata:s:{spec}", $"title={title}"]);
                }

                ClearStatistics(args, spec);
            }
        }
        else if (track.Track.Codec == "mov_text")
        {
            // MP4 text subtitles cannot be stored in Matroska as they are.
            args.AddRange(["-c:s:0", "srt"]);
        }
    }

    private static void ClearStatistics(List<string> args, string spec)
    {
        foreach (var tag in StatisticsTags)
        {
            args.AddRange([$"-metadata:s:{spec}", $"{tag}=", $"-metadata:s:{spec}", $"{tag}-eng="]);
        }
    }

    private static string EncoderName(AudioCodec codec) => codec switch
    {
        AudioCodec.Eac3 => "eac3",
        AudioCodec.Opus => "libopus",
        AudioCodec.Aac => "aac",
        _ => "ac3",
    };

    private static string Kbps(int kbps) => kbps.ToString(CultureInfo.InvariantCulture) + "k";

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Seconds(TimeSpan value) => value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Precise(double seconds) => seconds.ToString("0.######", CultureInfo.InvariantCulture);

    [System.Text.RegularExpressions.GeneratedRegex(@"\bn:\s*0\s+pts:.*?\bpts_time:(?<time>-?[0-9.]+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex FirstPictureLine();
}
