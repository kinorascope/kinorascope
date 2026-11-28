using System.Globalization;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Texts of what an encode does with a film's tracks, for its queue row.</summary>
internal static class TrackTexts
{
    /// <summary>
    /// Returns what happens to the sound and the subtitles in a few words: <c>sound: AC-3 5.1 copied</c>,
    /// <c>sound: TrueHD Atmos 7.1 → AC-3 5.1 640k, AC-3 5.1 copied, left out: 1 · subtitles: 1 of 4</c>.
    /// </summary>
    /// <param name="tracks">The planned tracks.</param>
    /// <returns>The text.</returns>
    public static string Row(IReadOnlyList<PlannedTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var c = CultureInfo.CurrentCulture;
        var audio = tracks.Where(track => track.Kind == TrackKind.Audio).ToList();
        var sound = audio.Where(track => track.Action != TrackAction.Drop).Select(Describe).ToList();
        var leftOut = audio.Count(track => track.Action == TrackAction.Drop);
        if (leftOut > 0)
        {
            sound.Add(string.Format(c, Strings.Encode_RowLeftOut, leftOut));
        }

        var parts = new List<string> { sound.Count == 0 ? Strings.Encode_RowNoSound : string.Format(c, Strings.Encode_RowSound, string.Join(", ", sound)) };
        var subtitles = tracks.Where(track => track.Kind == TrackKind.Subtitle).ToList();
        if (subtitles.Count > 0)
        {
            var kept = subtitles.Count(track => track.Action != TrackAction.Drop);
            parts.Add(kept == subtitles.Count
                ? string.Format(c, Strings.Encode_RowSubtitlesAll, kept)
                : string.Format(c, Strings.Encode_RowSubtitles, kept, subtitles.Count));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Describes one kept sound track: <c>AC-3 5.1 copied</c> or <c>TrueHD Atmos 7.1 → AC-3 5.1 640k</c>.</summary>
    private static string Describe(PlannedTrack track)
    {
        var source = $"{CodecNames.Source(track.Codec, track.Profile)} {CodecNames.Layout(track.Channels)}";
        return track is { Action: TrackAction.Convert, TargetCodec: { } codec }
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowTrackConverted, source,
                $"{CodecNames.Audio(codec)} {CodecNames.Layout(track.TargetChannels ?? track.Channels)}" + (track.TargetKbps is { } kbps ? $" {kbps}k" : string.Empty))
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowTrackCopied, source);
    }
}
