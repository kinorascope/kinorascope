namespace Kinorascope.Domain.Transcoding;

/// <summary>One measured CRF of the quality search: the samples encoded at this CRF and their VMAF.</summary>
/// <param name="Crf">The CRF (or Quick Sync ICQ value).</param>
/// <param name="Vmaf">Mean VMAF over the samples.</param>
/// <param name="LowestSample">VMAF of the worst sample.</param>
/// <param name="BytesPerSecond">Encoded video bytes per second of film.</param>
/// <param name="Fps">Encode speed.</param>
public sealed record CrfProbe(double Crf, double Vmaf, double LowestSample, double BytesPerSecond, double Fps);

/// <summary>The CRF range of one encoder's quality search (x265 14–34 step 3, SVT-AV1 10–55 step 5).</summary>
/// <param name="Minimum">Lowest CRF tried.</param>
/// <param name="Maximum">Highest CRF tried.</param>
/// <param name="Step">Step when every probe so far passed or failed.</param>
/// <param name="GrowthPerStep">Growth of the file per CRF step down when only one size is measured.</param>
public sealed record CrfRange(double Minimum, double Maximum, double Step, double GrowthPerStep)
{
    /// <summary>Gets the step after the first probe when the search starts near the answer (a GoPro trip's answer), or <see langword="null"/> for <see cref="Step"/>.</summary>
    public double? FirstStep { get; init; }

    /// <summary>Gets how the search aims on the measured curve (GoPro clips), or <see langword="null"/> for the straight line of the films.</summary>
    public CurveAim? Curve { get; init; }
}

/// <summary>
/// The search that aims on the measured curve (GoPro clips — learned on a trip with night and water clips): the distance of VMAF to 100
/// shrinks by a steady share per CRF step down, so <c>ln(100 − VMAF)</c> is nearly a straight line where VMAF itself bends; a step on one side
/// of the target aims there and rounds past it, so the next probe brackets the target instead of creeping towards it one CRF at a time.
/// </summary>
/// <param name="Slope">A typical slope of <c>ln(100 − VMAF)</c> per CRF step — the jump from a first probe far from the target.</param>
/// <param name="MaximumStep">The longest step.</param>
/// <param name="Near">How far from the target (VMAF) a probe still takes the short step (<see cref="CrfRange.FirstStep"/>, else <see cref="CrfRange.Step"/>).</param>
public sealed record CurveAim(double Slope, double MaximumStep, double Near);

/// <summary>A probe with the projected size of the whole film.</summary>
/// <param name="Probe">The probe.</param>
/// <param name="Bytes">Projected size of the whole output.</param>
public sealed record SizedProbe(CrfProbe Probe, long Bytes);

/// <summary>
/// The quality search of <em>Analyse &amp; suggest</em> (the ab-av1 method): the highest CRF whose samples
/// still reach the VMAF target, found between the CRFs that passed and failed (whole steps, at most <see cref="MaximumProbes"/>
/// probes). Each step aims where the measured VMAFs predict the target (on one film this
/// moved the steps past the target from x265 30 and AV1 38 to 29 and 34 — one probe less and a smaller file). The file only grows as the
/// CRF falls, so under a size limit (the film must get smaller) no CRF is tried below one measured over the limit or below the CRF projected to reach it. A range with a
/// <see cref="CurveAim"/> (GoPro clips) aims on <c>ln(100 − VMAF)</c> and rounds past the target (replayed on 72 real clips:
/// 281 → 248 probes and the target reached on 69 instead of 56).
/// </summary>
public static class CrfSearchPolicy
{
    /// <summary>Lowest CRF tried.</summary>
    public const double Minimum = 14;

    /// <summary>Highest CRF tried.</summary>
    public const double Maximum = 34;

    /// <summary>Most probes of one search.</summary>
    public const int MaximumProbes = 6;

    /// <summary>Step when every probe so far passed or failed.</summary>
    public const double Step = 3;

    /// <summary>Growth of the file per CRF step down when only one size is measured (≈ 18 %, the rule of thumb of the guide).</summary>
    public const double DefaultGrowthPerStep = 1.18;

    /// <summary>Gets the range of x265 and Quick Sync.</summary>
    public static CrfRange X265Range { get; } = new(Minimum, Maximum, Step, DefaultGrowthPerStep);

    /// <summary>Gets the range of SVT-AV1 (its scale is finer: ≈ 6 % per step; a clean film needs a low CRF).</summary>
    public static CrfRange Av1Range { get; } = new(10, 55, 5, 1.06);

    /// <summary>Returns the search range of an encoder.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The range.</returns>
    public static CrfRange RangeFor(VideoEncoder encoder) => encoder == VideoEncoder.SvtAv1 ? Av1Range : X265Range;

    /// <summary>Returns the next CRF to probe, or <see langword="null"/> when the search is done.</summary>
    /// <param name="probes">Probes so far.</param>
    /// <param name="target">VMAF target.</param>
    /// <param name="start">First CRF (the goal's CRF).</param>
    /// <param name="lowest">The lowest CRF worth trying (size limit, <see cref="LowestCrfWithin"/>), or <see langword="null"/>.</param>
    /// <param name="range">The encoder's range (x265 when <see langword="null"/>).</param>
    /// <returns>The next CRF.</returns>
    public static double? Next(IReadOnlyList<CrfProbe> probes, double target, double start, double? lowest = null, CrfRange? range = null)
    {
        ArgumentNullException.ThrowIfNull(probes);
        range ??= X265Range;
        if (probes.Count == 0)
        {
            return Math.Clamp(Math.Round(start), range.Minimum, range.Maximum);
        }

        if (probes.Count >= MaximumProbes)
        {
            return null;
        }

        var passingProbes = probes.Where(probe => probe.Vmaf >= target).OrderBy(probe => probe.Crf).ToList();
        var failingProbes = probes.Where(probe => probe.Vmaf < target).OrderBy(probe => probe.Crf).ToList();
        var passing = passingProbes.Select(probe => probe.Crf).ToList();
        var failing = failingProbes.Select(probe => probe.Crf).ToList();
        var step = probes.Count == 1 && range.FirstStep is { } firstStep ? firstStep : range.Step;
        double next;
        if (range.Curve is { } curve)
        {
            if (failing.Count == 0)
            {
                // Every CRF so far passed: up to where the last two predict the target, rounded past it (the next one likely fails).
                var last = passingProbes[^1];
                next = passingProbes.Count >= 2 && CurveCrossing(passingProbes[^2], last, target) is { } crossing && crossing > last.Crf
                    ? Math.Clamp(Math.Ceiling(crossing - 1e-9), last.Crf + 1, last.Crf + curve.MaximumStep)
                    : last.Vmaf - target <= curve.Near
                        ? last.Crf + step
                        : Math.Clamp(Math.Ceiling(last.Crf + ((Distance(target) - Distance(last.Vmaf)) / curve.Slope) - 1e-9), last.Crf + 1, last.Crf + curve.MaximumStep);
            }
            else if (passing.Count == 0)
            {
                // Every CRF so far failed: down to where the two lowest predict the target, rounded past it (the next one likely passes).
                var first = failingProbes[0];
                next = failingProbes.Count >= 2 && CurveCrossing(first, failingProbes[1], target) is { } crossing && crossing < first.Crf
                    ? Math.Clamp(Math.Floor(crossing + 1e-9), first.Crf - curve.MaximumStep, first.Crf - 1)
                    : target - first.Vmaf <= curve.Near
                        ? first.Crf - step
                        : Math.Clamp(Math.Floor(first.Crf - ((Distance(first.Vmaf) - Distance(target)) / curve.Slope) + 1e-9), first.Crf - curve.MaximumStep, first.Crf - 1);
            }
            else
            {
                var low = passingProbes[^1];
                var high = failingProbes[0];
                if (high.Crf - low.Crf <= 1)
                {
                    return null;
                }

                next = CurveCrossing(low, high, target) is { } crossing
                    ? Math.Clamp(Math.Round(crossing, MidpointRounding.AwayFromZero), low.Crf + 1, high.Crf - 1)
                    : Math.Floor((low.Crf + high.Crf) / 2);
            }
        }
        else if (failing.Count == 0)
        {
            // Every CRF so far passed: the next step aims where the last two predict the target (VMAF falls faster as the CRF rises, so
            // the straight line overshoots — its whole CRF below the crossing is the safe side; one film: x265 27 → 29 instead of 30).
            var last = passingProbes[^1];
            next = last.Crf + step;
            if (passingProbes.Count >= 2 && Crossing(passingProbes[^2], last, target) is { } crossing && crossing > last.Crf)
            {
                next = Math.Clamp(Math.Floor(crossing), last.Crf + 1, last.Crf + range.Step);
            }
        }
        else if (passing.Count == 0)
        {
            // Every CRF so far failed: the step down aims at the crossing the two lowest predict.
            var first = failingProbes[0];
            next = first.Crf - step;
            if (failingProbes.Count >= 2 && Crossing(first, failingProbes[1], target) is { } crossing && crossing < first.Crf)
            {
                next = Math.Clamp(Math.Ceiling(crossing), first.Crf - range.Step, first.Crf - 1);
            }
        }
        else
        {
            var low = passingProbes[^1];
            var high = failingProbes[0];
            if (high.Crf - low.Crf <= 1)
            {
                return null;
            }

            // Between the two, where the straight line between their VMAFs crosses the target (the curve bends down, so the real
            // crossing lies a little higher — rounded half up).
            next = Crossing(low, high, target) is { } crossing
                ? Math.Clamp(Math.Round(crossing, MidpointRounding.AwayFromZero), low.Crf + 1, high.Crf - 1)
                : Math.Floor((low.Crf + high.Crf) / 2);
        }

        // Below the size limit's CRF the film would only get bigger: try the limit itself, or stop when a failing CRF is there.
        if (lowest is { } floor && next < floor)
        {
            next = floor;
            if (failing.Count > 0 && next >= failing.Min())
            {
                return null;
            }
        }

        next = Math.Clamp(next, range.Minimum, range.Maximum);
        return probes.Any(probe => Math.Abs(probe.Crf - next) < 0.01) ? null : next;
    }

    /// <summary>Returns the CRF where the straight line through two probes reaches the target, or <see langword="null"/> when it is flat.</summary>
    /// <param name="a">One probe.</param>
    /// <param name="b">Another probe at another CRF.</param>
    /// <param name="target">VMAF target.</param>
    /// <returns>The CRF.</returns>
    private static double? Crossing(CrfProbe a, CrfProbe b, double target) =>
        Math.Abs(a.Vmaf - b.Vmaf) < 1e-9 || Math.Abs(a.Crf - b.Crf) < 1e-9 ? null : a.Crf + ((a.Vmaf - target) * (b.Crf - a.Crf) / (a.Vmaf - b.Vmaf));

    /// <summary>Returns the CRF where the straight line of <c>ln(100 − VMAF)</c> through two probes reaches the target, or <see langword="null"/> when it is flat.</summary>
    /// <param name="a">One probe.</param>
    /// <param name="b">Another probe at another CRF.</param>
    /// <param name="target">VMAF target.</param>
    /// <returns>The CRF.</returns>
    private static double? CurveCrossing(CrfProbe a, CrfProbe b, double target)
    {
        var (da, db) = (Distance(a.Vmaf), Distance(b.Vmaf));
        return Math.Abs(da - db) < 1e-9 || Math.Abs(a.Crf - b.Crf) < 1e-9 ? null : a.Crf + ((Distance(target) - da) * (b.Crf - a.Crf) / (db - da));
    }

    /// <summary>Returns <c>ln(100 − VMAF)</c> (a perfect score counts as 99.95).</summary>
    private static double Distance(double vmaf) => Math.Log(Math.Max(100 - vmaf, 0.05));

    /// <summary>
    /// Returns whether the size limit ended the search before the target (a GoPro clip then has its video copied; not
    /// when the search only ran out of probes): no CRF reached the target within the limit, and every CRF still open is either
    /// over the limit or at or above a CRF that failed.
    /// </summary>
    /// <param name="probes">Probes (scored) with their projected size.</param>
    /// <param name="target">VMAF target.</param>
    /// <param name="limitBytes">Largest size worth encoding, or 0 for no limit.</param>
    /// <param name="range">The encoder's range (x265 when <see langword="null"/>).</param>
    /// <returns><see langword="true"/> when the target cannot be reached within the limit.</returns>
    public static bool SizeEndsSearch(IReadOnlyList<SizedProbe> probes, double target, long limitBytes, CrfRange? range = null)
    {
        ArgumentNullException.ThrowIfNull(probes);
        if (limitBytes <= 0 || probes.Any(probe => probe.Probe.Vmaf >= target && probe.Bytes <= limitBytes))
        {
            return false;
        }

        var failing = probes.Where(probe => probe.Probe.Vmaf < target).ToList();
        return failing.Count > 0 && LowestCrfWithin(probes, limitBytes, range) is { } lowest && lowest >= failing.Min(probe => probe.Probe.Crf);
    }

    /// <summary>
    /// Returns how many more probes the search will likely need and at most (for the time estimate of the analysis): bisection
    /// halves the open range between the best passing and the first failing CRF; before both are known one more step of
    /// <see cref="Step"/> is expected first.
    /// </summary>
    /// <param name="probes">Probes so far.</param>
    /// <param name="target">VMAF target.</param>
    /// <param name="lowest">The lowest CRF worth trying (size limit), or <see langword="null"/>.</param>
    /// <param name="range">The encoder's range (x265 when <see langword="null"/>).</param>
    /// <returns>Likely and maximum number of further probes.</returns>
    public static (int Likely, int AtMost) RemainingProbes(IReadOnlyList<CrfProbe> probes, double target, double? lowest = null, CrfRange? range = null)
    {
        ArgumentNullException.ThrowIfNull(probes);
        range ??= X265Range;
        var atMost = Math.Max(0, MaximumProbes - probes.Count);
        if (probes.Count > 0 && Next(probes, target, probes[0].Crf, lowest, range) is null)
        {
            return (0, 0);
        }

        var passing = probes.Where(probe => probe.Vmaf >= target).Select(probe => probe.Crf).ToList();
        var failing = probes.Where(probe => probe.Vmaf < target).Select(probe => probe.Crf).ToList();
        int likely;
        if (passing.Count > 0 && failing.Count > 0)
        {
            var width = failing.Min() - passing.Max();
            likely = width <= 1 ? 0 : (int)Math.Ceiling(Math.Log2(width));
        }
        else
        {
            // One more step brackets the target, then the step-wide range takes its halvings (x265: 3 wide, two halvings); aimed on the
            // curve, the bracket is usually one CRF wide or closed by one more probe.
            likely = (probes.Count == 0 ? 1 : 0) + 1 + (range.Curve is null ? (int)Math.Ceiling(Math.Log2(range.Step)) : 1);
        }

        return (Math.Min(likely, atMost), atMost);
    }

    /// <summary>Returns the best probe: the highest CRF that reached the target, otherwise the best quality measured.</summary>
    /// <param name="probes">The probes.</param>
    /// <param name="target">VMAF target.</param>
    /// <returns>The best probe, or <see langword="null"/> without probes.</returns>
    public static CrfProbe? Best(IReadOnlyList<CrfProbe> probes, double target)
    {
        ArgumentNullException.ThrowIfNull(probes);
        return probes.Where(probe => probe.Vmaf >= target).OrderByDescending(probe => probe.Crf).FirstOrDefault()
               ?? probes.OrderByDescending(probe => probe.Vmaf).FirstOrDefault();
    }

    /// <summary>
    /// Returns the lowest CRF worth probing under a size limit: one above the highest CRF measured over the limit, and not below the
    /// CRF where the size is projected to reach the limit (from the lowest CRF measured within it, growing by the factor per step
    /// measured between the two lowest CRFs, otherwise <see cref="DefaultGrowthPerStep"/>).
    /// </summary>
    /// <param name="probes">Probes with their projected film size.</param>
    /// <param name="limitBytes">Largest film size worth encoding, or 0 for no limit.</param>
    /// <param name="range">The encoder's range (x265 when <see langword="null"/>).</param>
    /// <returns>The lowest CRF, or <see langword="null"/> without a limit or a measurement.</returns>
    public static double? LowestCrfWithin(IReadOnlyList<SizedProbe> probes, long limitBytes, CrfRange? range = null)
    {
        ArgumentNullException.ThrowIfNull(probes);
        range ??= X265Range;
        var sized = probes.Where(probe => probe.Bytes > 0).OrderBy(probe => probe.Probe.Crf).ToList();
        if (limitBytes <= 0 || sized.Count == 0)
        {
            return null;
        }

        var lowest = range.Minimum;
        var over = sized.Where(probe => probe.Bytes > limitBytes).ToList();
        if (over.Count > 0)
        {
            lowest = Math.Max(lowest, over.Max(probe => probe.Probe.Crf) + 1);
        }

        var within = sized.FirstOrDefault(probe => probe.Bytes <= limitBytes);
        if (within is not null)
        {
            var growth = range.GrowthPerStep;
            if (sized.Count >= 2 && sized[1].Probe.Crf > sized[0].Probe.Crf && sized[0].Bytes > sized[1].Bytes)
            {
                growth = Math.Pow((double)sized[0].Bytes / sized[1].Bytes, 1 / (sized[1].Probe.Crf - sized[0].Probe.Crf));
            }

            var steps = Math.Log((double)limitBytes / within.Bytes) / Math.Log(growth);
            lowest = Math.Max(lowest, Math.Ceiling(within.Probe.Crf - steps - 1e-9));
        }

        return Math.Min(lowest, range.Maximum);
    }

    /// <summary>
    /// Chooses the suggestion: the highest CRF that reaches the target within the size limit; otherwise the best quality within the
    /// limit (below the target — the best smaller file); otherwise the smallest file measured (nothing pays off).
    /// </summary>
    /// <param name="probes">Probes with their projected film size.</param>
    /// <param name="target">VMAF target.</param>
    /// <param name="limitBytes">Largest film size worth encoding, or 0 for no limit.</param>
    /// <returns>The chosen probe, or <see langword="null"/> without probes.</returns>
    public static SizedProbe? Choose(IReadOnlyList<SizedProbe> probes, double target, long limitBytes)
    {
        ArgumentNullException.ThrowIfNull(probes);
        bool Fits(SizedProbe probe) => limitBytes <= 0 || probe.Bytes <= limitBytes;
        return probes.Where(probe => probe.Probe.Vmaf >= target && Fits(probe)).OrderByDescending(probe => probe.Probe.Crf).FirstOrDefault()
               ?? probes.Where(Fits).OrderByDescending(probe => probe.Probe.Vmaf).FirstOrDefault()
               ?? probes.OrderBy(probe => probe.Bytes).FirstOrDefault();
    }

    /// <summary>Returns the starts of samples spread over the film (between 5 % and 95 %, skipping opening and end credits).</summary>
    /// <param name="duration">Film duration.</param>
    /// <param name="count">Number of samples.</param>
    /// <param name="length">Sample length.</param>
    /// <returns>The starts.</returns>
    public static IReadOnlyList<TimeSpan> SampleStarts(TimeSpan duration, int count, TimeSpan length)
    {
        if (count <= 0 || duration <= length)
        {
            return [TimeSpan.Zero];
        }

        var from = duration.TotalSeconds * 0.05;
        var to = (duration.TotalSeconds * 0.95) - length.TotalSeconds;
        if (to <= from)
        {
            return [TimeSpan.FromSeconds(Math.Max(0, (duration - length).TotalSeconds / 2))];
        }

        return [.. Enumerable.Range(0, count).Select(i => TimeSpan.FromSeconds(Math.Round(from + ((to - from) * (i + 0.5) / count))))];
    }
}
