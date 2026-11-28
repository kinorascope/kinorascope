using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Transcoding;

/// <summary>The user's choice for one track, overriding the automatic plan.</summary>
/// <param name="Index">Absolute stream index in the source.</param>
/// <param name="Action">Copy, convert or drop.</param>
public sealed record TrackChoice(int Index, TrackAction Action);

/// <summary>
/// Settings of one encode. Immutable; every simple choice maps onto these values, the advanced view edits them
/// directly. Stored with the queue entry and in the encode history.
/// </summary>
public sealed record TranscodeSettings
{
    /// <summary>Lowest accepted CRF / quality value.</summary>
    public const double MinimumQuality = 0;

    /// <summary>Highest accepted CRF / quality value of x265 and Quick Sync.</summary>
    public const double MaximumQuality = 51;

    /// <summary>Highest accepted CRF of SVT-AV1.</summary>
    public const double MaximumAv1Quality = 63;

    /// <summary>Default copy limit for lossy audio in kbit/s.</summary>
    public const int DefaultCopyLimitKbps = 640;

    /// <summary>The film's chosen default subtitle track when no subtitle is shown by default (<see cref="DefaultSubtitleTrack"/>).</summary>
    public const int NoTrack = -1;

    private static readonly IReadOnlyList<TrackChoice> NoChoices = [];
    private static readonly IReadOnlyList<string> NoLanguages = [];

    /// <summary>Gets the goal chosen in the simple settings (informational once the values are set).</summary>
    public TranscodeGoal Goal { get; init; } = TranscodeGoal.Balanced;

    /// <summary>Gets the video encoder.</summary>
    public VideoEncoder Encoder { get; init; } = VideoEncoder.X265;

    /// <summary>Gets the rate control.</summary>
    public RateControlMode RateControl { get; init; } = RateControlMode.Crf;

    /// <summary>
    /// Gets the CRF (x265 0–51, SVT-AV1 1–63) or ICQ quality (Quick Sync) for <see cref="RateControlMode.Crf"/> and
    /// <see cref="RateControlMode.CappedCrf"/>.
    /// </summary>
    public double Quality { get; init; } = 21;

    /// <summary>Gets the target file size in bytes for <see cref="RateControlMode.TargetSize"/>.</summary>
    public long? TargetSizeBytes { get; init; }

    /// <summary>Gets the video bitrate in kbit/s for <see cref="RateControlMode.Bitrate"/>.</summary>
    public int? VideoBitrateKbps { get; init; }

    /// <summary>Gets the VBV maximum rate in kbit/s (capped CRF, Dolby Vision).</summary>
    public int? VbvMaxrateKbps { get; init; }

    /// <summary>Gets the VBV buffer size in kbit (capped CRF, Dolby Vision).</summary>
    public int? VbvBufsizeKbps { get; init; }

    /// <summary>Gets the speed: the x265 preset, or for SVT-AV1 the preset it maps to (<see cref="QualityPolicy.SvtAv1Preset"/>).</summary>
    public X265Preset Preset { get; init; } = X265Preset.Slow;

    /// <summary>
    /// Gets a value indicating whether the speed chosen in the simple settings is <em>Fit in the time budget</em> — <see cref="Preset"/> is the
    /// one the budget gave when the settings were stored (informational, like <see cref="Goal"/>; any other speed is the one of the preset —
    /// <see cref="SpeedChoice.Of"/>).
    /// </summary>
    public bool FitTimeBudget { get; init; }

    /// <summary>Gets the x265 tune (<c>grain</c>, <c>animation</c>) or <see langword="null"/>; not used by the other encoders.</summary>
    public string? Tune { get; init; }

    /// <summary>Gets a value indicating whether the researched default x265 parameters are used (SDR / HDR sets).</summary>
    public bool UseRecommendedParams { get; init; } = true;

    /// <summary>Gets extra x265 parameters (<c>key=value:key=value</c>), applied after the recommended ones; validated; x265 only.</summary>
    public string? ExtraX265Params { get; init; }

    /// <summary>Gets the default audio handling.</summary>
    public AudioHandling Audio { get; init; } = AudioHandling.ConvertLarge;

    /// <summary>Gets the codec of converted audio tracks.</summary>
    public AudioCodec AudioCodec { get; init; } = AudioCodec.Ac3;

    /// <summary>Gets the bitrate of converted tracks with three or more channels (kbit/s).</summary>
    public int SurroundKbps { get; init; } = 640;

    /// <summary>Gets the bitrate of converted mono / stereo tracks (kbit/s).</summary>
    public int StereoKbps { get; init; } = 224;

    /// <summary>Gets the highest bitrate (kbit/s) of a lossy track that is still copied.</summary>
    public int CopyLimitKbps { get; init; } = DefaultCopyLimitKbps;

    /// <summary>Gets the user's per-track choices.</summary>
    public IReadOnlyList<TrackChoice> TrackChoices { get; init; } = [];

    /// <summary>Gets the audio languages left out (language keys).</summary>
    public IReadOnlyList<string> ExcludedAudioLanguages { get; init; } = [];

    /// <summary>Gets the subtitle languages left out (language keys).</summary>
    public IReadOnlyList<string> ExcludedSubtitleLanguages { get; init; } = [];

    /// <summary>
    /// Gets the film's own default audio track (its stream index in the source) — the one a player starts with — or <see langword="null"/>
    /// to follow <see cref="DefaultAudioLanguages"/> and the source's marks.
    /// </summary>
    public int? DefaultAudioTrack { get; init; }

    /// <summary>
    /// Gets the film's own default subtitle track (its stream index), <see cref="NoTrack"/> for no subtitle shown by default, or
    /// <see langword="null"/> to follow the rule (<see cref="NoDefaultSubtitle"/>, <see cref="DefaultSubtitleLanguages"/>, the source's marks).
    /// </summary>
    public int? DefaultSubtitleTrack { get; init; }

    /// <summary>
    /// Gets the rule for the default audio track: language keys in order of preference — the first language with a kept track wins; empty =
    /// the source's own mark (from Settings → Encode).
    /// </summary>
    public IReadOnlyList<string> DefaultAudioLanguages { get; init; } = [];

    /// <summary>Gets the rule for the default subtitle track: language keys in order of preference; empty = the source's own mark.</summary>
    public IReadOnlyList<string> DefaultSubtitleLanguages { get; init; } = [];

    /// <summary>Gets a value indicating whether the rule shows no subtitle by default (it wins over <see cref="DefaultSubtitleLanguages"/>).</summary>
    public bool NoDefaultSubtitle { get; init; }

    /// <summary>Gets what happens to HDR10+ / Dolby Vision metadata.</summary>
    public DynamicHdrHandling DynamicHdr { get; init; } = DynamicHdrHandling.Keep;

    /// <summary>Gets a value indicating whether VMAF is measured on samples after the encode.</summary>
    public bool VerifyWithVmaf { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the video is copied unchanged instead of encoded — a GoPro clip whose re-encode does not pay off goes
    /// into the MKV as it is, with its telemetry, date and camera. The encoder's values stay but are not used.
    /// </summary>
    public bool CopyVideo { get; init; }

    /// <summary>
    /// Gets a value indicating whether the video is encoded in one piece because the user chose it after the joined parts of this film
    /// did not pass the check (<em>Encode again in one piece</em>) — it is never cut into parts again.
    /// </summary>
    public bool InOnePiece { get; init; }

    /// <summary>Gets the default settings.</summary>
    public static TranscodeSettings Default { get; } = new();

    /// <summary>Returns the default bitrates of a converted-audio codec (surround, stereo) in kbit/s.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns>Surround and stereo bitrate.</returns>
    public static (int Surround, int Stereo) DefaultAudioBitrates(AudioCodec codec) => codec switch
    {
        AudioCodec.Opus => (320, 160),
        AudioCodec.Aac => (448, 192),
        _ => (640, 224),
    };

    /// <summary>
    /// Returns whether two settings encode the same way: every value equal, the track choices by track, the excluded languages as
    /// sets (their order means nothing) and the default-track languages in order (the first one found wins) — record equality compares
    /// the lists by reference.
    /// </summary>
    /// <param name="other">The other settings.</param>
    /// <returns><see langword="true"/> when nothing differs.</returns>
    public bool SameAs(TranscodeSettings other)
    {
        ArgumentNullException.ThrowIfNull(other);
        static TranscodeSettings WithoutLists(TranscodeSettings settings) =>
            settings with
            {
                TrackChoices = NoChoices,
                ExcludedAudioLanguages = NoLanguages,
                ExcludedSubtitleLanguages = NoLanguages,
                DefaultAudioLanguages = NoLanguages,
                DefaultSubtitleLanguages = NoLanguages,
            };
        static HashSet<string> Languages(IEnumerable<string> codes) => [.. codes.Select(LanguageCodes.Normalize)];
        static IEnumerable<string> Preferred(IEnumerable<string> codes) => codes.Select(LanguageCodes.Normalize).Distinct(StringComparer.Ordinal);
        static IEnumerable<TrackChoice> Choices(IEnumerable<TrackChoice> choices) =>
            choices.GroupBy(choice => choice.Index).Select(group => group.Last()).OrderBy(choice => choice.Index);

        return WithoutLists(this) == WithoutLists(other) &&
               Choices(TrackChoices).SequenceEqual(Choices(other.TrackChoices)) &&
               Languages(ExcludedAudioLanguages).SetEquals(Languages(other.ExcludedAudioLanguages)) &&
               Languages(ExcludedSubtitleLanguages).SetEquals(Languages(other.ExcludedSubtitleLanguages)) &&
               Preferred(DefaultAudioLanguages).SequenceEqual(Preferred(other.DefaultAudioLanguages)) &&
               Preferred(DefaultSubtitleLanguages).SequenceEqual(Preferred(other.DefaultSubtitleLanguages));
    }

    /// <summary>Returns the highest quality value of an encoder.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>51 for x265 and Quick Sync, 63 for SVT-AV1.</returns>
    public static double MaximumQualityFor(VideoEncoder encoder) => encoder == VideoEncoder.SvtAv1 ? MaximumAv1Quality : MaximumQuality;

    /// <summary>Checks the values (ranges, required values per rate control, VBV pairs, extra parameters).</summary>
    /// <returns>Success, or the first problem found.</returns>
    public Result Validate()
    {
        var maximum = MaximumQualityFor(Encoder);
        var minimum = Encoder == VideoEncoder.SvtAv1 ? 1 : MinimumQuality;
        if (Quality < minimum || Quality > maximum || double.IsNaN(Quality))
        {
            return Fail("Transcode.InvalidQuality", $"The quality value must lie between {minimum} and {maximum}.");
        }

        if (!Enum.IsDefined(Encoder))
        {
            return Fail("Transcode.UnknownEncoder", "The video encoder is not known.");
        }

        if (RateControl == RateControlMode.TargetSize && TargetSizeBytes is not > 0)
        {
            return Fail("Transcode.MissingTargetSize", "A target size is required for the target-size mode.");
        }

        if (RateControl == RateControlMode.Bitrate && VideoBitrateKbps is not (>= 100 and <= 200_000))
        {
            return Fail("Transcode.InvalidBitrate", "The video bitrate must lie between 100 and 200,000 kbit/s.");
        }

        if (RateControl == RateControlMode.CappedCrf && (VbvMaxrateKbps is null || VbvBufsizeKbps is null))
        {
            return Fail("Transcode.MissingVbv", "Capped CRF needs both the VBV maximum rate and the buffer size.");
        }

        if ((VbvMaxrateKbps is null) != (VbvBufsizeKbps is null) || VbvMaxrateKbps is <= 0 || VbvBufsizeKbps is <= 0)
        {
            return Fail("Transcode.InvalidVbv", "The VBV maximum rate and buffer size are set together and must be positive.");
        }

        if (Encoder == VideoEncoder.QuickSync && RateControl is RateControlMode.TargetSize or RateControlMode.CappedCrf)
        {
            return Fail("Transcode.UnsupportedRateControl", "Quick Sync supports constant quality and a video bitrate only.");
        }

        if (Tune is not (null or "grain" or "animation"))
        {
            return Fail("Transcode.InvalidTune", "The tune must be empty, grain or animation.");
        }

        if (SurroundKbps is < 64 or > 1536 || StereoKbps is < 32 or > 640 || CopyLimitKbps is < 64 or > 10_000)
        {
            return Fail("Transcode.InvalidAudioBitrate", "An audio bitrate is out of range.");
        }

        return X265ParamsPolicy.Validate(ExtraX265Params);
    }

    private static Result Fail(string code, string message) => Result.Failure(new Error(code, message));
}
