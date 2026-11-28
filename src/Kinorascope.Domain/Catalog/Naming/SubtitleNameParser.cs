using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Kinorascope.Domain.Catalog.Naming;

/// <summary>
/// Recognises the language of external subtitle files in both styles found in the libraries:
/// <c>Title (Year) HR.srt</c> (space, upper case) and <c>Title (Year).hr.srt</c> (dot, lower case).
/// </summary>
public static partial class SubtitleNameParser
{
    /// <summary>Extensions treated as subtitle files.</summary>
    public static readonly FrozenSet<string> SubtitleExtensions =
        new[] { "srt", "sub", "idx", "ass", "ssa", "smi", "vtt" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> LanguageCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["hr"] = "hr", ["hrv"] = "hr", ["scr"] = "hr",
        ["sr"] = "sr", ["srp"] = "sr", ["scc"] = "sr",
        ["mk"] = "mk", ["mkd"] = "mk", ["mac"] = "mk",
        ["sl"] = "sl", ["slv"] = "sl",
        ["bs"] = "bs", ["bos"] = "bs",
        ["en"] = "en", ["eng"] = "en",
        ["de"] = "de", ["deu"] = "de", ["ger"] = "de",
        ["fr"] = "fr", ["fra"] = "fr", ["fre"] = "fr",
        ["es"] = "es", ["spa"] = "es",
        ["it"] = "it", ["ita"] = "it",
        ["ru"] = "ru", ["rus"] = "ru",
        ["pl"] = "pl", ["pol"] = "pl",
        ["cs"] = "cs", ["cze"] = "cs", ["ces"] = "cs",
        ["sk"] = "sk", ["slo"] = "sk", ["slk"] = "sk",
        ["hu"] = "hu", ["hun"] = "hu",
        ["ro"] = "ro", ["rum"] = "ro", ["ron"] = "ro",
        ["bg"] = "bg", ["bul"] = "bg",
        ["el"] = "el", ["gre"] = "el", ["ell"] = "el",
        ["tr"] = "tr", ["tur"] = "tr",
        ["nl"] = "nl", ["dut"] = "nl", ["nld"] = "nl",
        ["pt"] = "pt", ["por"] = "pt",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns whether an extension (without the dot) is a subtitle extension.</summary>
    /// <param name="extension">Extension without the dot.</param>
    /// <returns><see langword="true"/> for subtitle files.</returns>
    public static bool IsSubtitleExtension(string extension) => SubtitleExtensions.Contains(extension);

    /// <summary>Splits a subtitle base name into the media base name and the language code.</summary>
    /// <param name="baseName">Subtitle file name without extension.</param>
    /// <returns>The media base name (language and part suffix removed) and the normalised language code.</returns>
    public static (string MediaBaseName, string? LanguageCode) Parse(string baseName)
    {
        ArgumentNullException.ThrowIfNull(baseName);
        var trimmed = baseName.Trim();
        var match = LanguageSuffixPattern().Match(trimmed);
        if (match.Success && LanguageCodes.TryGetValue(match.Groups["lang"].Value, out var code))
        {
            return (match.Groups["base"].Value.Trim(), code);
        }

        return (trimmed, null);
    }

    [GeneratedRegex(@"^(?<base>.+?)[\s._-](?<lang>[A-Za-z]{2,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageSuffixPattern();
}
