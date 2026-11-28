namespace Kinorascope.Domain.Transcoding;

/// <summary>One part of an encode in parts: a frame range of the source encoded by its own FFmpeg run.</summary>
/// <param name="Number">1-based part number.</param>
/// <param name="StartFrame">First frame (0-based) of the source.</param>
/// <param name="Frames">Number of frames, or <see langword="null"/> for the last part (everything to the end of the film).</param>
public sealed record EncodePart(int Number, long StartFrame, long? Frames)
{
    /// <summary>Gets a value indicating whether this is the last part.</summary>
    public bool IsLast => Frames is null;

    /// <summary>
    /// Gets the input seek in seconds from the start of the file, measured on the source's real frame times (half way between the
    /// part's first frame and the frame before it — <see cref="PartPolicy.Place"/>), or <see langword="null"/> for the nominal seek.
    /// </summary>
    public double? Seek { get; init; }

    /// <summary>
    /// Gets the part's length on the source's real frame times (its first frame to the next part's first frame — the concat list
    /// places the next part there), or <see langword="null"/> for frames ÷ frame rate.
    /// </summary>
    public double? Duration { get; init; }
}

/// <summary>
/// Resumable encodes: the video is encoded in parts of about five minutes of film, each part a
/// separate FFmpeg run that starts frame-exactly (input seek to half a frame before its first frame) and stops after its frame count.
/// Finished parts survive closing the app, a crash or a power cut; the encode continues with the next part. The parts are joined
/// (concat, no re-encode) and muxed with the source's audio, subtitles, chapters and attachments at the end.
/// </summary>
public static class PartPolicy
{
    /// <summary>Length of one part in film time.</summary>
    public static readonly TimeSpan PartLength = TimeSpan.FromMinutes(5);

    /// <summary>The most parts the app runs at once on its own (<see cref="PartsAtOnce"/>).</summary>
    public const int MostPartsAtOnce = 3;

    /// <summary>The most parts the user may choose to run at once (Settings → Encode).</summary>
    public const int MostPartsAtOnceSetting = 4;

    /// <summary>A part that keeps at least this share of the processors busy runs alone (2160p): a second one would only cost memory.</summary>
    public const double AloneShare = 0.9;

    /// <summary>
    /// Measured on a 12-core desktop processor, by rows of 64×64 blocks: the share of the processors one part keeps
    /// busy (9 and 17 rows measured, 11 and 13 in between) and how much faster three parts at once are than one (two films,
    /// 9 rows 2.05–2.3×, 11 rows 1.5×, 13 rows 1.2×, 17 rows 1.0×).
    /// </summary>
    private static readonly (int Rows, double Share, double GainOfThree)[] Measured = [(9, 0.35, 2.2), (11, 0.46, 1.5), (13, 0.57, 1.2), (17, 0.78, 1.0)];

    /// <summary>
    /// Returns how many parts of a film run at once, from the share of the processors one part used (a 720p encode
    /// uses only 30–40 % of the CPU). x265 runs as many rows of 64×64 blocks side by side as the picture has: a
    /// 1280×532 film has 9 rows and one encode kept 35 % of a 12-core processor busy, a 1080p film 17 rows and 78 %. ⌈1 ÷ share⌉ parts
    /// run, at most <see cref="MostPartsAtOnce"/> (memory) — bolder than ⌊1 ÷ share⌋: three parts at once were never slower than one (1920×1040: 12.7 against 12.8 fps) and ⌊1 ÷ share⌋ would have
    /// kept a 1920×800 film (≈ 57 %) at one part and lost its +20 %. A part that keeps <see cref="AloneShare"/> busy runs alone.
    /// </summary>
    /// <param name="share">The share of the processors (0–1) one running part used, measured.</param>
    /// <returns>Parts at once, 1 to <see cref="MostPartsAtOnce"/>.</returns>
    public static int PartsAtOnce(double share) =>
        double.IsNaN(share) || share <= 0 || share >= AloneShare ? 1 : (int)Math.Clamp(Math.Ceiling((1.0 / share) - 1e-9), 1, MostPartsAtOnce);

    /// <summary>Returns the rows of 64×64 blocks x265 runs side by side for a picture height.</summary>
    /// <param name="height">Picture height in pixels.</param>
    /// <returns>Rows, or 0 for an unknown height.</returns>
    public static int BlockRows(int height) => height <= 0 ? 0 : (height + 63) / 64;

    /// <summary>
    /// Returns how many parts of a waiting film are expected to run at once: the user's setting, or — when the app decides — the
    /// rule of <see cref="PartsAtOnce"/> on the share measured for its rows of blocks (the real decision is measured on its first part).
    /// </summary>
    /// <param name="setting">Settings → Encode <i>Parts of a film at once</i> (0 = the app decides).</param>
    /// <param name="height">Picture height, or 0 when unknown (one part is assumed).</param>
    /// <returns>Parts at once.</returns>
    public static int ExpectedPartsAtOnce(int setting, int height)
    {
        if (setting > 0)
        {
            return Math.Min(setting, MostPartsAtOnceSetting);
        }

        return height <= 0 ? 1 : PartsAtOnce(Math.Clamp(Interpolate(BlockRows(height), point => point.Share), 0.05, 1));
    }

    /// <summary>
    /// Returns how much faster a film is encoded with the given parts at once than one part after the other (the queue's time left —
    /// <i>Analyse &amp; suggest</i> measures one part): the measured gain of three parts for its rows of blocks (fewer than 9 rows
    /// count as 9, more than 17 as 17), two parts half of that extra, four one and a half; never more than the parts.
    /// </summary>
    /// <param name="height">Picture height, or 0 when unknown (no gain).</param>
    /// <param name="partsAtOnce">Parts at once.</param>
    /// <returns>The factor, at least 1.</returns>
    public static double ExpectedGain(int height, int partsAtOnce) => Gain(height, partsAtOnce);

    /// <summary>
    /// Returns how long a sample of <i>Analyse &amp; suggest</i> would have taken alone when it ran beside others (samples
    /// run at once like the parts of an encode): its time × the gain of that many at once ÷ their number. The
    /// suggestion keeps the speed of one part alone, which the queue divides by <see cref="ExpectedGain"/> again.
    /// </summary>
    /// <param name="seconds">The sample's encode time beside the others.</param>
    /// <param name="height">Picture height, or 0 when unknown.</param>
    /// <param name="atOnce">How many samples ran at once on average while it ran (1 = alone).</param>
    /// <returns>Seconds alone.</returns>
    public static double AloneSeconds(double seconds, int height, double atOnce) =>
        atOnce <= 1 ? seconds : seconds * Gain(height, atOnce) / atOnce;

    private static double Gain(int height, double atOnce)
    {
        if (height <= 0 || atOnce <= 1)
        {
            return 1;
        }

        var rows = Math.Clamp(BlockRows(height), Measured[0].Rows, Measured[^1].Rows);
        var gainOfThree = Interpolate(rows, point => point.GainOfThree);
        return Math.Clamp(1 + ((gainOfThree - 1) * (atOnce - 1) / 2), 1, atOnce);
    }

    private static double Interpolate(int rows, Func<(int Rows, double Share, double GainOfThree), double> value)
    {
        var below = Measured[0];
        foreach (var point in Measured)
        {
            if (rows == point.Rows)
            {
                return value(point);
            }

            if (rows < point.Rows)
            {
                // Before the first point: carried on with the slope of the first two (fewer rows — a smaller share).
                var (from, to) = rows < Measured[0].Rows ? (Measured[0], Measured[1]) : (below, point);
                return value(from) + ((value(to) - value(from)) * (rows - from.Rows) / (to.Rows - from.Rows));
            }

            below = point;
        }

        // Beyond the last point: carried on with the slope of the last two (more rows — a larger share, 2160p runs alone).
        var (a, b) = (Measured[^2], Measured[^1]);
        return value(b) + ((value(b) - value(a)) * (rows - b.Rows) / (b.Rows - a.Rows));
    }

    /// <summary>Returns why an encode has to run in one piece, or <see langword="null"/> when it can run in parts.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>A short English reason, or <see langword="null"/>.</returns>
    public static string? OnePieceReason(TranscodePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Settings.CopyVideo)
        {
            return "the video is copied unchanged";
        }

        if (plan.Settings.InOnePiece)
        {
            return "you chose to encode it in one piece after its joined parts did not pass the check";
        }

        if (plan.IsTwoPass)
        {
            return "a target size or bitrate needs two passes over the whole film";
        }

        if (plan.Hdr.Mode == HdrMode.KeepHdr10Plus)
        {
            return "the HDR10+ metadata is written for the whole film at once";
        }

        if (plan.Source.Timing is not { IsConstant: true, RateNumerator: > 0, RateDenominator: > 0 })
        {
            return "the frame rate is variable or unknown";
        }

        return EstimateFrames(plan.Source) is null ? "the number of frames is unknown" : null;
    }

    /// <summary>
    /// Returns the number of video frames: counted by the container, or duration × frame rate. A container count more than 1 % off
    /// duration × frame rate is stale (statistics tags copied by a tool that cut the file — seen on copy-cut samples) and the
    /// duration wins; a wrong estimate would only move the end of the last part, never lose frames.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <returns>Frames, or <see langword="null"/> when neither is known.</returns>
    public static long? EstimateFrames(TranscodeSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        long? fromDuration = source.Timing is { FramesPerSecond: > 0 } timing && source.Duration > TimeSpan.Zero
            ? (long)Math.Round(source.Duration.TotalSeconds * timing.FramesPerSecond)
            : null;
        if (source.FrameCount is { } counted && counted > 0 && (fromDuration is not { } expected || Math.Abs(counted - expected) <= expected * 0.01))
        {
            return counted;
        }

        return fromDuration;
    }

    /// <summary>
    /// Splits a film into parts of <see cref="PartLength"/>; the last part runs to the end of the film and is between one and two
    /// part lengths long, so a frame count that is slightly off never produces an empty part.
    /// </summary>
    /// <param name="totalFrames">Frames of the film (estimate).</param>
    /// <param name="framesPerSecond">Frame rate.</param>
    /// <param name="partLength">Part length (default <see cref="PartLength"/>; shorter in tests).</param>
    /// <returns>The parts.</returns>
    public static IReadOnlyList<EncodePart> Split(long totalFrames, double framesPerSecond, TimeSpan? partLength = null)
    {
        var perPart = Math.Max(1, (long)Math.Round(framesPerSecond * (partLength ?? PartLength).TotalSeconds));
        var count = Math.Max(1, totalFrames / perPart);
        var parts = new List<EncodePart>((int)Math.Min(count, int.MaxValue));
        for (var i = 0L; i < count; i++)
        {
            parts.Add(new EncodePart((int)i + 1, i * perPart, i == count - 1 ? null : perPart));
        }

        return parts;
    }

    /// <summary>
    /// Places the parts on the source's real frame times. A film that declares a constant frame rate can still miss
    /// frames — one film lacks two after its second frame (a 125 ms gap), so every later frame N sits two
    /// frame times after N ÷ frame rate; a seek computed that way started part 2 two frames early and the encode had two frames
    /// twice. Measured times give each part its seek (half way between its first frame and the frame before it) and its length up to
    /// the next part's first frame, so the parts follow each other without a gap or an overlap whatever the timestamps are.
    /// </summary>
    /// <param name="parts">The parts (<see cref="Split"/> of the counted frames).</param>
    /// <param name="frameTimes">Presentation time of every video frame in seconds from the start of the file, ascending.</param>
    /// <returns>The parts with <see cref="EncodePart.Seek"/> and <see cref="EncodePart.Duration"/>.</returns>
    /// <exception cref="ArgumentException">A part starts beyond the last frame.</exception>
    public static IReadOnlyList<EncodePart> Place(IReadOnlyList<EncodePart> parts, IReadOnlyList<double> frameTimes)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(frameTimes);
        var placed = new List<EncodePart>(parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var start = parts[i].StartFrame;
            if (start >= frameTimes.Count)
            {
                throw new ArgumentException($"Part {parts[i].Number} starts at frame {start}, but the film has {frameTimes.Count} frames.", nameof(parts));
            }

            var first = (int)start;
            double? seek = first > 0 ? (frameTimes[first - 1] + frameTimes[first]) / 2 : null;
            double? duration = i + 1 < parts.Count ? frameTimes[(int)parts[i + 1].StartFrame] - frameTimes[first] : null;
            placed.Add(parts[i] with { Seek = seek, Duration = duration });
        }

        return placed;
    }

    /// <summary>
    /// Returns the input seek of a part in seconds from the start of the file: the measured seek of a placed part, otherwise half a
    /// frame before its first frame by the nominal frame rate, so that FFmpeg's accurate seek starts exactly at that frame even with
    /// millisecond timestamps (Matroska). The first part needs no seek.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <param name="timing">The source timing.</param>
    /// <returns>Seconds, or <see langword="null"/> for the first part.</returns>
    public static double? SeekSeconds(EncodePart part, VideoTiming timing)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(timing);
        return part.StartFrame <= 0 ? null : part.Seek ?? timing.SeekSecondsOf(part.StartFrame);
    }

    /// <summary>
    /// How far before its seek point a part that started late is decoded from, in the order tried: the key frame a seek lands
    /// on is not always a clean start — FFmpeg then gives nothing up to the next key frame (one film: 3.55 s, up to 218 frames read
    /// for nothing). Decoded from further back, the same frames come out (measured on a source that does this).
    /// </summary>
    public static IReadOnlyList<double> RunUpSeconds { get; } = [30, 120];

    /// <summary>
    /// Returns where a part's first picture must lie after its seek point: on the measured frame times, or half a frame by the nominal
    /// frame rate.
    /// </summary>
    /// <param name="part">The part (it has a seek).</param>
    /// <param name="frameTimes">The source's frame times from the start of the file, or <see langword="null"/> when not measured.</param>
    /// <param name="timing">The source's timing.</param>
    /// <returns>Seconds after the seek point.</returns>
    public static double ExpectedFirstPicture(EncodePart part, IReadOnlyList<double>? frameTimes, VideoTiming timing)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(timing);
        return frameTimes is not null && part.StartFrame < frameTimes.Count && SeekSeconds(part, timing) is { } seek
            ? frameTimes[(int)part.StartFrame] - seek
            : timing.FramesPerSecond > 0 ? 0.5 / timing.FramesPerSecond : 0;
    }

    /// <summary>
    /// Tells whether a part began on its own frame. The frame count and the timestamps cannot show this: a part that starts late is moved
    /// back to time 0 and runs on into the next part with the right number of frames.
    /// </summary>
    /// <param name="firstPicture">Where its first picture came, in seconds after the seek point.</param>
    /// <param name="expected">Where it must be (<see cref="ExpectedFirstPicture"/>).</param>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns><see langword="true"/> within half a frame.</returns>
    public static bool StartsOnItsFrame(double firstPicture, double expected, double framesPerSecond) =>
        framesPerSecond <= 0 || Math.Abs(firstPicture - expected) <= 0.5 / framesPerSecond;
}
