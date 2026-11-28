namespace Kinorascope.Domain.Bitrate;

/// <summary>
/// Frames of a time range in presentation order (all frames of a profile kept per frame, or a range read from the file when zoomed in):
/// each frame's time from the file's first frame, its size and key flag; <see cref="FirstNumber"/> is the first frame's number in
/// the file (1 = the first frame).
/// </summary>
/// <param name="From">The range's start (seconds).</param>
/// <param name="To">The range's end (seconds).</param>
/// <param name="Times">Each frame's time.</param>
/// <param name="Sizes">Each frame's size in bytes.</param>
/// <param name="Keys">Whether each frame is a key frame.</param>
/// <param name="FirstNumber">The number of the first frame in the file.</param>
public sealed record FrameWindow(double From, double To, IReadOnlyList<double> Times, IReadOnlyList<int> Sizes, IReadOnlyList<bool> Keys, long FirstNumber)
{
    /// <summary>Gets the number of frames.</summary>
    public int Count => Times.Count;

    /// <summary>Returns whether the window holds every frame of a range.</summary>
    /// <param name="from">The range's start.</param>
    /// <param name="to">The range's end.</param>
    /// <returns><see langword="true"/> when the range lies inside the window.</returns>
    public bool Covers(double from, double to) => from >= From - 1e-6 && to <= To + 1e-6;

    /// <summary>Returns the window moved by an offset (a later part of a film in parts).</summary>
    /// <param name="seconds">The offset.</param>
    /// <param name="frames">The frames before it.</param>
    /// <returns>The moved window.</returns>
    public FrameWindow Shift(double seconds, long frames) =>
        new(From + seconds, To + seconds, [.. Times.Select(time => time + seconds)], Sizes, Keys, FirstNumber + frames);
}

/// <summary>
/// The video of a measured file decoded for drawing: bytes, frames and key frames of every second, and — kept per frame — every
/// frame. A film in parts is joined into one time line (<see cref="Join"/>) with <see cref="PartStarts"/>.
/// </summary>
public sealed class BitrateSeries
{
    private readonly long[] _bytesBefore;
    private readonly long[] _framesBefore;

    /// <summary>Initializes a new instance of the <see cref="BitrateSeries"/> class.</summary>
    /// <param name="duration">Length in seconds.</param>
    /// <param name="frameRate">Nominal frame rate.</param>
    /// <param name="secondBytes">Bytes of every second.</param>
    /// <param name="secondFrames">Frames of every second.</param>
    /// <param name="secondKeys">Key frames of every second.</param>
    /// <param name="frames">Every frame, when kept per frame.</param>
    /// <param name="partStarts">Where each part starts (one part: 0).</param>
    public BitrateSeries(
        double duration, double frameRate, IReadOnlyList<long> secondBytes, IReadOnlyList<int> secondFrames, IReadOnlyList<int> secondKeys,
        FrameWindow? frames, IReadOnlyList<double>? partStarts = null)
    {
        ArgumentNullException.ThrowIfNull(secondBytes);
        ArgumentNullException.ThrowIfNull(secondFrames);
        ArgumentNullException.ThrowIfNull(secondKeys);
        Duration = Math.Max(duration, secondBytes.Count == 0 ? 0 : secondBytes.Count - 1);
        FrameRate = frameRate;
        SecondBytes = secondBytes;
        SecondFrames = secondFrames;
        SecondKeys = secondKeys;
        Frames = frames;
        PartStarts = partStarts ?? [0];
        _bytesBefore = new long[secondBytes.Count + 1];
        _framesBefore = new long[secondFrames.Count + 1];
        for (var second = 0; second < secondBytes.Count; second++)
        {
            _bytesBefore[second + 1] = _bytesBefore[second] + secondBytes[second];
            _framesBefore[second + 1] = _framesBefore[second] + (second < secondFrames.Count ? secondFrames[second] : 0);
        }
    }

    /// <summary>Gets the length in seconds.</summary>
    public double Duration { get; }

    /// <summary>Gets the nominal frame rate.</summary>
    public double FrameRate { get; }

    /// <summary>Gets the bytes of every second.</summary>
    public IReadOnlyList<long> SecondBytes { get; }

    /// <summary>Gets the frames of every second.</summary>
    public IReadOnlyList<int> SecondFrames { get; }

    /// <summary>Gets the key frames of every second.</summary>
    public IReadOnlyList<int> SecondKeys { get; }

    /// <summary>Gets every frame, when the profile keeps them (<see cref="BitrateDetail.PerFrame"/>).</summary>
    public FrameWindow? Frames { get; }

    /// <summary>Gets where each part of a film in parts starts (one file: a single 0).</summary>
    public IReadOnlyList<double> PartStarts { get; }

    /// <summary>Gets the number of seconds.</summary>
    public int Seconds => SecondBytes.Count;

    /// <summary>Gets every byte of the video.</summary>
    public long TotalBytes => _bytesBefore[^1];

    /// <summary>Gets every frame of the video.</summary>
    public long TotalFrames => _framesBefore[^1];

    /// <summary>Gets the average video bitrate in kbit/s.</summary>
    public double AverageKbps => Duration > 0 ? TotalBytes * 8 / 1000.0 / Duration : 0;

    /// <summary>Returns the bytes of the seconds <c>[from, to)</c>.</summary>
    /// <param name="from">First second.</param>
    /// <param name="to">Second after the last.</param>
    /// <returns>Bytes.</returns>
    public long BytesBetween(int from, int to)
    {
        from = Math.Clamp(from, 0, Seconds);
        to = Math.Clamp(to, from, Seconds);
        return _bytesBefore[to] - _bytesBefore[from];
    }

    /// <summary>Returns the frames before a second (the number of the second's first frame minus one).</summary>
    /// <param name="second">The second.</param>
    /// <returns>Frames.</returns>
    public long FramesBefore(int second) => _framesBefore[Math.Clamp(second, 0, Seconds)];

    /// <summary>Builds the per-second view of measured frames (and keeps the frames when asked).</summary>
    /// <param name="frames">The frames.</param>
    /// <param name="duration">The file's length.</param>
    /// <param name="keepFrames">Whether every frame is kept.</param>
    /// <returns>The series.</returns>
    public static BitrateSeries FromFrames(MeasuredFrames frames, double duration, bool keepFrames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var last = frames.Count == 0 ? 0 : frames.Times[^1];
        var seconds = Math.Max(1, Math.Max((int)Math.Ceiling(duration), (int)Math.Floor(last) + 1));
        var bytes = new long[seconds];
        var counts = new int[seconds];
        var keys = new int[seconds];
        for (var i = 0; i < frames.Count; i++)
        {
            var second = Math.Clamp((int)Math.Floor(frames.Times[i]), 0, seconds - 1);
            bytes[second] += frames.Sizes[i];
            counts[second]++;
            keys[second] += frames.Keys[i] ? 1 : 0;
        }

        var window = keepFrames ? new FrameWindow(0, seconds, frames.Times, frames.Sizes, frames.Keys, 1) : null;
        return new BitrateSeries(Math.Max(duration, last), frames.FrameRate, bytes, counts, keys, window);
    }

    /// <summary>
    /// Joins the parts of a film in parts (CD1, CD2 …) into one time line: each part starts at the whole second after the one before (less
    /// than a second off); frames are kept only when every part has them.
    /// </summary>
    /// <param name="parts">The parts in order.</param>
    /// <returns>The joined series.</returns>
    public static BitrateSeries Join(IReadOnlyList<BitrateSeries> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 1)
        {
            return parts[0];
        }

        var bytes = new List<long>();
        var counts = new List<int>();
        var keys = new List<int>();
        var starts = new List<double>();
        var keepFrames = parts.All(part => part.Frames is not null);
        var times = new List<double>();
        var sizes = new List<int>();
        var flags = new List<bool>();
        foreach (var part in parts)
        {
            var offset = bytes.Count;
            starts.Add(offset);
            if (keepFrames)
            {
                times.AddRange(part.Frames!.Times.Select(time => time + offset));
                sizes.AddRange(part.Frames.Sizes);
                flags.AddRange(part.Frames.Keys);
            }

            bytes.AddRange(part.SecondBytes);
            counts.AddRange(part.SecondFrames);
            keys.AddRange(part.SecondKeys);
        }

        var window = keepFrames ? new FrameWindow(0, bytes.Count, times, sizes, flags, 1) : null;
        return new BitrateSeries(bytes.Count, parts[0].FrameRate, bytes, counts, keys, window, starts);
    }

    /// <summary>Returns the loudness of several parts joined like <see cref="Join"/> (a part without the track is silent).</summary>
    /// <param name="parts">Each part's series and its momentary loudness (or <see langword="null"/>).</param>
    /// <returns>The joined loudness.</returns>
    public static IReadOnlyList<byte> JoinLoudness(IReadOnlyList<(BitrateSeries Series, IReadOnlyList<byte>? Momentary)> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 1)
        {
            return parts[0].Momentary ?? [];
        }

        var joined = new List<byte>();
        foreach (var (series, momentary) in parts)
        {
            var blocks = series.Seconds * 10;
            var values = momentary ?? [];
            for (var i = 0; i < blocks; i++)
            {
                joined.Add(i < values.Count ? values[i] : LoudnessScale.Silence);
            }
        }

        return joined;
    }
}
