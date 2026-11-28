using System.Globalization;
using System.Text.RegularExpressions;

namespace Kinorascope.Infrastructure.ClaudeCli.Protocol;

/// <summary>
/// Recognises the "usage limit reached" text the CLI prints in <c>-p</c> mode (documented example:
/// <c>You've hit your session limit · resets 3:45pm</c>, exit code 1) and extracts the reset time — the second source
/// of quota information next to <c>rate_limit_event</c>.
/// </summary>
public static partial class LimitErrorTextParser
{
    /// <summary>Returns whether the text reports a usage limit.</summary>
    /// <param name="text">CLI output or error text.</param>
    /// <returns><see langword="true"/> for limit messages.</returns>
    public static bool IsLimitMessage(string? text) =>
        !string.IsNullOrWhiteSpace(text) && LimitPattern().IsMatch(text);

    /// <summary>Extracts the reset time (UTC) from a limit message, relative to <paramref name="nowLocal"/>.</summary>
    /// <param name="text">The message.</param>
    /// <param name="nowLocal">Current local time.</param>
    /// <returns>The reset time in UTC, or <see langword="null"/> when no time is given.</returns>
    public static DateTime? ParseResetUtc(string? text, DateTime nowLocal)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = ResetPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var minute = match.Groups["minute"].Success ? int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture) : 0;
        var meridiem = match.Groups["ampm"].Value.ToLowerInvariant();
        if (meridiem == "pm" && hour < 12)
        {
            hour += 12;
        }
        else if (meridiem == "am" && hour == 12)
        {
            hour = 0;
        }

        if (hour > 23 || minute > 59)
        {
            return null;
        }

        var date = nowLocal.Date;
        if (match.Groups["month"].Success &&
            DateTime.TryParseExact($"{match.Groups["month"].Value} {match.Groups["day"].Value} {nowLocal.Year}", "MMM d yyyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var explicitDate))
        {
            date = explicitDate < nowLocal.Date.AddDays(-1) ? explicitDate.AddYears(1) : explicitDate;
        }

        var reset = DateTime.SpecifyKind(date.AddHours(hour).AddMinutes(minute), DateTimeKind.Local);
        if (!match.Groups["month"].Success && reset <= nowLocal)
        {
            reset = reset.AddDays(1);
        }

        return reset.ToUniversalTime();
    }

    [GeneratedRegex(@"(hit|reached|exceeded).{0,40}\blimit\b|usage limit|rate limit", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LimitPattern();

    [GeneratedRegex(@"resets?\s+(?:at\s+)?(?:(?<month>[A-Z][a-z]{2})\s+(?<day>\d{1,2}),?\s+(?:at\s+)?)?(?<hour>\d{1,2})(?::(?<minute>\d{2}))?\s*(?<ampm>am|pm)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResetPattern();
}
