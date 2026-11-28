namespace Kinorascope.Domain.Transcoding;

/// <summary>One verified encode: what its analysis promised at the encoded CRF and what the verification measured on the film.</summary>
/// <param name="Encoder">The encoder.</param>
/// <param name="Promised">Mean VMAF of the analysis's samples at the encoded CRF (interpolated between measured CRFs).</param>
/// <param name="Measured">Mean VMAF the verification measured on the encoded film.</param>
/// <param name="FinishedUtc">When the encode finished.</param>
public sealed record VerifiedEncode(VideoEncoder Encoder, double Promised, double Measured, DateTime FinishedUtc)
{
    /// <summary>Gets how much better (positive) or worse the film came out than its samples promised.</summary>
    public double Difference => Measured - Promised;
}

/// <summary>One of the user's choices: the VMAF per doubling of the file it says he is willing to pay.</summary>
/// <param name="PerDoubling">The VMAF per doubling.</param>
/// <param name="FinishedUtc">When the film was encoded.</param>
public sealed record OwnerChoice(double PerDoubling, DateTime FinishedUtc);

/// <summary>
/// What <i>Analyse &amp; suggest</i> learns from the finished encodes. <b>C1 — calibration:</b> the
/// verification of each encode measures the whole film; on the user's first 22 verified encodes it came out between 1.6 below and 2.4
/// above what the samples promised (median +0.4, but one film in four at least 0.5 lower) — so the search aims higher by what the
/// samples overestimated in one film of four (the user's answer: "3 of 4 films reach the target"), per encoder once it has
/// <see cref="MinimumEncodes"/> encodes, otherwise from all; a difference over <see cref="OutlierDifference"/> is a failed measurement
/// (one film's false 81.9). <b>C2 — the user's taste:</b> the CRF he encoded among the measured ones says how much VMAF
/// per doubling of the file he paid (from the next smaller file that reaches the target) and declined (to the next bigger one); the
/// balanced threshold becomes the median of their last <see cref="RecentChoices"/> choices. Only suggestions made by these rules count
/// — their earlier choices followed the old suggestion ("history is not relevant").
/// </summary>
public static class SuggestionLearning
{
    /// <summary>Verified encodes an aim needs.</summary>
    public const int MinimumEncodes = 5;

    /// <summary>The most recent verified encodes that count.</summary>
    public const int RecentEncodes = 30;

    /// <summary>A difference this large is a failed measurement, not the samples' error.</summary>
    public const double OutlierDifference = 5;

    /// <summary>Share of films allowed below the target (the aim is this quantile of the differences).</summary>
    public const double ShareBelow = 0.25;

    /// <summary>Lowest aim offset.</summary>
    public const double LowestOffset = -0.5;

    /// <summary>Highest aim offset.</summary>
    public const double HighestOffset = 1.5;

    /// <summary>The user's choices a learned threshold needs.</summary>
    public const int MinimumChoices = 3;

    /// <summary>The most recent choices that count.</summary>
    public const int RecentChoices = 10;

    /// <summary>Lowest learned VMAF per doubling.</summary>
    public const double LowestPerDoubling = 0.5;

    /// <summary>Highest learned VMAF per doubling.</summary>
    public const double HighestPerDoubling = 6;

    /// <summary>Returns the VMAF an analysis promised for the encoded settings, or <see langword="null"/> when it did not measure them.</summary>
    /// <param name="suggestion">The film's suggestion.</param>
    /// <param name="encoded">The settings the film was encoded with.</param>
    /// <returns>The mean VMAF of the samples at that CRF (interpolated between the measured CRFs around it).</returns>
    public static double? Promised(TranscodeSuggestion suggestion, TranscodeSettings encoded)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        ArgumentNullException.ThrowIfNull(encoded);
        if (!Measures(suggestion, encoded))
        {
            return null;
        }

        return PointAt(SearchPoints(suggestion, encoded.Encoder), encoded.Quality)?.Probe.Vmaf;
    }

    /// <summary>Returns the aim offset of each encoder from the verified encodes (none without enough of them).</summary>
    /// <param name="encodes">The verified encodes.</param>
    /// <returns>The aims.</returns>
    public static IReadOnlyList<EncoderAim> Calibrate(IEnumerable<VerifiedEncode> encodes)
    {
        ArgumentNullException.ThrowIfNull(encodes);
        var recent = encodes.Where(encode => Math.Abs(encode.Difference) <= OutlierDifference).OrderByDescending(encode => encode.FinishedUtc).Take(RecentEncodes).ToList();
        var aims = new List<EncoderAim>();
        foreach (var encoder in Enum.GetValues<VideoEncoder>())
        {
            var own = recent.Where(encode => encode.Encoder == encoder).ToList();
            var basis = own.Count >= MinimumEncodes ? own : recent.Count >= MinimumEncodes ? recent : null;
            if (basis is null)
            {
                continue;
            }

            var offset = Math.Clamp(-Quantile([.. basis.Select(encode => encode.Difference)], ShareBelow), LowestOffset, HighestOffset);
            aims.Add(new EncoderAim(encoder, Math.Round(offset, 2), basis.Count));
        }

        return aims;
    }

    /// <summary>Returns a quantile of values (linear between the two nearest).</summary>
    /// <param name="values">The values.</param>
    /// <param name="share">The share below it (0–1).</param>
    /// <returns>The quantile, or 0 without values.</returns>
    public static double Quantile(IReadOnlyList<double> values, double share)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToList();
        var position = Math.Clamp(share, 0, 1) * (sorted.Count - 1);
        var below = (int)Math.Floor(position);
        var above = Math.Min(below + 1, sorted.Count - 1);
        return sorted[below] + ((sorted[above] - sorted[below]) * (position - below));
    }

    /// <summary>
    /// Returns the VMAF per doubling of the file one of the user's choices says he is willing to pay, or <see langword="null"/> when it
    /// says nothing: other video settings, a CRF outside the measured ones, or a suggestion made before these rules. A choice of the other
    /// encoder counts among that encoder's measured points (a user may prefer x265 over a suggested AV1).
    /// </summary>
    /// <param name="suggestion">The film's suggestion.</param>
    /// <param name="encoded">The settings the film was encoded with.</param>
    /// <returns>The threshold the choice shows.</returns>
    public static double? ChoiceThreshold(TranscodeSuggestion suggestion, TranscodeSettings encoded)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        ArgumentNullException.ThrowIfNull(encoded);
        if (suggestion.Rules is not { } rules || !Measures(suggestion, encoded))
        {
            return null;
        }

        var encoder = encoded.Encoder;
        var points = SearchPoints(suggestion, encoder);
        if (PointAt(points, encoded.Quality) is not { } chosen)
        {
            return null;
        }

        var crf = encoded.Quality;
        var step = BalancePolicy.StepFor(encoder);

        // Paid: from the next smaller file that reaches the target; declined: to the next bigger file (unless it was above the ceiling
        // or the size limit — then it was never offered).
        var smaller = points.Where(point => point.Probe.Crf > crf + 0.01 && point.Probe.Crf <= crf + step + 1 && rules.Reaches(point.Probe, encoder))
            .OrderBy(point => Math.Abs(point.Probe.Crf - (crf + step))).FirstOrDefault();
        var bigger = points.Where(point => point.Probe.Crf < crf - 0.01 && point.Probe.Crf >= crf - step - 1 && point.Probe.Vmaf <= rules.CeilingFor(encoder) &&
                                           (suggestion.SizeLimitBytes <= 0 || point.Bytes <= suggestion.SizeLimitBytes))
            .OrderBy(point => Math.Abs(point.Probe.Crf - (crf - step))).FirstOrDefault();
        var paid = smaller is null ? null : BalancePolicy.PerDoubling(smaller, chosen);
        var declined = bigger is null ? null : BalancePolicy.PerDoubling(chosen, bigger);
        double? value = (paid, declined) switch
        {
            ({ } p, { } d) => (p + d) / 2,
            ({ } p, null) => p * 0.9,
            (null, { } d) => d * 1.1,
            _ => null,
        };
        return value is > 0 ? Math.Clamp(value.Value, LowestPerDoubling, HighestPerDoubling) : null;
    }

    /// <summary>Returns the threshold learned from the user's choices (the median of the recent ones), or <see langword="null"/>.</summary>
    /// <param name="choices">His choices.</param>
    /// <returns>The threshold and how many choices it comes from.</returns>
    public static (double? PerDoubling, int Count) Learn(IEnumerable<OwnerChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var recent = choices.OrderByDescending(choice => choice.FinishedUtc).Take(RecentChoices).Select(choice => choice.PerDoubling).ToList();
        return recent.Count < MinimumChoices ? (null, recent.Count) : (Math.Round(Quantile(recent, 0.5), 2), recent.Count);
    }

    /// <summary>Returns whether the analysis measured the encoded video settings (apart from the CRF and the encoder it chose); a copied video teaches nothing.</summary>
    private static bool Measures(TranscodeSuggestion suggestion, TranscodeSettings encoded) =>
        !encoded.CopyVideo && encoded.RateControl is RateControlMode.Crf or RateControlMode.CappedCrf && suggestion.TriedEncoders.Contains(encoded.Encoder) &&
        SuggestionPolicy.SameVideoApartFromQuality(encoded with { Encoder = suggestion.Settings.Encoder }, suggestion.Settings);

    /// <summary>Returns an encoder's measured search points with their projected film size, by CRF.</summary>
    private static List<SizedProbe> SearchPoints(TranscodeSuggestion suggestion, VideoEncoder encoder) =>
        [.. suggestion.Results.Where(result => !result.IsSpeedComparison && result.Encoder == encoder)
            .Select(result => new SizedProbe(result.Probe, result.ExpectedBytes))
            .OrderBy(point => point.Probe.Crf)];

    /// <summary>Returns the point at a CRF: measured, or between the two measured around it (VMAF linear, size geometric).</summary>
    private static SizedProbe? PointAt(IReadOnlyList<SizedProbe> points, double crf)
    {
        if (points.FirstOrDefault(point => Math.Abs(point.Probe.Crf - crf) < 0.01) is { } exact)
        {
            return exact;
        }

        var below = points.LastOrDefault(point => point.Probe.Crf < crf);
        var above = points.FirstOrDefault(point => point.Probe.Crf > crf);
        if (below is null || above is null || below.Bytes <= 0 || above.Bytes <= 0)
        {
            return null;
        }

        var t = (crf - below.Probe.Crf) / (above.Probe.Crf - below.Probe.Crf);
        double Mix(double a, double b) => a + ((b - a) * t);
        var probe = new CrfProbe(crf, Mix(below.Probe.Vmaf, above.Probe.Vmaf), Mix(below.Probe.LowestSample, above.Probe.LowestSample),
            Mix(below.Probe.BytesPerSecond, above.Probe.BytesPerSecond), Mix(below.Probe.Fps, above.Probe.Fps));
        return new SizedProbe(probe, (long)Math.Round(Math.Exp(Mix(Math.Log(below.Bytes), Math.Log(above.Bytes)))));
    }
}
