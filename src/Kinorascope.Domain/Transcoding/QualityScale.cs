namespace Kinorascope.Domain.Transcoding;

/// <summary>How visible the difference between the encode and the original is (from VMAF).</summary>
public enum VisibleDifference
{
    /// <summary>VMAF ≥ 96: no visible difference.</summary>
    None = 0,

    /// <summary>VMAF 93–96: very hard to see, even on a big screen.</summary>
    VeryHardToSee = 1,

    /// <summary>VMAF 90–93: small differences on a close look.</summary>
    SmallOnCloseLook = 2,

    /// <summary>VMAF 80–90: visible loss.</summary>
    Visible = 3,

    /// <summary>VMAF below 80: clearly worse.</summary>
    Clear = 4,
}

/// <summary>How faithful a kept audio track is to the original.</summary>
public enum AudioFidelity
{
    /// <summary>Copied bit for bit.</summary>
    Identical = 0,

    /// <summary>Converted at a rate listening tests rate as transparent for most listeners.</summary>
    Transparent = 1,

    /// <summary>Converted at a lower rate: good, differences possible on very good equipment.</summary>
    Good = 2,

    /// <summary>Converted at a low rate: differences can be audible.</summary>
    Audible = 3,
}

/// <summary>The expected audio quality of one kept track.</summary>
/// <param name="Track">The track plan.</param>
/// <param name="Fidelity">Fidelity class.</param>
/// <param name="ChannelsBefore">Channels of the source track.</param>
/// <param name="ChannelsAfter">Channels written.</param>
/// <param name="LosesObjectAudio">Whether Dolby Atmos / DTS:X objects are lost.</param>
public sealed record AudioQuality(TrackPlan Track, AudioFidelity Fidelity, int ChannelsBefore, int ChannelsAfter, bool LosesObjectAudio)
{
    /// <summary>Gets a value indicating whether channels are folded (7.1 → 5.1).</summary>
    public bool IsDownmix => ChannelsAfter < ChannelsBefore;
}

/// <summary>One side of a kept audio track: what the original holds, or what the new file will hold.</summary>
/// <param name="Format">The format.</param>
/// <param name="Channels">Channels.</param>
/// <param name="Kbps">Bitrate in kbit/s, when known.</param>
/// <param name="SampleRate">Sample rate in Hz, when known.</param>
/// <param name="BitDepth">Bits per sample of a lossless track, when known (a lossy format has none).</param>
public sealed record AudioSide(AudioFormat Format, int Channels, int? Kbps, int? SampleRate, int? BitDepth);

/// <summary>A kept audio track in the original and in the new file, and what changes between them.</summary>
/// <param name="Quality">The fidelity rating of the track.</param>
/// <param name="Original">The track in the original.</param>
/// <param name="Converted">The track in the new file, or <see langword="null"/> when it is copied unchanged.</param>
public sealed record AudioComparison(AudioQuality Quality, AudioSide Original, AudioSide? Converted)
{
    /// <summary>Gets a value indicating whether the track is copied unchanged.</summary>
    public bool IsCopied => Converted is null;

    /// <summary>Gets the object audio the conversion loses (<c>Dolby Atmos</c>, <c>DTS:X</c>), otherwise <see langword="null"/>.</summary>
    public string? LostObjects => Quality.LosesObjectAudio ? Original.Format.Objects ?? "Dolby Atmos / DTS:X" : null;

    /// <summary>Gets a value indicating whether a lossless track becomes lossy.</summary>
    public bool LosslessToLossy => Converted is not null && Original.Format.IsLossless;
}

/// <summary>
/// Turns measurements into a plain answer to "how much worse is it than the original". Video: VMAF
/// (Netflix, 0–100, the encode compared frame by frame with the original; 100 = no difference). Rules of thumb: below about 2
/// points nobody sees a difference, from about 3 some viewers do, about 6 points is one <em>just noticeable difference</em> (JND,
/// Netflix guidance — research disputes a fixed step). Audio: FFmpeg has no objective audio metric (PEAQ /
/// ViSQOL are not available as Windows tools), so each track gets a fidelity class from its codec and bitrate per channel.
/// </summary>
public static class QualityScale
{
    /// <summary>VMAF points of one just noticeable difference (rule of thumb).</summary>
    public const double JndPoints = 6;

    /// <summary>Returns the visible difference for a VMAF score.</summary>
    /// <param name="vmaf">VMAF (0–100).</param>
    /// <returns>The class.</returns>
    public static VisibleDifference Describe(double vmaf) => vmaf switch
    {
        >= 96 => VisibleDifference.None,
        >= 93 => VisibleDifference.VeryHardToSee,
        >= 90 => VisibleDifference.SmallOnCloseLook,
        >= 80 => VisibleDifference.Visible,
        _ => VisibleDifference.Clear,
    };

    /// <summary>Returns the share of the original's quality kept, in percent (the VMAF score read as a percentage).</summary>
    /// <param name="vmaf">VMAF (0–100).</param>
    /// <returns>Percent.</returns>
    public static double KeptPercent(double vmaf) => Math.Clamp(vmaf, 0, 100);

    /// <summary>Returns the distance to the original in just noticeable differences.</summary>
    /// <param name="vmaf">VMAF (0–100).</param>
    /// <returns>JND steps (0 = identical).</returns>
    public static double JndSteps(double vmaf) => Math.Max(0, 100 - vmaf) / JndPoints;

    /// <summary>Rates every kept audio track of a plan.</summary>
    /// <param name="tracks">The track plan.</param>
    /// <returns>One rating per kept audio track, in source order.</returns>
    public static IReadOnlyList<AudioQuality> Audio(TrackPlanResult tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return [.. tracks.Kept.Where(plan => plan.Track.Kind == TrackKind.Audio).Select(Rate)];
    }

    /// <summary>Rates one kept audio track.</summary>
    /// <param name="plan">The track plan.</param>
    /// <returns>The rating.</returns>
    public static AudioQuality Rate(TrackPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var before = Math.Max(1, plan.Track.Channels);
        if (plan.Action != TrackAction.Convert || plan.Kbps is not { } kbps || plan.Codec is not { } codec)
        {
            return new AudioQuality(plan, AudioFidelity.Identical, before, before, false);
        }

        var after = Math.Max(1, plan.Channels ?? before);
        var perChannel = (double)kbps / after;

        // Per-channel rates rated transparent in public listening tests (AC-3 640k 5.1 ≈ 107, Opus ≈ 48+, AAC / E-AC-3 ≈ 64+).
        var (transparent, good) = codec switch
        {
            AudioCodec.Opus => (48.0, 32.0),
            AudioCodec.Aac => (64.0, 48.0),
            AudioCodec.Eac3 => (64.0, 48.0),
            _ => (96.0, 64.0),
        };
        var fidelity = perChannel >= transparent ? AudioFidelity.Transparent : perChannel >= good ? AudioFidelity.Good : AudioFidelity.Audible;
        return new AudioQuality(plan, fidelity, before, after, plan.Track.HasObjectAudio);
    }

    /// <summary>Describes every kept audio track of a plan: the original, the new file and the rating.</summary>
    /// <param name="tracks">The track plan.</param>
    /// <returns>One comparison per kept audio track, in source order.</returns>
    public static IReadOnlyList<AudioComparison> CompareAudio(TrackPlanResult tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return [.. tracks.Kept.Where(plan => plan.Track.Kind == TrackKind.Audio).Select(Compare)];
    }

    /// <summary>Describes one kept audio track: the original, the new file (none when copied) and the rating.</summary>
    /// <param name="plan">The track plan.</param>
    /// <returns>The comparison.</returns>
    public static AudioComparison Compare(TrackPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var quality = Rate(plan);
        var track = plan.Track;
        var format = CodecNames.Format(track.Codec, track.Profile);
        var original = new AudioSide(format, quality.ChannelsBefore,
            track.Bitrate is { } bitrate and > 0 ? (int)Math.Round(bitrate / 1000.0) : null,
            track.SampleRate is > 0 ? track.SampleRate : null,
            format.IsLossless && track.BitDepth is > 0 ? track.BitDepth : null);
        if (plan.Action != TrackAction.Convert || plan.Codec is not { } codec)
        {
            return new AudioComparison(quality, original, null);
        }

        var converted = new AudioSide(CodecNames.Format(codec), quality.ChannelsAfter, plan.Kbps, ConvertedSampleRate(codec, original.SampleRate), null);
        return new AudioComparison(quality, original, converted);
    }

    /// <summary>
    /// Returns the sample rate FFmpeg writes when it converts to a codec: the supported rate nearest to the source's (AC-3 / E-AC-3:
    /// 32, 44.1 or 48 kHz; AAC up to 96 kHz; Opus always 48 kHz).
    /// </summary>
    /// <param name="codec">The codec written.</param>
    /// <param name="source">The source's sample rate, when known.</param>
    /// <returns>The rate in Hz, or <see langword="null"/> when the source's is unknown (Opus: always 48 kHz).</returns>
    public static int? ConvertedSampleRate(AudioCodec codec, int? source)
    {
        if (codec == AudioCodec.Opus)
        {
            return 48_000;
        }

        if (source is not { } rate || rate <= 0)
        {
            return null;
        }

        int[] supported = codec == AudioCodec.Aac
            ? [96_000, 88_200, 64_000, 48_000, 44_100, 32_000, 24_000, 22_050, 16_000, 12_000, 11_025, 8_000]
            : [48_000, 44_100, 32_000];
        return supported.OrderBy(candidate => Math.Abs(candidate - rate)).ThenByDescending(candidate => candidate).First();
    }
}
