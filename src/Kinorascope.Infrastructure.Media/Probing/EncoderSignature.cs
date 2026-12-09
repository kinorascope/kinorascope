using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kinorascope.Application.Catalog;

namespace Kinorascope.Infrastructure.Media.Probing;

/// <summary>
/// Reads the settings an encoder writes into the video itself — x265 and x264 put their version and every option into the first
/// picture's user data (a few kilobytes into a file), XviD and DivX their build — and names the ones that shape the picture most. Pure.
/// </summary>
public static partial class EncoderSignature
{
    /// <summary>How much of a file's start is searched (the signature sits a few kilobytes in; an MP4 with its index first, later).</summary>
    public const int SearchBytes = 1 << 20;

    private static readonly string[] X265Keys =
        ["deblock", "no-deblock", "psy-rd", "psy-rdoq", "aq-mode", "aq-strength", "sao", "no-sao", "bframes", "ref", "rd", "me", "subme", "cutree", "no-cutree",
            "nr-intra", "nr-inter", "hdr10-opt"];

    private static readonly string[] X264Keys = ["deblock", "psy_rd", "aq", "bframes", "ref", "me", "subme", "trellis", "nr", "mbtree", "keyint", "weightp"];

    /// <summary>Finds the encoder's signature in the start of a file.</summary>
    /// <param name="head">The file's first bytes.</param>
    /// <param name="writingLibrary">The video stream's <c>ENCODER</c> tag (e.g. <c>Lavc58.91.100 libx265</c>), if any.</param>
    /// <returns>The encoder section's lines (empty when nothing was found).</returns>
    public static IReadOnlyList<FileDetailLine> Read(ReadOnlySpan<byte> head, string? writingLibrary)
    {
        var text = Encoding.Latin1.GetString(head);
        var lines = new List<FileDetailLine>();
        if (X265().Match(text) is { Success: true } x265)
        {
            lines.Add(new FileDetailLine(FileFact.Encoder, string.Create(CultureInfo.InvariantCulture,
                $"x265 {x265.Groups["version"].Value} (build {x265.Groups["build"].Value}) · {x265.Groups["platform"].Value} · {x265.Groups["compiler"].Value} · {x265.Groups["depth"].Value} bit")));
            AddLibrary(lines, writingLibrary);
            AddOptions(lines, Options(x265.Groups["options"].Value, ' '), X265Keys, "rc", "crf", "bitrate", "vbv-maxrate", "vbv-bufsize", "pass", "stats-read");
        }
        else if (X264().Match(text) is { Success: true } x264)
        {
            lines.Add(new FileDetailLine(FileFact.Encoder, string.Create(CultureInfo.InvariantCulture, $"x264 core {x264.Groups["core"].Value}{x264.Groups["revision"].Value}")));
            AddLibrary(lines, writingLibrary);
            AddOptions(lines, Options(x264.Groups["options"].Value, ' '), X264Keys, "rc", "crf", "bitrate", "vbv_maxrate", "vbv_bufsize", "pass", "stats-read");
        }
        else if (Xvid().Match(text) is { Success: true } xvid)
        {
            lines.Add(new FileDetailLine(FileFact.Encoder, string.Create(CultureInfo.InvariantCulture, $"XviD build {int.Parse(xvid.Groups["build"].Value, CultureInfo.InvariantCulture)}")));
            AddLibrary(lines, writingLibrary);
        }
        else if (Divx().Match(text) is { Success: true } divx)
        {
            var version = string.Join('.', divx.Groups["version"].Value.ToCharArray());
            var build = divx.Groups["build"].Success ? $" build {divx.Groups["build"].Value}" : string.Empty;
            var packed = divx.Groups["packed"].Success ? " · packed bitstream" : string.Empty;
            lines.Add(new FileDetailLine(FileFact.Encoder, $"DivX {version}{build}{packed}"));
            AddLibrary(lines, writingLibrary);
        }
        else
        {
            AddLibrary(lines, writingLibrary);
        }

        return lines;
    }

    private static void AddLibrary(List<FileDetailLine> lines, string? writingLibrary)
    {
        if (!string.IsNullOrWhiteSpace(writingLibrary))
        {
            lines.Add(new FileDetailLine(FileFact.WritingLibrary, writingLibrary.Trim()));
        }
    }

    private static void AddOptions(
        List<FileDetailLine> lines, IReadOnlyList<(string Key, string Value)> options, string[] keyNames, string rcKey, string crfKey, string bitrateKey,
        string maxKey, string bufferKey, string passKey, string statsKey)
    {
        string? Get(string key) => options.FirstOrDefault(o => o.Key == key).Value;
        var rc = Get(rcKey);
        var passes = Get(statsKey) is { } read && read != "0" ? 2 : Get(passKey) is { } pass && pass != "0" ? int.Parse(pass, CultureInfo.InvariantCulture) : 1;
        var rate = rc switch
        {
            "crf" when Get(crfKey) is { } crf => $"CRF {crf}",
            "abr" or "2pass" or "cbr" when Get(bitrateKey) is { } bitrate => $"{rc.ToUpperInvariant()} {Kbps(bitrate)}",
            "cqp" => "CQP",
            null => null,
            _ => rc.ToUpperInvariant(),
        };
        if (rate is not null)
        {
            lines.Add(new FileDetailLine(FileFact.RateControl, passes > 1 ? $"{rate} · 2 passes" : rate));
        }

        if (Get(maxKey) is { } max && max != "0")
        {
            lines.Add(new FileDetailLine(FileFact.MaximumBitrate,
                Get(bufferKey) is { } buffer && buffer != "0" ? $"{Kbps(max)} (VBV, buffer {Kbps(buffer)})" : $"{Kbps(max)} (VBV)"));
        }

        // A noise reduction of 0 is none — named only when it works.
        var key = options.Where(o => keyNames.Contains(o.Key) && !(o.Key.StartsWith("nr", StringComparison.Ordinal) && o.Value is "0" or "0.0"))
            .Select(o => o.Value.Length == 0 ? o.Key : $"{o.Key}={o.Value}").ToList();
        if (key.Count > 0)
        {
            lines.Add(new FileDetailLine(FileFact.KeySettings, string.Join(" · ", key)));
        }

        lines.Add(new FileDetailLine(FileFact.AllSettings, string.Join(' ', options.Select(o => o.Value.Length == 0 ? o.Key : $"{o.Key}={o.Value}"))));
    }

    private static string Kbps(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var kbps)
            ? string.Format(CultureInfo.CurrentCulture, "{0:N0} kbit/s", kbps)
            : value;

    private static List<(string Key, string Value)> Options(string text, char separator) =>
        [.. text.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .TakeWhile(option => option.All(c => c >= ' ' && c < 127))
            .Select(option => option.Split('=', 2) is [var key, var value] ? (key, value) : (option, string.Empty))];

    [GeneratedRegex(@"x265 \(build (?<build>\d+)\) - (?<version>[^:\s]+):\[(?<platform>[^\]]*)\]\[(?<compiler>[^\]]*)\]\[\d+ bit\] (?<depth>\d+)bit[^\x00]*?options: (?<options>[ -~]+)", RegexOptions.CultureInvariant)]
    private static partial Regex X265();

    [GeneratedRegex(@"x264 - core (?<core>\d+)(?<revision> r\d+ [0-9a-f]+)? - H\.264/MPEG-4 AVC codec[ -~]*? - options: (?<options>[ -~]+)", RegexOptions.CultureInvariant)]
    private static partial Regex X264();

    [GeneratedRegex(@"XviD(?<build>\d{4})", RegexOptions.CultureInvariant)]
    private static partial Regex Xvid();

    [GeneratedRegex(@"DivX(?<version>\d{3})(?:Build|b)?(?<build>\d+)?(?<packed>p)?", RegexOptions.CultureInvariant)]
    private static partial Regex Divx();
}
