using System.Text.RegularExpressions;

namespace Kinorascope.Domain.Health;

/// <summary>
/// Tells FFmpeg's real decoder errors from its harmless messages. Learned on real files: after a seek the MP3 decoder misses a header, an OGM's subtitles go back in time, a Dolby Vision MKV carries an
/// unknown block addition, an H.264 stream has a truncated SEI, DivX 3 lacks an extension header, an HEVC sample that starts in an open
/// GOP misses the pictures before the seek (<c>Could not find ref with POC</c>, <c>Error constructing the frame RPS</c>, <c>Skipping invalid undecodable NALU</c> — an episode of a drama series: the
/// whole episode decodes without one error), an HEVC header names an invalid display window — all of them play fine. Real damage is the
/// video decoder reporting damaged macroblocks, concealed errors, invalid NAL units and the like (a remux copies it unchanged — a damaged film:
/// the same 154 errors before and after). Pure.
/// </summary>
public static partial class DecodeLogPolicy
{
    /// <summary>Returns whether one line of FFmpeg's error output is real damage.</summary>
    /// <param name="line">The line.</param>
    /// <returns><see langword="true"/> for real damage.</returns>
    public static bool IsRealError(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        // FFmpeg 8 reports a damaged packet of the video input stream itself ("[vist#0:0/mpeg4 …] Error submitting packet …",
        // "corrupt decoded frame"); the same words on an audio stream ("aist") right after a seek are harmless.
        if (VideoStreamError().IsMatch(line))
        {
            return true;
        }

        // Otherwise only the video decoders' damage counts, without the known harmless messages.
        return !Harmless().IsMatch(line) && VideoDecoder().IsMatch(line) && Damage().IsMatch(line);
    }

    /// <summary>Returns whether a message (also a stored, shortened one) is one of the known harmless messages.</summary>
    /// <param name="line">The message.</param>
    /// <returns><see langword="true"/> when harmless.</returns>
    public static bool IsKnownHarmless(string? line) => !string.IsNullOrWhiteSpace(line) && Harmless().IsMatch(line);

    /// <summary>Counts the real errors of FFmpeg's error output and returns the first one.</summary>
    /// <param name="output">The output.</param>
    /// <returns>How many and the first one.</returns>
    public static (int Count, string? First) Count(string? output)
    {
        if (string.IsNullOrEmpty(output))
        {
            return (0, null);
        }

        var errors = output.Split('\n').Select(line => line.Trim()).Where(IsRealError).ToList();
        return (errors.Count, errors.Count > 0 ? Shorten(errors[0]) : null);
    }

    private static string Shorten(string line)
    {
        var text = Address().Replace(line, "]");
        return text.Length <= 200 ? text : text[..200];
    }

    [GeneratedRegex(@"Header missing|Error submitting packet to decoder|non monotonically increasing dts|Invalid Block Addition|SEI type \d+ .*truncated|ext header missing|first frame is no keyframe|reference picture missing|Missing reference picture|mmco: unref short|co located POCs unavailable|Could not find ref with POC|Error constructing the frame RPS|Skipping invalid undecodable NALU|Invalid default display window|number of reference frames .* exceeds max|no frame!|Late SEI|Stream ends prematurely|Invalid timestamps|DTS \d+ .* < \d+ out of order|Last message repeated|Discarding excessive bitstream|packed B-frames|non-standard and wasteful",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Harmless();

    [GeneratedRegex(@"^\[(h264|hevc|mpeg4|msmpeg4\w*|mpeg2video|mpeg1video|vc1|wmv\d|av1|libdav1d|vp8|vp9|mjpeg|h263\w*|flv|theora|rv\d0|svq\d|indeo\d|cinepak|dvvideo|prores) @",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VideoDecoder();

    [GeneratedRegex(@"damaged|error|concealing|corrupt|illegal|invalid|out of range|unavailable|not reached|marker does not match|overread",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Damage();

    [GeneratedRegex(@"^\[vist#\d+:\d+/[^\]]*\].*(Error submitting packet|corrupt decoded frame|Decoding error)|Error while decoding stream #\d+:0\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VideoStreamError();

    [GeneratedRegex(@" @ [0-9a-fx]+\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();
}
