using System.Globalization;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>One part of an encode's file under <em>Estimate</em>: the video, the sound, the subtitles, or the tracks left out.</summary>
/// <param name="Label">What the part is (<c>Video</c>, <c>Sound</c>, …).</param>
/// <param name="Value">Its size and which tracks (<c>7.00 GB · #2</c>).</param>
public sealed record FilePartRow(string Label, string Value)
{
    /// <summary>Returns the parts of a file: the video, the sound and subtitles that stay, and what is left out (only when anything is).</summary>
    /// <param name="file">The file.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<FilePartRow> Of(FileSize file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var c = CultureInfo.CurrentCulture;
        var rows = new List<FilePartRow>
        {
            new(Strings.Encode_PartVideo, string.Format(c, Strings.Encode_PartVideoValue, Format.Size(file.VideoBytes), file.VideoChangePercent, Format.Size(file.SourceVideoBytes))),
        };

        var sound = file.Tracks.Where(track => track.IsKept && track.Plan.Track.Kind == TrackKind.Audio).ToList();
        if (sound.Count > 0)
        {
            rows.Add(new(Strings.Encode_PartSound, string.Format(c, Strings.Encode_PartTracksValue, Format.Size(file.AudioBytes), FileSizeTexts.Numbers(sound))));
        }

        var subtitles = file.Tracks.Where(track => track.IsKept && track.Plan.Track.Kind == TrackKind.Subtitle).ToList();
        if (subtitles.Count > 0)
        {
            rows.Add(new(Strings.Encode_PartSubtitles, string.Format(c, Strings.Encode_PartTracksValue, Format.Size(file.SubtitleBytes), FileSizeTexts.Numbers(subtitles))));
        }

        var leftOut = file.Tracks.Where(track => !track.IsKept).ToList();
        if (leftOut.Count > 0)
        {
            rows.Add(new(Strings.Encode_PartLeftOut, string.Format(c, Strings.Encode_PartTracksValue, Format.Size(file.LeftOutBytes), FileSizeTexts.Numbers(leftOut))));
        }

        return rows;
    }
}

/// <summary>Texts of an encode's file in parts.</summary>
internal static class FileSizeTexts
{
    /// <summary>Returns the tracks' numbers as the track list shows them: <c>#2</c>, <c>#1, #3</c>.</summary>
    /// <param name="tracks">The tracks.</param>
    /// <returns>The text.</returns>
    public static string Numbers(IEnumerable<TrackSize> tracks) => string.Join(", ", tracks.Select(track => "#" + track.Plan.Track.Index.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// Returns the whole file of a suggestion in parts: <c>Whole file ≈ 18.48 GB (−78 %) = video ≈ 11.47 GB (−84 % of the original's video) + sound
    /// 7.00 GB (#2) + subtitles 6.5 MB (#4) — with the tracks ticked now.</c>
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="sourceBytes">The original file's size.</param>
    /// <returns>The text.</returns>
    public static string Whole(FileSize file, long sourceBytes)
    {
        ArgumentNullException.ThrowIfNull(file);
        var c = CultureInfo.CurrentCulture;
        var parts = new List<string> { string.Format(c, Strings.Encode_FileVideo, Format.Size(file.VideoBytes), file.VideoChangePercent) };
        var sound = file.Tracks.Where(track => track.IsKept && track.Plan.Track.Kind == TrackKind.Audio).ToList();
        if (sound.Count > 0)
        {
            parts.Add(string.Format(c, Strings.Encode_FileSound, Format.Size(file.AudioBytes), Numbers(sound)));
        }

        var subtitles = file.Tracks.Where(track => track.IsKept && track.Plan.Track.Kind == TrackKind.Subtitle).ToList();
        if (subtitles.Count > 0)
        {
            parts.Add(string.Format(c, Strings.Encode_FileSubtitles, Format.Size(file.SubtitleBytes), Numbers(subtitles)));
        }

        return string.Format(c, Strings.Encode_FileWhole, Format.Size(file.TotalBytes), FileSizePolicy.ChangePercent(file.TotalBytes, sourceBytes), string.Join(" + ", parts));
    }
}
