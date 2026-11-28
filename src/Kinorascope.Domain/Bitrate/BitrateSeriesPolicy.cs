namespace Kinorascope.Domain.Bitrate;

/// <summary>How a range is drawn: single frames as bars, or one point per bucket of seconds.</summary>
/// <param name="IsFrames">Whether single frames are drawn.</param>
/// <param name="BucketSeconds">The bucket (seconds) when not frames.</param>
public sealed record ChartLevel(bool IsFrames, double BucketSeconds);

/// <summary>One point of the bitrate chart: a bucket (kbit/s with the lowest and highest second) or a frame (KB).</summary>
/// <param name="Start">Start of the bucket / the frame's time.</param>
/// <param name="End">End of the bucket / the next frame's time.</param>
/// <param name="Value">kbit/s of the bucket, or the frame's size in KB.</param>
/// <param name="Low">The lowest second's kbit/s (a frame: its size).</param>
/// <param name="High">The highest second's kbit/s (a frame: its size).</param>
/// <param name="IsKey">Whether the frame is a key frame.</param>
/// <param name="Number">The frame's number in the file (frames only).</param>
public sealed record RatePoint(double Start, double End, double Value, double Low, double High, bool IsKey = false, long Number = 0);

/// <summary>One point of the loudness chart: the loudness of a bucket (mean energy) with its quietest and loudest moment.</summary>
/// <param name="Start">Start of the bucket.</param>
/// <param name="End">End of the bucket.</param>
/// <param name="Lufs">The bucket's loudness, or <see langword="null"/> for silence.</param>
/// <param name="Low">The quietest moment, or <see langword="null"/> for silence.</param>
/// <param name="High">The loudest moment, or <see langword="null"/> for silence.</param>
public sealed record LoudnessPoint(double Start, double End, double? Lufs, double? Low, double? High);

/// <summary>The figures of a visible range.</summary>
/// <param name="AverageKbps">Average video bitrate.</param>
/// <param name="HighestKbps">The highest whole second, when the range has one.</param>
/// <param name="HighestAt">Its start.</param>
/// <param name="LowestKbps">The lowest whole second, when the range has one.</param>
/// <param name="LowestAt">Its start.</param>
/// <param name="WeakestMinuteKbps">The weakest minute's average (any 60 whole seconds in a row), when the range has a minute — the lowest
/// second is nearly always a black one (a few kbit/s in almost every file), so it says nothing about the file.</param>
/// <param name="WeakestMinuteAt">Its start.</param>
/// <param name="LargestFrameBytes">The largest frame, when the frames of the range are known.</param>
/// <param name="LargestFrameNumber">Its number in the file.</param>
/// <param name="LargestFrameAt">Its time.</param>
/// <param name="LargestFrameIsKey">Whether it is a key frame.</param>
/// <param name="GatedLufs">The range's loudness (gated as EBU R128), when it has sound.</param>
/// <param name="LoudestLufs">The loudest moment, when it has sound.</param>
/// <param name="LoudestAt">Its time.</param>
/// <param name="KeyFrames">Key frames in the range.</param>
/// <param name="Frames">Frames in the range.</param>
public sealed record BitrateFigures(
    double AverageKbps,
    double? HighestKbps,
    double HighestAt,
    double? LowestKbps,
    double LowestAt,
    double? WeakestMinuteKbps,
    double WeakestMinuteAt,
    int? LargestFrameBytes,
    long LargestFrameNumber,
    double LargestFrameAt,
    bool LargestFrameIsKey,
    double? GatedLufs,
    double? LoudestLufs,
    double LoudestAt,
    long KeyFrames,
    long Frames)
{
    /// <summary>Gets the average spacing of key frames in seconds, when the range has more than one.</summary>
    /// <param name="frameRate">The frame rate.</param>
    /// <returns>Seconds, or <see langword="null"/>.</returns>
    public double? KeySpacing(double frameRate) => KeyFrames > 0 && frameRate > 0 ? Frames / frameRate / KeyFrames : null;
}

/// <summary>
/// What the bitrate and loudness charts draw for a visible range, and its figures — pure. A level never draws
/// more than one point per <see cref="PixelsPerPoint"/> pixels: single frames when they fit, else the smallest bucket of
/// <see cref="BucketSizes"/> that does. Loudness of a bucket is its mean energy; the gated loudness follows BS.1770 on the stored 0.1-s
/// momentary values (absolute gate −70 LUFS, relative −10 LU) — they are its 400-ms blocks with 75 % overlap.
/// </summary>
public static class BitrateSeriesPolicy
{
    /// <summary>The fewest pixels per drawn point.</summary>
    public const double PixelsPerPoint = 3;

    /// <summary>The narrowest range a view zooms to (seconds).</summary>
    public const double MinimumSpan = 2;

    /// <summary>Gets the bucket sizes in seconds, smallest first.</summary>
    public static IReadOnlyList<double> BucketSizes { get; } = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600];

    /// <summary>The seconds of the weakest minute.</summary>
    public const int MinuteSeconds = 60;

    /// <summary>The share of this file's highest seconds (the band) the bitrate axis keeps in view; rarer peaks are cut at its top.</summary>
    public const double AxisBandShare = 0.98;

    /// <summary>The room above the highest value the bitrate axis keeps in view.</summary>
    public const double AxisRoom = 1.1;

    /// <summary>
    /// Returns the value the bitrate axis of a range drawn in buckets must reach (pure; tested): only what is drawn counts — the lines of
    /// both files, the file's average and the band of this file (the other file's band is not drawn, so its highest seconds do not count —
    /// they once set a top of 40 with nothing drawn above 12) — and of the band only the highest
    /// <see cref="AxisBandShare"/> of its seconds, so one rare peak no longer squeezes everything to the bottom; plus
    /// <see cref="AxisRoom"/>. A peak above the top is cut there and marked; zooming in measures the axis again for the range.
    /// </summary>
    /// <param name="lineValues">The values of every drawn line (kbit/s).</param>
    /// <param name="bandHighs">The highest seconds of the drawn band (kbit/s), or none when no band is drawn.</param>
    /// <param name="averageKbps">The file's average (its reference line).</param>
    /// <returns>The value (kbit/s) the axis must reach.</returns>
    public static double AxisReach(IEnumerable<double> lineValues, IEnumerable<double> bandHighs, double averageKbps)
    {
        ArgumentNullException.ThrowIfNull(lineValues);
        ArgumentNullException.ThrowIfNull(bandHighs);
        var lines = lineValues.Where(double.IsFinite).DefaultIfEmpty(0).Max();
        var highs = bandHighs.Where(double.IsFinite).Order().ToList();

        // Nearest rank: with fewer than 50 seconds in view the highest one counts — nothing is cut in a short range.
        var band = highs.Count == 0 ? 0 : highs[Math.Clamp((int)Math.Ceiling(highs.Count * AxisBandShare) - 1, 0, highs.Count - 1)];
        return Math.Max(Math.Max(lines, band), double.IsFinite(averageKbps) ? averageKbps : 0) * AxisRoom;
    }

    /// <summary>Chooses how a range is drawn.</summary>
    /// <param name="span">The range's length in seconds.</param>
    /// <param name="width">The plot's width in pixels.</param>
    /// <param name="frameRate">The frame rate.</param>
    /// <returns>The level.</returns>
    public static ChartLevel Level(double span, double width, double frameRate)
    {
        var points = Math.Max(1, width / PixelsPerPoint);
        if (frameRate > 0 && span * frameRate <= points)
        {
            return new ChartLevel(true, 0);
        }

        var bucket = BucketSizes.FirstOrDefault(size => span / size <= points, BucketSizes[^1]);
        return new ChartLevel(false, bucket);
    }

    /// <summary>Returns the buckets of a range: average kbit/s with the lowest and highest second.</summary>
    /// <param name="series">The series.</param>
    /// <param name="from">Range start.</param>
    /// <param name="to">Range end.</param>
    /// <param name="bucket">Bucket in seconds (whole seconds).</param>
    /// <returns>The points.</returns>
    public static IReadOnlyList<RatePoint> Rate(BitrateSeries series, double from, double to, double bucket)
    {
        ArgumentNullException.ThrowIfNull(series);
        var size = Math.Max(1, (int)Math.Round(bucket));
        var points = new List<RatePoint>();
        var first = (int)(Math.Floor(Math.Max(0, from) / size) * size);
        for (var start = first; start < Math.Min(to, series.Seconds); start += size)
        {
            var end = Math.Min(series.Seconds, start + size);
            if (end <= start)
            {
                break;
            }

            var average = series.BytesBetween(start, end) * 8 / 1000.0 / (end - start);
            var low = double.MaxValue;
            var high = 0.0;
            for (var second = start; second < end; second++)
            {
                var kbps = series.SecondBytes[second] * 8 / 1000.0;
                low = Math.Min(low, kbps);
                high = Math.Max(high, kbps);
            }

            points.Add(new RatePoint(start, start + size, average, low, high));
        }

        return points;
    }

    /// <summary>Returns the frames of a range as points (KB).</summary>
    /// <param name="frames">The frames.</param>
    /// <param name="from">Range start.</param>
    /// <param name="to">Range end.</param>
    /// <param name="frameRate">The frame rate (the last frame's length).</param>
    /// <returns>The points.</returns>
    public static IReadOnlyList<RatePoint> FramePoints(FrameWindow frames, double from, double to, double frameRate)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var points = new List<RatePoint>();
        var first = LowerBound(frames.Times, from - (frameRate > 0 ? 1 / frameRate : 0));
        var length = frameRate > 0 ? 1 / frameRate : 0.04;
        for (var i = first; i < frames.Count && frames.Times[i] < to; i++)
        {
            var end = i + 1 < frames.Count ? frames.Times[i + 1] : frames.Times[i] + length;
            var kb = frames.Sizes[i] / 1024.0;
            points.Add(new RatePoint(frames.Times[i], end, kb, kb, kb, frames.Keys[i], frames.FirstNumber + i));
        }

        return points;
    }

    /// <summary>Returns the loudness of a range in buckets of <paramref name="step"/> seconds (0.1 s or more).</summary>
    /// <param name="momentary">The momentary values (one per 0.1 s).</param>
    /// <param name="from">Range start.</param>
    /// <param name="to">Range end.</param>
    /// <param name="step">Bucket in seconds.</param>
    /// <returns>The points.</returns>
    public static IReadOnlyList<LoudnessPoint> Loudness(IReadOnlyList<byte> momentary, double from, double to, double step)
    {
        ArgumentNullException.ThrowIfNull(momentary);
        var blocks = Math.Max(1, (int)Math.Round(step / LoudnessScale.StepSeconds));
        var points = new List<LoudnessPoint>();
        var first = (int)Math.Floor(Math.Max(0, from) / LoudnessScale.StepSeconds / blocks) * blocks;
        var last = Math.Min(momentary.Count, (int)Math.Ceiling(to / LoudnessScale.StepSeconds) + blocks);
        for (var start = first; start < last; start += blocks)
        {
            var end = Math.Min(momentary.Count, start + blocks);
            double energy = 0;
            byte? loudest = null;
            byte? quietest = null;
            for (var i = start; i < end; i++)
            {
                var value = momentary[i];
                energy += LoudnessScale.Energy(value);
                if (LoudnessScale.IsSound(value))
                {
                    loudest = loudest is null || value < loudest ? value : loudest;
                    quietest = quietest is null || value > quietest ? value : quietest;
                }
            }

            points.Add(new LoudnessPoint(
                start * LoudnessScale.StepSeconds,
                end * LoudnessScale.StepSeconds,
                LoudnessScale.FromEnergy(energy / Math.Max(1, end - start)),
                quietest is { } low ? LoudnessScale.ToLufs(low) : null,
                loudest is { } high ? LoudnessScale.ToLufs(high) : null));
        }

        return points;
    }

    /// <summary>Returns the gated loudness of a range (BS.1770: absolute gate −70 LUFS, relative gate −10 LU).</summary>
    /// <param name="momentary">The momentary values.</param>
    /// <param name="from">Range start.</param>
    /// <param name="to">Range end.</param>
    /// <returns>LUFS, or <see langword="null"/> when the range has no sound.</returns>
    public static double? Gated(IReadOnlyList<byte> momentary, double from, double to)
    {
        ArgumentNullException.ThrowIfNull(momentary);
        var (first, last) = Blocks(momentary, from, to);
        double sum = 0;
        var count = 0;
        for (var i = first; i < last; i++)
        {
            if (LoudnessScale.IsSound(momentary[i]))
            {
                sum += LoudnessScale.Energy(momentary[i]);
                count++;
            }
        }

        if (count == 0)
        {
            return null;
        }

        var relative = LoudnessScale.FromEnergy(sum / count)!.Value - 10;
        double gated = 0;
        var kept = 0;
        for (var i = first; i < last; i++)
        {
            var value = momentary[i];
            if (LoudnessScale.IsSound(value) && LoudnessScale.ToLufs(value) > relative)
            {
                gated += LoudnessScale.Energy(value);
                kept++;
            }
        }

        return kept > 0 ? LoudnessScale.FromEnergy(gated / kept) : null;
    }

    /// <summary>
    /// Returns the loudness range (EBU Tech 3342) of a track: 3-s windows (from the momentary values) every 0.3 s, absolute gate −70 LUFS,
    /// relative gate −20 LU, the 95th less the 10th percentile.
    /// </summary>
    /// <param name="momentary">The momentary values.</param>
    /// <returns>LU, or <see langword="null"/> when there is too little sound.</returns>
    public static double? Range(IReadOnlyList<byte> momentary)
    {
        ArgumentNullException.ThrowIfNull(momentary);
        const int window = 30;
        const int hop = 3;
        var shortTerm = new List<double>();
        double running = 0;
        var energies = momentary.Select(LoudnessScale.Energy).ToArray();
        for (var i = 0; i < energies.Length; i++)
        {
            running += energies[i];
            if (i >= window)
            {
                running -= energies[i - window];
            }

            if (i >= window - 1 && (i - window + 1) % hop == 0 && LoudnessScale.FromEnergy(running / window) is { } value && value > LoudnessScale.AbsoluteGate)
            {
                shortTerm.Add(value);
            }
        }

        if (shortTerm.Count < 10)
        {
            return null;
        }

        var mean = LoudnessScale.FromEnergy(shortTerm.Average(value => Math.Pow(10, (value + 0.691) / 10)))!.Value;
        var kept = shortTerm.Where(value => value > mean - 20).OrderBy(value => value).ToList();
        if (kept.Count < 2)
        {
            return null;
        }

        return Percentile(kept, 0.95) - Percentile(kept, 0.10);
    }

    /// <summary>Returns the figures of a range.</summary>
    /// <param name="series">The video.</param>
    /// <param name="momentary">The loudness of the track shown, if any.</param>
    /// <param name="from">Range start.</param>
    /// <param name="to">Range end.</param>
    /// <param name="frames">The frames of the range, when known (kept per frame or read from the file).</param>
    /// <returns>The figures.</returns>
    public static BitrateFigures Figures(BitrateSeries series, IReadOnlyList<byte>? momentary, double from, double to, FrameWindow? frames)
    {
        ArgumentNullException.ThrowIfNull(series);
        from = Math.Max(0, from);
        to = Math.Max(from, to);
        double average;
        long keyFrames = 0;
        long frameCount = 0;
        int? largest = null;
        long largestNumber = 0;
        double largestAt = 0;
        var largestKey = false;
        if (frames is not null && frames.Covers(from, to))
        {
            long bytes = 0;
            for (var i = LowerBound(frames.Times, from); i < frames.Count && frames.Times[i] < to; i++)
            {
                bytes += frames.Sizes[i];
                frameCount++;
                keyFrames += frames.Keys[i] ? 1 : 0;
                if (largest is null || frames.Sizes[i] > largest)
                {
                    largest = frames.Sizes[i];
                    largestNumber = frames.FirstNumber + i;
                    largestAt = frames.Times[i];
                    largestKey = frames.Keys[i];
                }
            }

            average = to > from ? bytes * 8 / 1000.0 / (to - from) : 0;
        }
        else
        {
            var first = (int)Math.Floor(from);
            var last = Math.Max(first + 1, (int)Math.Ceiling(to));
            average = series.BytesBetween(first, last) * 8 / 1000.0 / Math.Max(1, Math.Min(last, series.Seconds) - first);
            for (var second = Math.Max(0, first); second < Math.Min(last, series.Seconds); second++)
            {
                keyFrames += series.SecondKeys[second];
                frameCount += series.SecondFrames[second];
            }
        }

        double? highest = null;
        double? lowest = null;
        double highestAt = 0;
        double lowestAt = 0;
        var whole = series.Duration < series.Seconds - 1e-6 ? series.Seconds - 1 : series.Seconds;
        for (var second = Math.Max(0, (int)Math.Floor(from)); second < Math.Min(whole, (int)Math.Ceiling(to)); second++)
        {
            var kbps = series.SecondBytes[second] * 8 / 1000.0;
            if (highest is null || kbps > highest)
            {
                highest = kbps;
                highestAt = second;
            }

            if (lowest is null || kbps < lowest)
            {
                lowest = kbps;
                lowestAt = second;
            }
        }

        double? gated = null;
        double? loudest = null;
        double loudestAt = 0;
        if (momentary is not null)
        {
            gated = Gated(momentary, from, to);
            var (first, last) = Blocks(momentary, from, to);
            for (var i = first; i < last; i++)
            {
                if (LoudnessScale.IsSound(momentary[i]) && (loudest is null || LoudnessScale.ToLufs(momentary[i]) > loudest))
                {
                    loudest = LoudnessScale.ToLufs(momentary[i]);
                    loudestAt = i * LoudnessScale.StepSeconds;
                }
            }
        }

        var weakest = WeakestMinute(series, from, to);
        return new BitrateFigures(average, highest, highestAt, lowest, lowestAt, weakest?.Kbps, weakest?.At ?? 0, largest, largestNumber, largestAt, largestKey,
            gated, loudest, loudestAt, keyFrames, frameCount);
    }

    /// <summary>
    /// Returns the weakest minute of a range: the lowest average of <see cref="MinuteSeconds"/> whole seconds in a row (a partial last second
    /// never counts) — the list's <i>Min</i> and the figures' <i>Weakest minute</i>.
    /// </summary>
    /// <param name="series">The video.</param>
    /// <param name="from">Range start.</param>
    /// <param name="to">Range end.</param>
    /// <returns>kbit/s and the minute's start, or <see langword="null"/> when the range is shorter than a minute.</returns>
    public static (double Kbps, double At)? WeakestMinute(BitrateSeries series, double from, double to)
    {
        ArgumentNullException.ThrowIfNull(series);
        var whole = series.Duration < series.Seconds - 1e-6 ? series.Seconds - 1 : series.Seconds;
        var first = Math.Max(0, (int)Math.Ceiling(from - 1e-6));
        var last = Math.Min(whole, (int)Math.Floor(to + 1e-6));
        if (last - first < MinuteSeconds)
        {
            return null;
        }

        long? lowest = null;
        var at = first;
        for (var start = first; start + MinuteSeconds <= last; start++)
        {
            var bytes = series.BytesBetween(start, start + MinuteSeconds);
            if (lowest is null || bytes < lowest)
            {
                lowest = bytes;
                at = start;
            }
        }

        return (lowest!.Value * 8 / 1000.0 / MinuteSeconds, at);
    }

    /// <summary>Returns the highest whole second and the weakest minute of a whole file (the page's <i>Max</i> and <i>Min</i>).</summary>
    /// <param name="series">The video.</param>
    /// <returns>kbit/s each, <see langword="null"/> when the file has no whole second / no minute.</returns>
    public static (double? HighestKbps, double? WeakestMinuteKbps) Peaks(BitrateSeries series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var whole = series.Duration < series.Seconds - 1e-6 ? series.Seconds - 1 : series.Seconds;
        long? highest = null;
        for (var second = 0; second < whole; second++)
        {
            highest = Math.Max(highest ?? 0, series.SecondBytes[second]);
        }

        return (highest * 8 / 1000.0, WeakestMinute(series, 0, series.Duration)?.Kbps);
    }

    /// <summary>Returns where a track's sound ends (its last value).</summary>
    /// <param name="momentary">The momentary values.</param>
    /// <returns>Seconds from the start.</returns>
    public static double SoundEnd(IReadOnlyList<byte> momentary)
    {
        ArgumentNullException.ThrowIfNull(momentary);
        return momentary.Count * LoudnessScale.StepSeconds;
    }

    /// <summary>Returns the first index whose time is not before <paramref name="time"/> (times ascending).</summary>
    /// <param name="times">The times.</param>
    /// <param name="time">The time.</param>
    /// <returns>The index (the count when every time is before it).</returns>
    public static int LowerBound(IReadOnlyList<double> times, double time)
    {
        ArgumentNullException.ThrowIfNull(times);
        int low = 0, high = times.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (times[middle] < time)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static (int First, int Last) Blocks(IReadOnlyList<byte> momentary, double from, double to) =>
        (Math.Clamp((int)Math.Floor(from / LoudnessScale.StepSeconds), 0, momentary.Count),
         Math.Clamp((int)Math.Ceiling(to / LoudnessScale.StepSeconds), 0, momentary.Count));

    private static double Percentile(IReadOnlyList<double> sorted, double share)
    {
        var position = share * (sorted.Count - 1);
        var lower = (int)Math.Floor(position);
        var upper = Math.Min(sorted.Count - 1, lower + 1);
        return sorted[lower] + ((sorted[upper] - sorted[lower]) * (position - lower));
    }
}
