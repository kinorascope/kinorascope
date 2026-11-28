namespace Kinorascope.Domain.Transcoding;

/// <summary>Which point of an analysis is suggested.</summary>
public enum SuggestChoice
{
    /// <summary>Where a better quality still pays for its size (default).</summary>
    Balanced = 0,

    /// <summary>The smallest file that reaches the target.</summary>
    Smallest = 1,
}

/// <summary>How much higher an encoder's search aims than the user's target.</summary>
/// <param name="Encoder">The encoder.</param>
/// <param name="Offset">VMAF added to the target for the mean of the samples (negative: lower).</param>
/// <param name="Encodes">The verified encodes it comes from.</param>
public sealed record EncoderAim(VideoEncoder Encoder, double Offset, int Encodes);

/// <summary>
/// The rules a suggestion is made by (the best quality at an optimal size, not always the smallest
/// file): a CRF reaches the target only when the mean VMAF of its samples reaches the target plus the encoder's aim offset
/// (C1 — the verified encodes came out lower than their samples in one of four films) and its weakest sample is at most
/// <see cref="WeakestMargin"/> below the target (A — the mean hid a weak scene: one film's AV1 31 had 95.0 with a sample at
/// 91.7); the suggestion then moves to a better CRF while each doubling of the file buys at least <see cref="PerDoubling"/> VMAF,
/// never above <see cref="Ceiling"/> (the threshold can be learned from the user's choices). Since real encodes came out
/// below their samples (samples of 97.44 / 97.13, films of 96.14 / 96.91) the ceiling holds for the film, not the samples: a point's mean less the encoder's aim (<see cref="FilmCeiling"/>).
/// </summary>
/// <param name="Target">The user's VMAF target.</param>
/// <param name="WeakestMargin">How far below the target the weakest sample may be (0 = only the mean decides).</param>
/// <param name="PerDoubling">VMAF a doubling of the file must buy for a better CRF (0 = no balancing: the smallest file is suggested).</param>
/// <param name="CeilingAbove">How far above the target balancing may go (0 = no ceiling).</param>
/// <param name="Choice">Which point is suggested.</param>
/// <param name="Aims">The aim offsets per encoder from the verified encodes (none: the target itself).</param>
/// <param name="LearnedFrom">The user's choices <see cref="PerDoubling"/> was learned from (0 = the setting).</param>
/// <param name="FilmCeiling">Whether the ceiling holds for the film (the mean less the aim) — <see langword="false"/> for rules stored before.</param>
public sealed record SuggestRules(
    double Target,
    double WeakestMargin,
    double PerDoubling,
    double CeilingAbove,
    SuggestChoice Choice,
    IReadOnlyList<EncoderAim>? Aims = null,
    int LearnedFrom = 0,
    bool FilmCeiling = false)
{
    /// <summary>Default distance of the weakest sample below the target.</summary>
    public const double DefaultWeakestMargin = 3;

    /// <summary>Default VMAF a doubling of the file must buy.</summary>
    public const double DefaultPerDoubling = 2;

    /// <summary>Default ceiling above the target (97 for 95: beyond it practically nobody sees a difference).</summary>
    public const double DefaultCeilingAbove = 2;

    /// <summary>Gets a value indicating whether the weakest sample counts.</summary>
    public bool HasFloor => WeakestMargin > 0;

    /// <summary>Gets the VMAF the weakest sample must reach.</summary>
    public double Floor => Target - WeakestMargin;

    /// <summary>Gets a value indicating whether the suggestion moves to a better CRF while the quality pays for the size.</summary>
    public bool Balances => PerDoubling > 0;

    /// <summary>Gets the highest VMAF balancing goes to (in the film when <see cref="FilmCeiling"/>).</summary>
    public double Ceiling => CeilingAbove > 0 ? Target + CeilingAbove : 100;

    /// <summary>Returns the rules of a suggestion stored by an earlier version: the mean against the target, the smallest file.</summary>
    /// <param name="target">The VMAF target.</param>
    /// <returns>The rules.</returns>
    public static SuggestRules Plain(double target) => new(target, 0, 0, 0, SuggestChoice.Smallest);

    /// <summary>Returns the aim offset of an encoder.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>VMAF added to the target for the mean.</returns>
    public double Offset(VideoEncoder encoder) => Aims?.FirstOrDefault(aim => aim.Encoder == encoder)?.Offset ?? 0;

    /// <summary>Returns the mean VMAF an encoder's samples must reach.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The aim.</returns>
    public double AimFor(VideoEncoder encoder) => Target + Offset(encoder);

    /// <summary>
    /// Returns the highest mean of an encoder's samples balancing goes to: the ceiling plus the encoder's aim when the ceiling holds for
    /// the film (x265 at +0.45: 97.45 for 97), the ceiling itself before.
    /// </summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The highest mean.</returns>
    public double CeilingFor(VideoEncoder encoder) => CeilingAbove > 0 && FilmCeiling ? Ceiling + Offset(encoder) : Ceiling;

    /// <summary>Returns the VMAF the film is expected to reach at a probe: its mean less the encoder's aim offset.</summary>
    /// <param name="probe">The probe.</param>
    /// <param name="encoder">Its encoder.</param>
    /// <returns>The expected film VMAF.</returns>
    public double FilmVmaf(CrfProbe probe, VideoEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(probe);
        return probe.Vmaf - Offset(encoder);
    }

    /// <summary>
    /// Returns a probe's score against the target: its mean less the aim offset, but no more than its weakest sample plus the margin —
    /// the score reaches the target exactly when both conditions hold, and the search aims with it like with a mean.
    /// </summary>
    /// <param name="probe">The probe.</param>
    /// <param name="encoder">Its encoder.</param>
    /// <returns>The score.</returns>
    public double Score(CrfProbe probe, VideoEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var mean = probe.Vmaf - Offset(encoder);
        return HasFloor ? Math.Min(mean, probe.LowestSample + WeakestMargin) : mean;
    }

    /// <summary>Returns whether a probe reaches the target by these rules.</summary>
    /// <param name="probe">The probe.</param>
    /// <param name="encoder">Its encoder.</param>
    /// <returns><see langword="true"/> when the mean reaches the aim and the weakest sample the floor.</returns>
    public bool Reaches(CrfProbe probe, VideoEncoder encoder) => Score(probe, encoder) >= Target;

    /// <summary>Returns whether a probe misses only because of its weakest sample.</summary>
    /// <param name="probe">The probe.</param>
    /// <param name="encoder">Its encoder.</param>
    /// <returns><see langword="true"/> when the mean reaches the aim but the weakest sample is below the floor.</returns>
    public bool WeakestTooLow(CrfProbe probe, VideoEncoder encoder) =>
        HasFloor && probe is not null && probe.Vmaf >= AimFor(encoder) && probe.LowestSample < Floor;

    /// <summary>Returns the probe with its score in place of the mean (what the search and the choice work with).</summary>
    /// <param name="probe">The probe.</param>
    /// <param name="encoder">Its encoder.</param>
    /// <returns>The scored probe.</returns>
    public CrfProbe Scored(CrfProbe probe, VideoEncoder encoder) => probe with { Vmaf = Score(probe, encoder) };
}
