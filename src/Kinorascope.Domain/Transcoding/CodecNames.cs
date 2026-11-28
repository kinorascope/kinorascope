namespace Kinorascope.Domain.Transcoding;

/// <summary>
/// The names users know for sound and subtitle formats and channel layouts (<c>AC-3</c>, <c>TrueHD</c>, <c>DTS-HD MA</c>, <c>5.1</c>) —
/// not FFmpeg's codec ids (<c>ac3</c>, <c>truehd</c>) nor the enum names (<c>Ac3</c>). Used by every text that names a track.
/// </summary>
public static class CodecNames
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ac3"] = "AC-3",
        ["eac3"] = "E-AC-3",
        ["truehd"] = "TrueHD",
        ["mlp"] = "MLP",
        ["dts"] = "DTS",
        ["flac"] = "FLAC",
        ["alac"] = "ALAC",
        ["aac"] = "AAC",
        ["opus"] = "Opus",
        ["vorbis"] = "Vorbis",
        ["mp3"] = "MP3",
        ["mp2"] = "MP2",
        ["subrip"] = "SRT",
        ["srt"] = "SRT",
        ["ass"] = "ASS",
        ["ssa"] = "SSA",
        ["webvtt"] = "WebVTT",
        ["mov_text"] = "MP4 text",
        ["hdmv_pgs_subtitle"] = "PGS",
        ["dvd_subtitle"] = "VobSub",
        ["dvb_subtitle"] = "DVB",
    };

    /// <summary>Returns the name of a codec the app converts sound to.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns><c>AC-3</c>, <c>E-AC-3</c>, <c>Opus</c> or <c>AAC</c>.</returns>
    public static string Audio(AudioCodec codec) => codec switch
    {
        AudioCodec.Eac3 => "E-AC-3",
        AudioCodec.Opus => "Opus",
        AudioCodec.Aac => "AAC",
        _ => "AC-3",
    };

    /// <summary>
    /// Returns the name of a source track's format: the known name of FFmpeg's codec id, DTS by its profile (<c>DTS-HD MA</c>), and
    /// object audio marked (<c>TrueHD Atmos</c>); an unknown id stays as FFmpeg names it.
    /// </summary>
    /// <param name="codec">FFmpeg's codec id (<c>truehd</c>, <c>pcm_s24le</c>, <c>subrip</c>).</param>
    /// <param name="profile">FFmpeg's profile, if any (<c>DTS-HD MA</c>, <c>LC</c>, <c>Dolby TrueHD + Dolby Atmos</c>).</param>
    /// <returns>The name.</returns>
    public static string Source(string? codec, string? profile = null)
    {
        if (string.IsNullOrWhiteSpace(codec))
        {
            return string.IsNullOrWhiteSpace(profile) ? "?" : profile;
        }

        var name = codec.StartsWith("pcm_", StringComparison.OrdinalIgnoreCase) ? "PCM" : Known.GetValueOrDefault(codec, codec);
        if (string.IsNullOrWhiteSpace(profile))
        {
            return name;
        }

        if (string.Equals(codec, "dts", StringComparison.OrdinalIgnoreCase) && profile.StartsWith("DTS", StringComparison.OrdinalIgnoreCase))
        {
            return profile;
        }

        return profile.Contains("Atmos", StringComparison.OrdinalIgnoreCase) ? name + " Atmos" : name;
    }

    /// <summary>Returns whether a source format is lossless (TrueHD, MLP, FLAC, ALAC, PCM, DTS-HD Master Audio).</summary>
    /// <param name="codec">FFmpeg's codec id.</param>
    /// <param name="profile">FFmpeg's profile, if any.</param>
    /// <returns><see langword="true"/> for a lossless format.</returns>
    public static bool IsLossless(string? codec, string? profile) =>
        codec is "truehd" or "flac" or "alac" or "mlp" ||
        (codec?.StartsWith("pcm_", StringComparison.Ordinal) ?? false) ||
        (codec == "dts" && profile is { } dtsProfile && dtsProfile.Contains("MA", StringComparison.Ordinal));

    /// <summary>
    /// Returns a source track's format as its makers name it (<c>Dolby Digital Plus</c> · <c>E-AC-3</c> · <c>Dolby Atmos</c>), for the
    /// texts that describe a track in words; <see cref="Source"/> stays the short name of the lists.
    /// </summary>
    /// <param name="codec">FFmpeg's codec id.</param>
    /// <param name="profile">FFmpeg's profile, if any (<c>Dolby Digital Plus + Dolby Atmos</c>, <c>DTS-HD MA + DTS:X</c>).</param>
    /// <returns>The format.</returns>
    public static AudioFormat Format(string? codec, string? profile)
    {
        var lossless = IsLossless(codec, profile);
        var objects = profile switch
        {
            { } p when p.Contains("Atmos", StringComparison.OrdinalIgnoreCase) => "Dolby Atmos",
            { } p when p.Contains("DTS:X", StringComparison.OrdinalIgnoreCase) => "DTS:X",
            _ => null,
        };
        return codec?.ToLowerInvariant() switch
        {
            "ac3" => new AudioFormat("Dolby Digital", "AC-3", objects, false),
            "eac3" => new AudioFormat("Dolby Digital Plus", "E-AC-3", objects, false),
            "truehd" => new AudioFormat("Dolby TrueHD", null, objects, true),
            "dts" => new AudioFormat(DtsName(profile), null, objects, lossless),
            "aac" when profile is { } p && p.StartsWith("HE-AAC", StringComparison.OrdinalIgnoreCase) => new AudioFormat(p, null, null, false),
            _ => new AudioFormat(Source(codec), null, objects, lossless),
        };
    }

    /// <summary>Returns the format of a codec the app converts sound to.</summary>
    /// <param name="codec">The codec.</param>
    /// <returns>The format (always lossy, never object audio).</returns>
    public static AudioFormat Format(AudioCodec codec) => codec switch
    {
        AudioCodec.Eac3 => new AudioFormat("Dolby Digital Plus", "E-AC-3", null, false),
        AudioCodec.Opus => new AudioFormat("Opus", null, null, false),
        AudioCodec.Aac => new AudioFormat("AAC", null, null, false),
        _ => new AudioFormat("Dolby Digital", "AC-3", null, false),
    };

    /// <summary>Returns a channel layout as users know it.</summary>
    /// <param name="channels">The number of channels.</param>
    /// <returns><c>1.0</c>, <c>2.0</c>, <c>5.1</c>, <c>7.1</c>, otherwise e.g. <c>3ch</c>.</returns>
    public static string Layout(int channels) => channels switch
    {
        1 => "1.0",
        2 => "2.0",
        6 => "5.1",
        8 => "7.1",
        _ => $"{channels}ch",
    };

    private static string DtsName(string? profile)
    {
        // FFmpeg's DTS profiles: "DTS", "DTS-ES", "DTS 96/24", "DTS-HD HRA", "DTS-HD MA", "DTS Express", "DTS-HD MA + DTS:X" (IMAX).
        var core = profile?.Split(" + ", 2)[0].Trim();
        return core switch
        {
            null or "" => "DTS",
            "DTS-HD MA" => "DTS-HD Master Audio",
            "DTS-HD HRA" => "DTS-HD High Resolution Audio",
            _ when core.StartsWith("DTS", StringComparison.OrdinalIgnoreCase) => core,
            _ => "DTS",
        };
    }
}

/// <summary>A sound format as its makers name it.</summary>
/// <param name="Name">The name people know (<c>Dolby Digital Plus</c>, <c>DTS-HD Master Audio</c>, <c>AAC</c>).</param>
/// <param name="Short">The short name when it differs (<c>E-AC-3</c>, <c>AC-3</c>), otherwise <see langword="null"/>.</param>
/// <param name="Objects">The object audio it carries (<c>Dolby Atmos</c>, <c>DTS:X</c>), otherwise <see langword="null"/>.</param>
/// <param name="IsLossless">Whether the format is lossless.</param>
public sealed record AudioFormat(string Name, string? Short, string? Objects, bool IsLossless);
