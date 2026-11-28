namespace Kinorascope.Domain.Transcoding;

/// <summary>One measured point of <em>Analyse &amp; suggest</em> with its projection onto the whole film.</summary>
/// <param name="Probe">The measurement (CRF, VMAF, weakest sample, bytes per second, speed).</param>
/// <param name="Preset">Preset of the measurement.</param>
/// <param name="IsSpeedComparison">Whether it is one of the preset comparisons after the search.</param>
/// <param name="ExpectedBytes">Projected size of the whole output.</param>
/// <param name="ExpectedTime">Projected encode time of the whole film.</param>
/// <param name="ReachesTarget">Whether the mean VMAF reaches the target.</param>
/// <param name="Encoder">The encoder of the measurement (x265 for suggestions stored before AV1).</param>
public sealed record SuggestProbe(
    CrfProbe Probe,
    X265Preset Preset,
    bool IsSpeedComparison,
    long ExpectedBytes,
    TimeSpan ExpectedTime,
    bool ReachesTarget,
    VideoEncoder Encoder = VideoEncoder.X265);

/// <summary>
/// The result of <em>Analyse &amp; suggest</em>: the quality value that reaches the VMAF target, with every probe and
/// the projection onto the film. It is stored with its queue entry and changes nothing until the user accepts it.
/// </summary>
/// <param name="Settings">The suggested settings: the measured ones with the found quality (goal <see cref="TranscodeGoal.QualityTarget"/>).</param>
/// <param name="Best">The chosen probe.</param>
/// <param name="Probes">Every probe of the search in order.</param>
/// <param name="Estimate">The projection onto the whole film.</param>
/// <param name="Measurement">The measurement of the chosen probe (for later estimates).</param>
/// <param name="ReachedTarget">Whether the target was reached.</param>
/// <param name="Elapsed">How long the analysis took.</param>
/// <param name="Results">Every measured point (search and speed comparisons) with its projection.</param>
/// <param name="SourceBytes">Size of the source (for the percentages).</param>
/// <param name="VmafTarget">The VMAF target of the search.</param>
/// <param name="Thorough">Whether the thorough search ran (6 samples of 20 s instead of 4 of 10 s).</param>
/// <param name="AnalysedAtUtc">When the analysis finished.</param>
/// <param name="SizeLimitBytes">Largest film size worth encoding (the user's minimum saving), or 0 for a suggestion stored before the limit.</param>
/// <param name="SourceHeight">The source's picture height (the queue's time left with parts at once), or 0 for a suggestion stored before it.</param>
/// <param name="Encoders">The encoders searched, or <see langword="null"/> for a suggestion stored before AV1 (its own encoder).</param>
/// <param name="Rules">The rules it was made by, or <see langword="null"/> for a suggestion stored before them (the mean against the target).</param>
/// <param name="Smallest">The smallest file that reaches the target, when known.</param>
/// <param name="Balanced">The balanced point, when balancing ran.</param>
/// <param name="Chosen">Another measured point the user put into the settings (the smallest at the target, "Use this CRF"), if any.</param>
/// <param name="BalancedPoints">
/// Each encoder's balanced point when more than one was balanced (the encoders are compared there —), or
/// <see langword="null"/>.
/// </param>
/// <param name="WholeSource">Whether the whole source was measured (a short GoPro clip): the film is what was measured.</param>
/// <param name="CopyVideo">
/// Whether the suggestion is to copy the video unchanged — a GoPro clip whose re-encode does not reach the target within the required saving;
/// <see cref="Best"/> is then what the search found.
/// </param>
/// <param name="Stopped">
/// Whether the user stopped the analysis and kept what it had measured (four probes of a thorough analysis can be
/// enough to choose from): the suggestion is made by the same rules from the probes measured until the stop — an encoder not
/// searched yet is missing, a balanced point only moves to probes already measured, and a GoPro clip is never copied.
/// </param>
public sealed record TranscodeSuggestion(
    TranscodeSettings Settings,
    CrfProbe Best,
    IReadOnlyList<CrfProbe> Probes,
    TranscodeEstimate Estimate,
    SegmentMeasurement Measurement,
    bool ReachedTarget,
    TimeSpan Elapsed,
    IReadOnlyList<SuggestProbe> Results,
    long SourceBytes,
    double VmafTarget,
    bool Thorough,
    DateTime AnalysedAtUtc,
    long SizeLimitBytes = 0,
    int SourceHeight = 0,
    IReadOnlyList<VideoEncoder>? Encoders = null,
    SuggestRules? Rules = null,
    CrfProbe? Smallest = null,
    CrfProbe? Balanced = null,
    SuggestPoint? Chosen = null,
    IReadOnlyList<SuggestPoint>? BalancedPoints = null,
    bool WholeSource = false,
    bool CopyVideo = false,
    bool Stopped = false)
{
    /// <summary>Gets the encoders searched.</summary>
    public IReadOnlyList<VideoEncoder> TriedEncoders => Encoders is { Count: > 0 } ? Encoders : [Settings.Encoder];

    /// <summary>Gets the rules it was made by (the plain ones for a suggestion stored by an earlier version).</summary>
    public SuggestRules RulesOrPlain => Rules ?? SuggestRules.Plain(VmafTarget);

    /// <summary>Gets the suggested point with its projection.</summary>
    public SuggestProbe? BestResult => Point(Settings.Encoder, Best.Crf);

    /// <summary>
    /// Gets the other point the user may prefer: the smallest file at the target when the balanced one is suggested, or the
    /// balanced one when the smallest is; <see langword="null"/> when both are the same.
    /// </summary>
    public SuggestProbe? Alternative =>
        (Smallest, Balanced) is ({ } smallest, { } balanced) && Math.Abs(smallest.Crf - balanced.Crf) > 0.01
            ? Point(Settings.Encoder, Math.Abs(Best.Crf - balanced.Crf) < 0.01 ? smallest.Crf : balanced.Crf)
            : null;

    /// <summary>Gets the projected change of the file size in percent (negative = smaller).</summary>
    public double SizeChangePercent => SourceBytes > 0 ? 100.0 * (Estimate.ExpectedBytes - SourceBytes) / SourceBytes : 0;

    /// <summary>Gets a value indicating whether the film would hardly get smaller (less than 5 % saving) — it does not pay off.</summary>
    public bool SavesHardlyAnything => SizeChangePercent >= -SuggestionPolicy.MinimumSavingPercent;

    /// <summary>Gets a value indicating whether the suggested file is small enough to be worth encoding (within the size limit).</summary>
    public bool FitsSizeLimit => SizeLimitBytes > 0 ? Estimate.ExpectedBytes <= SizeLimitBytes : !SavesHardlyAnything;

    /// <summary>
    /// Gets a value indicating whether <em>Accept all</em> takes the suggestion: it reaches the target within the size limit, or it copies the
    /// video of a GoPro clip that does not pay off.
    /// </summary>
    public bool IsRecommended => CopyVideo || (ReachedTarget && FitsSizeLimit);

    /// <summary>Gets a value indicating whether the suggestion can be accepted (it makes the file small enough, or it copies the video).</summary>
    public bool CanAccept => CopyVideo || FitsSizeLimit;

    /// <summary>
    /// Gets a value indicating whether the target is out of reach because of the size limit (the search stopped above the lowest CRF):
    /// the suggestion is the best quality that still makes the file small enough.
    /// </summary>
    public bool MissedBecauseOfSize => !ReachedTarget && FitsSizeLimit && SizeLimitBytes > 0 && Best.Crf > CrfSearchPolicy.RangeFor(Settings.Encoder).Minimum;

    /// <summary>Gets the saving the size limit asks for in percent of the source, or 0 without a limit.</summary>
    public double MinimumSavingPercent => SizeLimitBytes > 0 && SourceBytes > 0 ? Math.Round(100.0 * (SourceBytes - SizeLimitBytes) / SourceBytes) : 0;

    /// <summary>Returns whether a measured point is the chosen one.</summary>
    /// <param name="probe">The point.</param>
    /// <returns><see langword="true"/> for the suggested probe of the search.</returns>
    public bool IsBest(SuggestProbe probe) => probe is not null && !probe.IsSpeedComparison && probe.Encoder == Settings.Encoder && probe.Probe == Best;

    /// <summary>Returns a measured point of the search (not a speed comparison), if the analysis measured it.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <param name="crf">The CRF.</param>
    /// <returns>The point, or <see langword="null"/>.</returns>
    public SuggestProbe? Point(VideoEncoder encoder, double crf) =>
        Results.FirstOrDefault(result => !result.IsSpeedComparison && result.Encoder == encoder && Math.Abs(result.Probe.Crf - crf) < 0.01);

    /// <summary>Returns what an encoder's search found (the suggestion's text names every encoder tried).</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>Its chosen point, or <see langword="null"/> when it was not searched.</returns>
    public SuggestProbe? BestOf(VideoEncoder encoder)
    {
        var mine = Results.Where(result => !result.IsSpeedComparison && result.Encoder == encoder).ToList();
        var rules = RulesOrPlain;
        var chosen = CrfSearchPolicy.Choose([.. mine.Select(result => new SizedProbe(rules.Scored(result.Probe, encoder), result.ExpectedBytes))], VmafTarget, SizeLimitBytes);
        return chosen is null ? null : mine.First(result => Math.Abs(result.Probe.Crf - chosen.Probe.Crf) < 0.01);
    }

    /// <summary>Returns an encoder's balanced point the encoders were compared at, when the analysis balanced more than one.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The point, or <see langword="null"/>.</returns>
    public SuggestProbe? BalancedOf(VideoEncoder encoder) =>
        BalancedPoints?.FirstOrDefault(point => point.Encoder == encoder) is { } balanced ? Point(encoder, balanced.Crf) : null;
}

/// <summary>A measured point of an analysis the user chose instead of the suggested one.</summary>
/// <param name="Encoder">The encoder.</param>
/// <param name="Crf">The CRF.</param>
public sealed record SuggestPoint(VideoEncoder Encoder, double Crf);

/// <summary>How a stored suggestion relates to the entry's current settings.</summary>
public enum SuggestionStatus
{
    /// <summary>The entry has no suggestion.</summary>
    None = 0,

    /// <summary>Measured with the entry's video settings, not accepted yet.</summary>
    Open = 1,

    /// <summary>The entry uses the suggested quality.</summary>
    Accepted = 2,

    /// <summary>Measured with other video settings (encoder, preset, tune, parameters, VBV, HDR handling): analyse again.</summary>
    Outdated = 3,
}

/// <summary>
/// Rules of a stored suggestion: a suggestion holds only for the video settings it was measured with; accepting it sets
/// the measured quality and keeps everything else (audio, languages, verification).
/// </summary>
public static class SuggestionPolicy
{
    /// <summary>Saving below which a film "would hardly get smaller" (percent of the source).</summary>
    public const double MinimumSavingPercent = 5;

    /// <summary>Default saving a re-encode must reach for a suggestion (percent of the source; Settings → Encode).</summary>
    public const double DefaultRequiredSavingPercent = 20;

    /// <summary>Returns the encoders a film's analysis searches: Quick Sync only itself, otherwise the user's setting.</summary>
    /// <param name="current">The entry's encoder.</param>
    /// <param name="choice">Settings → Encode → <em>Encoders to try</em>.</param>
    /// <returns>The encoders, the entry's own first.</returns>
    public static IReadOnlyList<VideoEncoder> EncodersToTry(VideoEncoder current, SuggestEncoders choice)
    {
        if (current == VideoEncoder.QuickSync)
        {
            return [VideoEncoder.QuickSync];
        }

        return choice switch
        {
            SuggestEncoders.X265 => [VideoEncoder.X265],
            SuggestEncoders.Av1 => [VideoEncoder.SvtAv1],
            _ => current == VideoEncoder.SvtAv1 ? [VideoEncoder.SvtAv1, VideoEncoder.X265] : [VideoEncoder.X265, VideoEncoder.SvtAv1],
        };
    }

    /// <summary>
    /// Chooses between the encoders' results: of those reaching the target within the size limit the smallest file;
    /// otherwise of those within the limit the best quality; otherwise the smallest file. Whether a point reaches the target was decided
    /// by the suggestion's rules when it was measured (the aim and the weakest sample).
    /// </summary>
    /// <param name="results">Each encoder's chosen point (with its projected film size).</param>
    /// <param name="target">VMAF target (the points carry the decision).</param>
    /// <param name="limitBytes">Largest film size worth encoding, or 0 for no limit.</param>
    /// <returns>The winner, or <see langword="null"/> without results.</returns>
    public static SuggestProbe? ChooseEncoder(IReadOnlyList<SuggestProbe> results, double target, long limitBytes)
    {
        ArgumentNullException.ThrowIfNull(results);
        bool Fits(SuggestProbe result) => limitBytes <= 0 || result.ExpectedBytes <= limitBytes;
        return results.Where(result => result.ReachesTarget && Fits(result)).OrderBy(result => result.ExpectedBytes).FirstOrDefault()
               ?? results.Where(Fits).OrderByDescending(result => result.Probe.Vmaf).FirstOrDefault()
               ?? results.OrderBy(result => result.ExpectedBytes).FirstOrDefault();
    }

    /// <summary>
    /// Returns where a later encoder's search starts and the film size it must stay under (what can never be suggested is not
    /// worth measuring). Once an earlier encoder reached the target, a CRF of this encoder whose film is bigger can
    /// never win, so that size bounds the search like the required saving does (no CRF below one measured over it); and the search
    /// starts at the CRF of about the same quality as the earlier answer (x265 21 ≈ AV1 18, 2.5 AV1 steps per x265 step) instead of
    /// at the goal's CRF — one film's AV1 search went from CRF 18 up to 33 while x265 had already found 28.
    /// </summary>
    /// <param name="earlier">The best results of the encoders searched before.</param>
    /// <param name="encoder">The encoder about to be searched.</param>
    /// <param name="start">Its own start (the goal's CRF in its scale).</param>
    /// <param name="target">VMAF target.</param>
    /// <param name="limitBytes">Largest film size worth encoding, or 0 for no limit.</param>
    /// <returns>The start and the size bound (0 for none).</returns>
    public static (double Start, long BoundBytes) LaterSearch(IReadOnlyList<SuggestProbe> earlier, VideoEncoder encoder, double start, double target, long limitBytes)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        var found = earlier.Where(result => result.ReachesTarget && result.ExpectedBytes > 0 && (limitBytes <= 0 || result.ExpectedBytes <= limitBytes))
            .OrderBy(result => result.ExpectedBytes)
            .FirstOrDefault();
        return found is null
            ? (start, limitBytes)
            : (QualityPolicy.Convert(found.Probe.Crf, found.Encoder, encoder), limitBytes <= 0 ? found.ExpectedBytes : Math.Min(limitBytes, found.ExpectedBytes));
    }

    /// <summary>Returns the largest film size worth encoding: the source less the required saving (never more than the source).</summary>
    /// <param name="sourceBytes">Source size.</param>
    /// <param name="requiredSavingPercent">Saving the user asks for (0–90 %).</param>
    /// <returns>The limit in bytes, or 0 when the source size is unknown.</returns>
    public static long SizeLimit(long sourceBytes, double requiredSavingPercent) =>
        sourceBytes <= 0 ? 0 : (long)Math.Round(sourceBytes * (1 - (Math.Clamp(requiredSavingPercent, 0, 90) / 100)));

    /// <summary>Returns how a suggestion relates to the current settings.</summary>
    /// <param name="current">The entry's (or the editor's) settings.</param>
    /// <param name="suggestion">The suggestion, or <see langword="null"/>.</param>
    /// <returns>The status.</returns>
    public static SuggestionStatus Status(TranscodeSettings current, TranscodeSuggestion? suggestion)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (suggestion is null)
        {
            return SuggestionStatus.None;
        }

        // A copied video: accepted when the suggestion copies too; a suggested CRF stays open while the user copies by hand.
        if (suggestion.CopyVideo || current.CopyVideo)
        {
            return suggestion.CopyVideo && current.CopyVideo ? SuggestionStatus.Accepted : SuggestionStatus.Open;
        }

        // The analysis chooses the encoder too: switching between x265 and AV1 by hand does not outdate it — accepting
        // sets the measured encoder again. Quick Sync is measured only for itself; a suggestion stored before AV1 stays bound to its encoder.
        var encoderChosen = suggestion.Encoders is { Count: > 0 } && current.Encoder != VideoEncoder.QuickSync && suggestion.Settings.Encoder != VideoEncoder.QuickSync;
        if (!SameVideoApartFromQuality(encoderChosen ? current with { Encoder = suggestion.Settings.Encoder } : current, suggestion.Settings))
        {
            return SuggestionStatus.Outdated;
        }

        // Accepted: the suggested CRF, or the other measured point the user chose (the smallest at the target, "Use this CRF"); a
        // measured CRF that is only the entry's own (the search starts there) stays open, so that Accept all takes the suggestion.
        return current.RateControl is RateControlMode.Crf or RateControlMode.CappedCrf &&
               ((current.Encoder == suggestion.Settings.Encoder && Math.Abs(current.Quality - suggestion.Settings.Quality) < 0.01) ||
                (suggestion.Chosen is { } chosen && chosen.Encoder == current.Encoder && Math.Abs(chosen.Crf - current.Quality) < 0.01 &&
                 suggestion.Point(current.Encoder, current.Quality) is not null))
            ? SuggestionStatus.Accepted
            : SuggestionStatus.Open;
    }

    /// <summary>Returns the settings with the suggestion applied: the measured video settings and quality, everything else kept.</summary>
    /// <param name="current">The current settings.</param>
    /// <param name="suggestion">The suggestion.</param>
    /// <param name="point">Another measured point of the analysis (the smallest at the target, a row of the table), or the suggested one.</param>
    /// <returns>The new settings.</returns>
    public static TranscodeSettings Apply(TranscodeSettings current, TranscodeSuggestion suggestion, SuggestProbe? point = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(suggestion);
        var measured = suggestion.Settings;
        return current with
        {
            CopyVideo = point is null && suggestion.CopyVideo,
            Goal = TranscodeGoal.QualityTarget,
            Encoder = point?.Encoder ?? measured.Encoder,
            RateControl = measured.RateControl,
            Quality = point?.Probe.Crf ?? measured.Quality,
            TargetSizeBytes = null,
            VideoBitrateKbps = null,
            VbvMaxrateKbps = measured.VbvMaxrateKbps,
            VbvBufsizeKbps = measured.VbvBufsizeKbps,
            Preset = measured.Preset,
            FitTimeBudget = false,
            Tune = measured.Tune,
            UseRecommendedParams = measured.UseRecommendedParams,
            ExtraX265Params = measured.ExtraX265Params,
            DynamicHdr = measured.DynamicHdr,
        };
    }

    /// <summary>
    /// Returns the settings with a point of an analysis that was stopped before it stored a suggestion (e.g. x265 slow CRF 29 was
    /// measured and the AV1 search was not needed): the video settings the analysis was asked with, as the
    /// analysis measures them (CRF, no target size), and the point's encoder, CRF and speed; goal <em>Quality target</em>, the rest kept.
    /// </summary>
    /// <param name="current">The current settings.</param>
    /// <param name="analysed">The settings the analysis was asked with.</param>
    /// <param name="point">The measured point.</param>
    /// <returns>The new settings.</returns>
    public static TranscodeSettings ApplyStopped(TranscodeSettings current, TranscodeSettings analysed, SuggestProbe point)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(analysed);
        ArgumentNullException.ThrowIfNull(point);
        return current with
        {
            CopyVideo = false,
            Goal = TranscodeGoal.QualityTarget,
            Encoder = point.Encoder,
            RateControl = analysed.RateControl == RateControlMode.CappedCrf ? RateControlMode.CappedCrf : RateControlMode.Crf,
            Quality = point.Probe.Crf,
            TargetSizeBytes = null,
            VideoBitrateKbps = null,
            VbvMaxrateKbps = analysed.VbvMaxrateKbps,
            VbvBufsizeKbps = analysed.VbvBufsizeKbps,
            Preset = point.Preset,
            FitTimeBudget = false,
            Tune = analysed.Tune,
            UseRecommendedParams = analysed.UseRecommendedParams,
            ExtraX265Params = analysed.ExtraX265Params,
            DynamicHdr = analysed.DynamicHdr,
        };
    }

    /// <summary>
    /// Returns whether two settings encode the video the same way apart from the quality value and how it is reached (CRF, target
    /// size, bitrate): the CRF found for one holds for the other.
    /// </summary>
    /// <param name="a">First settings.</param>
    /// <param name="b">Second settings.</param>
    /// <returns><see langword="true"/> when the suggestion's CRF holds for both.</returns>
    public static bool SameVideoApartFromQuality(TranscodeSettings a, TranscodeSettings b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Encoder == b.Encoder && a.Preset == b.Preset && string.Equals(a.Tune, b.Tune, StringComparison.Ordinal) &&
               a.UseRecommendedParams == b.UseRecommendedParams && string.Equals(a.ExtraX265Params, b.ExtraX265Params, StringComparison.Ordinal) &&
               a.VbvMaxrateKbps == b.VbvMaxrateKbps && a.VbvBufsizeKbps == b.VbvBufsizeKbps && a.DynamicHdr == b.DynamicHdr;
    }
}
