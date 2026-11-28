namespace Kinorascope.Domain.Transcoding;

/// <summary>What balancing does next: move to a measured point, measure a CRF first, or stop.</summary>
/// <param name="MoveTo">The measured point the suggestion moves to.</param>
/// <param name="Measure">The CRF to measure before deciding.</param>
public sealed record BalanceStep(SizedProbe? MoveTo, double? Measure)
{
    /// <summary>Gets the step that stops.</summary>
    public static BalanceStep Done { get; } = new(null, null);
}

/// <summary>
/// The balanced point of <i>Analyse &amp; suggest</i>: from the smallest file that reaches the target
/// the suggestion moves to a better CRF while each doubling of the file buys at least <see cref="SuggestRules.PerDoubling"/> VMAF —
/// the last VMAF points cost the most (one film with x265: 27 → 26 +4.2 per doubling, 26 → 23 +2.2, 23 → 20 +1.25) — never above
/// <see cref="SuggestRules.Ceiling"/> and never over the size limit. One step is about +50 % of the file (x265 3 CRF, AV1 7 — 2.5 AV1
/// steps per x265 step), shorter where the VMAF measured per CRF says the ceiling is nearer; a step not measured yet is measured first
/// (at most <see cref="MaximumProbes"/> per encoder). Each encoder is balanced and the one whose balanced point gives the film the most
/// quality for its size is suggested (<see cref="Choose"/> — on one film AV1 was smaller at the target, x265 at
/// the quality he wanted).
/// </summary>
public static class BalancePolicy
{
    /// <summary>Most probes balancing adds to an encoder's search.</summary>
    public const int MaximumProbes = 2;

    /// <summary>A measured point this much above the ceiling ends balancing (the noise of a mean of samples).</summary>
    private const double CeilingTolerance = 0.3;

    /// <summary>Returns one balancing step of an encoder in CRF (about +50 % of the file).</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The step.</returns>
    public static double StepFor(VideoEncoder encoder) => encoder == VideoEncoder.SvtAv1 ? 7 : 3;

    /// <summary>Returns the VMAF a doubling of the file buys between two points, or <see langword="null"/> when the second is not bigger.</summary>
    /// <param name="smaller">The point with the smaller file.</param>
    /// <param name="bigger">The point with the bigger file.</param>
    /// <returns>VMAF per doubling.</returns>
    public static double? PerDoubling(SizedProbe smaller, SizedProbe bigger)
    {
        ArgumentNullException.ThrowIfNull(smaller);
        ArgumentNullException.ThrowIfNull(bigger);
        return smaller.Bytes > 0 && bigger.Bytes > smaller.Bytes ? (bigger.Probe.Vmaf - smaller.Probe.Vmaf) / Math.Log2((double)bigger.Bytes / smaller.Bytes) : null;
    }

    /// <summary>Returns the next step from the current point.</summary>
    /// <param name="measured">Every measured point of the encoder (real VMAF, projected film size).</param>
    /// <param name="current">The point suggested so far (it reaches the target).</param>
    /// <param name="rules">The rules.</param>
    /// <param name="encoder">The encoder.</param>
    /// <param name="range">Its CRF range.</param>
    /// <param name="limitBytes">Largest film size worth encoding, or 0 for no limit.</param>
    /// <returns>The step.</returns>
    public static BalanceStep Next(IReadOnlyList<SizedProbe> measured, SizedProbe current, SuggestRules rules, VideoEncoder encoder, CrfRange range, long limitBytes)
    {
        ArgumentNullException.ThrowIfNull(measured);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(range);
        var ceiling = rules.CeilingFor(encoder);
        if (!rules.Balances || current.Probe.Vmaf >= ceiling)
        {
            return BalanceStep.Done;
        }

        var crf = current.Probe.Crf;
        var want = crf - StepFor(encoder);

        // Not past the ceiling: the VMAF per CRF measured just above the current point says where the ceiling is reached.
        var above = measured.Where(point => point.Probe.Crf > crf).OrderBy(point => point.Probe.Crf).FirstOrDefault();
        if (above is not null && current.Probe.Vmaf > above.Probe.Vmaf)
        {
            var perCrf = (current.Probe.Vmaf - above.Probe.Vmaf) / (above.Probe.Crf - crf);
            want = Math.Max(want, Math.Ceiling(crf - ((ceiling - current.Probe.Vmaf) / perCrf) - 1e-9));
        }

        want = Math.Max(want, range.Minimum);
        if (want > crf - 1)
        {
            return BalanceStep.Done;
        }

        var candidate = measured.Where(point => point.Probe.Crf < crf && Math.Abs(point.Probe.Crf - want) <= 1 + 1e-9)
            .OrderBy(point => Math.Abs(point.Probe.Crf - want))
            .ThenByDescending(point => point.Probe.Crf)
            .FirstOrDefault();
        if (candidate is null)
        {
            // Below the size limit's CRF the film only gets bigger.
            if (limitBytes > 0 && CrfSearchPolicy.LowestCrfWithin(measured, limitBytes, range) is { } lowest && want < lowest)
            {
                want = lowest;
            }

            return want > crf - 1 ? BalanceStep.Done : new BalanceStep(null, want);
        }

        if ((limitBytes > 0 && candidate.Bytes > limitBytes) || !rules.Reaches(candidate.Probe, encoder) || candidate.Probe.Vmaf > ceiling + CeilingTolerance)
        {
            return BalanceStep.Done;
        }

        // A better point that is not bigger (the noise of small steps) is taken as it is.
        return PerDoubling(current, candidate) is not { } gain
            ? candidate.Probe.Vmaf >= current.Probe.Vmaf ? new BalanceStep(candidate, null) : BalanceStep.Done
            : gain >= rules.PerDoubling ? new BalanceStep(candidate, null) : BalanceStep.Done;
    }

    /// <summary>
    /// Returns the balanced point that gives the film the most quality for its size: the expected film VMAF (the mean less the encoder's
    /// aim — AV1's samples promised 0.35 more than x265's on the user's verified encodes) less <see cref="SuggestRules.PerDoubling"/> for
    /// every doubling of the file — the same price balancing pays. On a tie the smaller file.
    /// </summary>
    /// <param name="balanced">Each encoder's balanced point.</param>
    /// <param name="rules">The rules.</param>
    /// <returns>The winner, or <see langword="null"/> without points.</returns>
    public static SuggestProbe? Choose(IReadOnlyList<SuggestProbe> balanced, SuggestRules rules)
    {
        ArgumentNullException.ThrowIfNull(balanced);
        ArgumentNullException.ThrowIfNull(rules);
        var sized = balanced.Where(point => point.ExpectedBytes > 0).ToList();
        if (sized.Count == 0)
        {
            return balanced.FirstOrDefault();
        }

        var smallest = sized.Min(point => point.ExpectedBytes);
        return sized.OrderByDescending(point => Math.Round(Value(point, rules, smallest), 6)).ThenBy(point => point.ExpectedBytes).First();
    }

    /// <summary>Returns what a balanced point is worth: its expected film VMAF less the price of its size above a reference size.</summary>
    /// <param name="point">The point.</param>
    /// <param name="rules">The rules.</param>
    /// <param name="referenceBytes">The size that costs nothing.</param>
    /// <returns>The value in VMAF.</returns>
    public static double Value(SuggestProbe point, SuggestRules rules, long referenceBytes)
    {
        ArgumentNullException.ThrowIfNull(point);
        ArgumentNullException.ThrowIfNull(rules);
        var doublings = point.ExpectedBytes > 0 && referenceBytes > 0 ? Math.Log2((double)point.ExpectedBytes / referenceBytes) : 0;
        return rules.FilmVmaf(point.Probe, point.Encoder) - (rules.PerDoubling * doublings);
    }
}
