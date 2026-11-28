using System.Globalization;

namespace Kinorascope.Domain.Transcoding;

/// <summary>The packets of one stream of a file as FFprobe lists them: how many, the first presentation time and the end.</summary>
/// <param name="Index">Stream index in the file.</param>
/// <param name="Packets">Number of packets.</param>
/// <param name="First">Earliest presentation time in seconds.</param>
/// <param name="End">Latest presentation time plus its packet's duration, in seconds.</param>
public sealed record StreamTimes(int Index, long Packets, double First, double End);

/// <summary>The encoded video's frame times compared with the source's (one stage of an encode).</summary>
/// <param name="SourceFrames">Frames of the source.</param>
/// <param name="EncodedFrames">Frames of the encoded video.</param>
/// <param name="MaxDifferenceSeconds">Largest difference between a frame's time in the encode and in the source.</param>
/// <param name="RepeatedTimes">Frames whose time equals the frame before (a frame shown twice).</param>
/// <param name="Problem">What is wrong, or <see langword="null"/> when the timeline is the source's.</param>
public sealed record TimelineCheck(long SourceFrames, long EncodedFrames, double MaxDifferenceSeconds, int RepeatedTimes, string? Problem)
{
    /// <summary>Gets a value indicating whether the encoded video has every frame of the source once, at its time.</summary>
    public bool Passed => Problem is null;

    /// <summary>
    /// Returns whether every frame is there once and nearer its own time than its neighbour's (less than half a frame off): then no
    /// picture is shown at another's time — the difference is the encoder's rounding (an encode in one piece rounds the same way), not a
    /// part placed wrongly.
    /// </summary>
    /// <param name="frameSeconds">One frame's duration in seconds; 0 when unknown.</param>
    /// <returns><see langword="true"/> when the frames are all in their places.</returns>
    public bool KeepsEveryFrameInItsPlace(double frameSeconds) =>
        Passed || (frameSeconds > 0 && SourceFrames == EncodedFrames && RepeatedTimes == 0 && MaxDifferenceSeconds < frameSeconds / 2);

    /// <summary>Gets the frame with the largest difference (0-based), or -1 when no frame differs.</summary>
    public int WorstFrame { get; init; } = -1;

    /// <summary>Gets how many frames are more than a millisecond from the source's time (Matroska's rounding is half of one).</summary>
    public int FramesOffByMoreThanMillisecond { get; init; }

    /// <summary>
    /// Gets how many frames keep the time of the frame before because the source's frame has it too — copied as the source has them, no
    /// error of the encode (the last frame of two films, 2026-11-27).
    /// </summary>
    public int SourceRepeatedTimes { get; init; }

    /// <summary>Describes the comparison for the encode log and the checklist (English).</summary>
    /// <returns>For example <c>288 frames, each at the source's time (largest difference 0 ms)</c>.</returns>
    public string Describe() => Passed
        ? string.Create(CultureInfo.InvariantCulture,
            $"{EncodedFrames:N0} frames, each at the source's time (largest difference {MaxDifferenceSeconds * 1000:0} ms{(WorstFrame >= 0 && MaxDifferenceSeconds >= 0.0005 ? $" at frame {WorstFrame:N0}" : string.Empty)}){SourceRepeatsText()}")
        : string.Create(CultureInfo.InvariantCulture,
            $"{Problem}; {FramesOffByMoreThanMillisecond:N0} of {EncodedFrames:N0} frames more than 1 ms from the source's time, the largest {MaxDifferenceSeconds * 1000:0.#} ms at frame {WorstFrame:N0}{SourceRepeatsText()}");

    private string SourceRepeatsText() => SourceRepeatedTimes == 0
        ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $"; {SourceRepeatedTimes:N0} frame(s) keep the time of the frame before, as in the source");
}

/// <summary>
/// How a source's frame times follow its frame rate: a frame is off the rhythm when it is more than a millisecond from where the
/// first frame and the frame rate put it (Matroska stores milliseconds, so up to half of one is the container's rounding). A disc
/// joined from two pieces sits a few milliseconds off from the join on — kept exactly since the encoder runs on the source's clock.
/// </summary>
/// <param name="Frames">Frames compared.</param>
/// <param name="OffFrames">Frames off the rhythm.</param>
/// <param name="FirstOffFrame">The first frame off the rhythm (0-based), or -1.</param>
/// <param name="FirstOffMilliseconds">How far it is off (positive = later).</param>
/// <param name="LargestMilliseconds">The largest distance from the rhythm (signed).</param>
/// <param name="LargestAt">The frame with the largest distance, or -1.</param>
public sealed record FrameRhythm(int Frames, int OffFrames, int FirstOffFrame, double FirstOffMilliseconds, double LargestMilliseconds, int LargestAt)
{
    /// <summary>Gets a value indicating whether every frame is on the rhythm.</summary>
    public bool OnRhythm => OffFrames == 0;

    /// <summary>Describes the rhythm for the encode log (English).</summary>
    /// <param name="framesPerSecond">The frame rate the rhythm follows.</param>
    /// <returns>The text.</returns>
    public string Describe(double framesPerSecond) => OnRhythm
        ? string.Create(CultureInfo.InvariantCulture, $"every one of the {Frames:N0} frames on the regular rhythm of {framesPerSecond:0.###} fps (within 1 ms)")
        : string.Create(CultureInfo.InvariantCulture,
            $"{OffFrames:N0} of {Frames:N0} frames off the regular rhythm of {framesPerSecond:0.###} fps by more than 1 ms — the first at frame {FirstOffFrame:N0} ({FirstOffMilliseconds:+0.#;-0.#} ms), the largest {LargestMilliseconds:+0.#;-0.#} ms at frame {LargestAt:N0}");

    /// <summary>Describes it in a few words for the checklist (English).</summary>
    /// <returns>The text, or <see langword="null"/> when every frame is on the rhythm.</returns>
    public string? Note() => OnRhythm
        ? null
        : string.Create(CultureInfo.InvariantCulture,
            $"{OffFrames:N0} frames off the regular rhythm (from frame {FirstOffFrame:N0}, {FirstOffMilliseconds:+0.#;-0.#} ms) — their own times are kept");
}

/// <summary>
/// Checks between the stages of an encode: every stage's file is compared with the source before the final mux —
/// the video's frame times, each audio and subtitle track's packets and times — and the finished file is measured for how far
/// apart its audio and video are stored (seeking needs them side by side). Pure; the times come from FFprobe.
/// </summary>
public static class EncodeStagePolicy
{
    /// <summary>
    /// Largest accepted difference of a frame's time: Matroska stores milliseconds, so source and encode may each round by a
    /// millisecond (measured on a film: at most 2 ms); a misplaced frame is a whole frame time (17–42 ms) off.
    /// </summary>
    public const double TimelineTolerance = 0.005;

    /// <summary>Largest accepted difference of a track's start or end (a converted audio track gains its codec's priming, AC-3 ≈ 5 ms).</summary>
    public const double TrackTolerance = 0.1;

    /// <summary>
    /// Largest accepted distance in seconds between the video and an audio track stored side by side in the file. mkvmerge keeps
    /// them within about half a second; an FFmpeg-joined film once had its audio up to 85 s ahead of its video, and a player
    /// that seeks to the video found no audio there.
    /// </summary>
    public const double InterleaveLimit = 2.0;

    /// <summary>
    /// Two frame times closer than this are the same time: Matroska stores milliseconds, and frames even at 120 fps are 8 ms apart.
    /// </summary>
    public const double SameTime = 0.0005;

    /// <summary>
    /// Compares the encoded video's frame times with the source's. A frame with the time of the frame before is shown twice — an error
    /// unless the source's frame has the time of its frame before too (then the encode keeps the source's times, as it should).
    /// </summary>
    /// <param name="source">Source frame times in seconds from the start of the file, ascending.</param>
    /// <param name="encoded">Encoded frame times on the same clock, ascending.</param>
    /// <param name="tolerance">Largest accepted difference.</param>
    /// <returns>The comparison.</returns>
    public static TimelineCheck CompareTimeline(IReadOnlyList<double> source, IReadOnlyList<double> encoded, double tolerance = TimelineTolerance)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(encoded);
        var repeated = 0;
        var fromSource = 0;
        for (var i = 1; i < encoded.Count; i++)
        {
            if (encoded[i] > encoded[i - 1] + 1e-6)
            {
                continue;
            }

            if (i < source.Count && source[i] <= source[i - 1] + SameTime)
            {
                fromSource++;
            }
            else
            {
                repeated++;
            }
        }

        var largest = 0.0;
        var worst = -1;
        var over = 0;
        for (var i = 0; i < Math.Min(source.Count, encoded.Count); i++)
        {
            var difference = Math.Abs(encoded[i] - source[i]);
            if (difference > 0.001 + 1e-9)
            {
                over++;
            }

            if (difference > largest)
            {
                largest = difference;
                worst = i;
            }
        }

        string? problem = null;
        if (source.Count != encoded.Count)
        {
            problem = string.Create(CultureInfo.InvariantCulture, $"{encoded.Count:N0} video frames instead of the source's {source.Count:N0}");
        }
        else if (repeated > 0)
        {
            problem = string.Create(CultureInfo.InvariantCulture, $"{repeated} video frame(s) have the time of the frame before — shown twice");
        }
        else if (largest > tolerance)
        {
            problem = string.Create(CultureInfo.InvariantCulture, $"video frame {worst:N0} is at {encoded[worst]:0.000} s instead of {source[worst]:0.000} s");
        }

        return new TimelineCheck(source.Count, encoded.Count, largest, repeated, problem)
        {
            WorstFrame = worst,
            FramesOffByMoreThanMillisecond = over,
            SourceRepeatedTimes = fromSource,
        };
    }

    /// <summary>
    /// Counts the frames of a video whose time another frame has already (in any order — FFprobe lists packets in decode order): a frame
    /// shown twice. The verifier compares the encode's count with the source's.
    /// </summary>
    /// <param name="times">Presentation times in seconds.</param>
    /// <returns>The count.</returns>
    public static int RepeatedTimes(IEnumerable<double> times)
    {
        ArgumentNullException.ThrowIfNull(times);
        var sorted = times.Order().ToList();
        var repeated = 0;
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i] - sorted[i - 1] <= SameTime)
            {
                repeated++;
            }
        }

        return repeated;
    }

    /// <summary>Measures how a source's frame times follow its frame rate (<see cref="FrameRhythm"/>).</summary>
    /// <param name="times">Frame times in seconds, ascending.</param>
    /// <param name="framesPerSecond">The nominal frame rate.</param>
    /// <returns>The rhythm, or <see langword="null"/> without times or a frame rate.</returns>
    public static FrameRhythm? Rhythm(IReadOnlyList<double> times, double framesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(times);
        if (times.Count == 0 || framesPerSecond <= 0)
        {
            return null;
        }

        var off = 0;
        var first = -1;
        var firstMs = 0.0;
        var largest = 0.0;
        var at = -1;
        for (var i = 0; i < times.Count; i++)
        {
            var distance = (times[i] - (times[0] + (i / framesPerSecond))) * 1000;
            if (Math.Abs(distance) <= 1 + 1e-6)
            {
                continue;
            }

            off++;
            if (first < 0)
            {
                (first, firstMs) = (i, distance);
            }

            if (Math.Abs(distance) > Math.Abs(largest))
            {
                (largest, at) = (distance, i);
            }
        }

        return new FrameRhythm(times.Count, off, first, firstMs, largest, at);
    }

    /// <summary>Compares one prepared audio or subtitle track with its source track.</summary>
    /// <param name="source">The source track's packets.</param>
    /// <param name="prepared">The prepared track's packets (on the same clock).</param>
    /// <param name="copied">Whether the track was copied (then every packet must be there).</param>
    /// <returns>What is wrong, or <see langword="null"/>.</returns>
    public static string? CompareTrack(StreamTimes source, StreamTimes prepared, bool copied)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(prepared);
        if (source.Packets == 0)
        {
            return null;
        }

        if (prepared.Packets == 0)
        {
            return "it is empty";
        }

        if (copied && prepared.Packets != source.Packets)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{prepared.Packets:N0} packets instead of {source.Packets:N0}");
        }

        if (Math.Abs(prepared.First - source.First) > TrackTolerance)
        {
            return string.Create(CultureInfo.InvariantCulture, $"it starts at {prepared.First:0.000} s instead of {source.First:0.000} s");
        }

        return Math.Abs(prepared.End - source.End) > TrackTolerance
            ? string.Create(CultureInfo.InvariantCulture, $"it ends at {prepared.End:0.000} s instead of {source.End:0.000} s")
            : null;
    }

    /// <summary>
    /// Returns where a verification sample starts so that the source and the encode, each seeked to this time and paired frame by
    /// frame, begin at the same frame: half way between the source's last frame before the target and its first frame from it. The
    /// encode's frames sit up to <see cref="TimelineTolerance"/> from the source's (Matroska stores milliseconds), so a time on a
    /// frame can start one file a frame later than the other — a 1280×544 film's frame at 4142.388 s is at 4142.389 s in its
    /// encode, and the sample at 4142.389 s compared every picture with the next one (VMAF 33.7 instead of 97).
    /// </summary>
    /// <param name="frameTimes">Presentation times of the source's frames around the target, in any order.</param>
    /// <param name="target">The wanted start in seconds.</param>
    /// <returns>Seconds, or <see langword="null"/> without a frame on both sides of the target.</returns>
    public static double? SampleStart(IEnumerable<double> frameTimes, double target)
    {
        ArgumentNullException.ThrowIfNull(frameTimes);
        double? before = null;
        double? from = null;
        foreach (var time in frameTimes)
        {
            if (time < target)
            {
                before = Math.Max(before ?? time, time);
            }
            else
            {
                from = Math.Min(from ?? time, time);
            }
        }

        return before is { } last && from is { } first ? (last + first) / 2 : null;
    }
}

/// <summary>
/// Counts, per stream, the packets whose presentation time goes back against the stream's packet before, fed in file order. Audio
/// whose times jump back makes FFmpeg's decode test report <i>non monotonically increasing dts</i> without any damage to the
/// sound — one film has 4,025 such places in its DTS track, and its encode keeps them (1,779 in the AC-3 track).
/// </summary>
public sealed class TimestampOrder
{
    private readonly Dictionary<int, double> _previous = [];
    private readonly Dictionary<int, int> _backwards = [];

    /// <summary>Adds the next packet of the file.</summary>
    /// <param name="stream">Its stream index.</param>
    /// <param name="time">Its presentation time in seconds.</param>
    public void Add(int stream, double time)
    {
        if (_previous.TryGetValue(stream, out var previous) && time < previous)
        {
            _backwards[stream] = _backwards.GetValueOrDefault(stream) + 1;
        }

        _previous[stream] = time;
    }

    /// <summary>Returns how many packets of a stream went back in time.</summary>
    /// <param name="stream">The stream index.</param>
    /// <returns>The count (0 when the stream's times only go forward or it had no packets).</returns>
    public int Backwards(int stream) => _backwards.GetValueOrDefault(stream);
}

/// <summary>
/// Measures how far apart in time the video and each audio track are stored side by side in a file: fed with the packets in file
/// order (as a demuxer reads them), every packet is compared with the latest packet of the other stream(s). A player that seeks
/// jumps to a video key frame and reads on; audio stored far from it is not found there.
/// A packet later in time than the other stream's latest one counts only once that stream goes on: when it has ended there, the
/// packet belongs to a tail (audio after the last frame, video after a shorter audio track) that no seek misses — <i>Violent
/// Night</i> has 6.6 s of sound after its last frame.
/// </summary>
/// <param name="videoStream">The video's stream index.</param>
/// <param name="audioStreams">The audio tracks' stream indexes.</param>
public sealed class InterleaveMeter(int videoStream, IEnumerable<int> audioStreams)
{
    private readonly HashSet<int> _audio = [.. audioStreams];
    private readonly Dictionary<int, double> _latest = [];
    private readonly Dictionary<int, double> _largest = [];
    private readonly Dictionary<int, double> _videoAhead = [];
    private readonly Dictionary<int, double> _audioAhead = [];
    private double? _video;

    /// <summary>Adds the next packet of the file.</summary>
    /// <param name="stream">Its stream index.</param>
    /// <param name="time">Its presentation time in seconds.</param>
    public void Add(int stream, double time)
    {
        if (stream == videoStream)
        {
            _video = time;
            foreach (var (audio, latest) in _latest)
            {
                Settle(_audioAhead, audio);
                Measure(_videoAhead, audio, time, latest);
            }
        }
        else if (_audio.Contains(stream))
        {
            _latest[stream] = time;
            Settle(_videoAhead, stream);
            if (_video is { } video)
            {
                Measure(_audioAhead, stream, time, video);
            }
        }
    }

    /// <summary>Returns the largest distance found for an audio track.</summary>
    /// <param name="audioStream">The audio track's stream index.</param>
    /// <returns>Seconds, or <see langword="null"/> when the video or the track had no packets.</returns>
    public double? Largest(int audioStream) => _largest.TryGetValue(audioStream, out var largest) ? largest : null;

    private void Measure(Dictionary<int, double> ahead, int audio, double time, double other)
    {
        if (time > other)
        {
            ahead[audio] = Math.Max(ahead.GetValueOrDefault(audio), time - other);
        }
        else
        {
            Update(audio, other - time);
        }
    }

    private void Settle(Dictionary<int, double> ahead, int audio)
    {
        if (ahead.Remove(audio, out var distance))
        {
            Update(audio, distance);
        }
    }

    private void Update(int audio, double distance) => _largest[audio] = Math.Max(_largest.GetValueOrDefault(audio), distance);
}
