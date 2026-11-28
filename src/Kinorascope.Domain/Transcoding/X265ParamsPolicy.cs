using System.Text.RegularExpressions;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Transcoding;

/// <summary>
/// Validates the user's extra x265 parameters (<c>key=value:key=value</c>). Options that read or write files, or that
/// the app sets itself (passes, statistics, HDR10+ / Dolby Vision metadata, input description), are refused — they could write
/// outside the data folder or break the encode.
/// </summary>
public static partial class X265ParamsPolicy
{
    private static readonly HashSet<string> ManagedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "pass", "stats", "slow-firstpass", "csv", "csv-log-level", "analysis-save", "analysis-load", "analysis-reuse-file",
        "analysis-reuse-level", "dhdr10-info", "dolby-vision-rpu", "dolby-vision-profile", "qpfile", "zonefile", "zones",
        "scaling-list", "lambda-file", "recon", "recon-depth", "recon-y4m-exec", "input", "output", "input-res", "input-csp",
        "input-depth", "fps", "frames", "seek", "y4m", "log-level", "pools", "numa-pools", "frame-threads", "crf", "bitrate", "qp",
        "preset", "tune", "profile", "output-depth",
    };

    /// <summary>Checks the extra parameters.</summary>
    /// <param name="parameters">The text, e.g. <c>psy-rdoq=2:no-sao</c>; empty is valid.</param>
    /// <returns>Success, or why the text is refused.</returns>
    public static Result Validate(string? parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
        {
            return Result.Success();
        }

        foreach (var part in parameters.Split(':'))
        {
            var pair = part.Trim();
            if (pair.Length == 0)
            {
                return Fail("An empty parameter (two colons in a row).");
            }

            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var key = equals < 0 ? pair : pair[..equals];
            var value = equals < 0 ? null : pair[(equals + 1)..];
            if (!KeyPattern().IsMatch(key))
            {
                return Fail($"\"{key}\" is not an x265 parameter name.");
            }

            var plainKey = key.StartsWith("no-", StringComparison.OrdinalIgnoreCase) ? key[3..] : key;
            if (ManagedKeys.Contains(plainKey))
            {
                return Fail($"\"{key}\" is set by the app (or reads / writes files) and cannot be given here.");
            }

            if (value is not null && !ValuePattern().IsMatch(value))
            {
                return Fail($"The value of \"{key}\" contains characters that are not allowed.");
            }
        }

        return Result.Success();
    }

    /// <summary>Splits valid parameters into keys and values (the last value of a repeated key wins).</summary>
    /// <param name="parameters">Valid parameters.</param>
    /// <returns>Key / value pairs in order; flags have an empty value.</returns>
    public static IReadOnlyList<KeyValuePair<string, string>> Parse(string? parameters) =>
        string.IsNullOrWhiteSpace(parameters)
            ? []
            : parameters.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(pair =>
                {
                    var equals = pair.IndexOf('=', StringComparison.Ordinal);
                    return equals < 0
                        ? new KeyValuePair<string, string>(pair, string.Empty)
                        : new KeyValuePair<string, string>(pair[..equals], pair[(equals + 1)..]);
                })
                .ToList();

    /// <summary>Merges parameter lists: later lists override earlier keys, the order of first appearance is kept.</summary>
    /// <param name="lists">Parameter lists, lowest priority first.</param>
    /// <returns>The joined <c>key=value:key</c> text.</returns>
    public static string Merge(params IReadOnlyList<KeyValuePair<string, string>>[] lists)
    {
        ArgumentNullException.ThrowIfNull(lists);
        var order = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in lists.SelectMany(list => list))
        {
            var key = Canonical(pair.Key);
            if (!values.ContainsKey(key))
            {
                order.Add(key);
            }

            values[key] = pair.Value.Length == 0 ? pair.Key : $"{pair.Key}={pair.Value}";
        }

        return string.Join(':', order.Select(key => values[key]));
    }

    private static string Canonical(string key) =>
        key.StartsWith("no-", StringComparison.OrdinalIgnoreCase) ? key[3..].ToLowerInvariant() : key.ToLowerInvariant();

    private static Result Fail(string message) => Result.Failure(new Error("Transcode.InvalidX265Params", message));

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9-]{0,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[a-zA-Z0-9.,()+\-/ ]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValuePattern();
}
