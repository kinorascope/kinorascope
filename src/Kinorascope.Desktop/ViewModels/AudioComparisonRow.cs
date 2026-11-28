using System.Globalization;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// One kept audio track in the editor's <em>Expected quality</em>: what the original holds, what the new file will hold (format,
/// channels, bitrate, lossless or lossy, bit depth and sample rate) and what changes in words — lost Dolby Atmos / DTS:X, 7.1 folded to
/// 5.1, lossless becoming lossy.
/// </summary>
public sealed class AudioComparisonRow
{
    /// <summary>Initializes a new instance of the <see cref="AudioComparisonRow"/> class.</summary>
    /// <param name="comparison">The track compared.</param>
    public AudioComparisonRow(AudioComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        var track = comparison.Quality.Track.Track;
        var language = track.LanguageKey == LanguageCodes.Unknown ? Strings.Encode_LanguageUnknown : track.LanguageKey;
        Header = track.Title is { Length: > 0 } title
            ? string.Format(CultureInfo.CurrentCulture, Strings.Audio_TrackHeaderTitled, track.Index, language, title)
            : string.Format(CultureInfo.CurrentCulture, Strings.Audio_TrackHeader, track.Index, language);
        OriginalFormat = FormatName(comparison.Original.Format);
        OriginalDetails = Details(comparison.Original);
        if (comparison.Converted is not { } converted)
        {
            NewFormat = Strings.Audio_Copied;
            NewDetails = string.Empty;
            Losses = [];
            Quality = string.Empty;
            return;
        }

        NewFormat = FormatName(converted.Format);
        NewDetails = Details(converted);
        var losses = new List<string>();
        if (comparison.LostObjects is { } objects)
        {
            losses.Add(string.Format(CultureInfo.CurrentCulture, Strings.Audio_ObjectsLost, objects, CodecNames.Layout(converted.Channels)));
        }

        if (comparison.Quality.IsDownmix)
        {
            var (before, after) = (comparison.Original.Channels, converted.Channels);
            losses.Add(before == 8 && after == 6
                ? Strings.Audio_Downmix71
                : string.Format(CultureInfo.CurrentCulture, Strings.Audio_Downmix, CodecNames.Layout(before), CodecNames.Layout(after), before, after));
        }

        Losses = losses;
        var fidelity = Strings.ResourceManager.GetString("AudioFidelity_" + comparison.Quality.Fidelity, CultureInfo.CurrentCulture) ?? comparison.Quality.Fidelity.ToString();
        Quality = string.Format(CultureInfo.CurrentCulture, comparison.LosslessToLossy ? Strings.Audio_QualityLossless : Strings.Audio_QualityConverted, fidelity);
    }

    /// <summary>Gets the track's heading (<c>Track 1 · eng · “Commentary”</c>).</summary>
    public string Header { get; }

    /// <summary>Gets the original's format (<c>Dolby Digital Plus with Dolby Atmos (E-AC-3)</c>).</summary>
    public string OriginalFormat { get; }

    /// <summary>Gets the original's channels, bitrate, lossless or lossy, bit depth and sample rate.</summary>
    public string OriginalDetails { get; }

    /// <summary>Gets the new file's format, or <em>copied unchanged</em>.</summary>
    public string NewFormat { get; }

    /// <summary>Gets the new file's channels, bitrate and sample rate (empty when the track is copied).</summary>
    public string NewDetails { get; }

    /// <summary>Gets a value indicating whether the new file's details are shown (the track is converted).</summary>
    public bool HasNewDetails => NewDetails.Length > 0;

    /// <summary>Gets what the conversion loses, in words (shown as warnings).</summary>
    public IReadOnlyList<string> Losses { get; }

    /// <summary>Gets the sound quality of a converted track (empty when the track is copied).</summary>
    public string Quality { get; }

    /// <summary>Returns a format in words: the name, the object audio it carries and the short name (<c>Dolby Digital Plus with Dolby Atmos (E-AC-3)</c>).</summary>
    /// <param name="format">The format.</param>
    /// <returns>The text.</returns>
    public static string FormatName(AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var name = format.Objects is { } objects ? string.Format(CultureInfo.CurrentCulture, Strings.Audio_FormatWithObjects, format.Name, objects) : format.Name;
        return format.Short is { } shortName ? string.Format(CultureInfo.CurrentCulture, Strings.Audio_FormatShort, name, shortName) : name;
    }

    /// <summary>Returns a side's details: channels, bitrate, lossless or lossy, bit depth and sample rate — only the known ones.</summary>
    /// <param name="side">The original or the new file.</param>
    /// <returns>The text (<c>5.1 surround – 6 channels · 768 kbit/s · lossy · 48 kHz</c>).</returns>
    public static string Details(AudioSide side)
    {
        ArgumentNullException.ThrowIfNull(side);
        var parts = new List<string> { Channels(side.Channels) };
        if (side.Kbps is { } kbps)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Audio_Kbps, kbps));
        }

        parts.Add(side.Format.IsLossless ? Strings.Audio_Lossless : Strings.Audio_Lossy);
        var rate = side.SampleRate is { } hz ? (hz / 1000.0).ToString("0.#", CultureInfo.CurrentCulture) : null;
        var sampling = (side.BitDepth, rate) switch
        {
            ({ } bits, { } khz) => string.Format(CultureInfo.CurrentCulture, Strings.Audio_BitDepthRate, bits, khz),
            ({ } bits, null) => string.Format(CultureInfo.CurrentCulture, Strings.Audio_BitDepth, bits),
            (null, { } khz) => string.Format(CultureInfo.CurrentCulture, Strings.Audio_Rate, khz),
            _ => null,
        };
        if (sampling is not null)
        {
            parts.Add(sampling);
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Returns channels in words (<c>1.0 mono</c>, <c>2.0 stereo</c>, <c>5.1 surround – 6 channels</c>).</summary>
    /// <param name="channels">The number of channels.</param>
    /// <returns>The text.</returns>
    public static string Channels(int channels) => channels switch
    {
        1 => Strings.Audio_Mono,
        2 => Strings.Audio_Stereo,
        6 or 8 => string.Format(CultureInfo.CurrentCulture, Strings.Audio_Surround, CodecNames.Layout(channels), channels),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.Audio_ChannelCount, channels),
    };
}
