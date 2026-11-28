using System.Globalization;
using System.Text;

namespace Kinorascope.Application.Catalog;

/// <summary>
/// A report of a wrong or inappropriate AI verdict to the developer (Microsoft Store policy 11.16: users can report AI-generated content):
/// the verdict's own text, score, class, model, prompt version and date, the app's version — never the film's title, path or frames
/// (the user adds them when they wish). Written in English, the developer's language, whatever the UI language. Pure; tested.
/// </summary>
public static class AiVerdictReport
{
    /// <summary>The longest reason and frame note kept: a <c>mailto:</c> link stays well below Windows' limit of about 2,000 characters.</summary>
    internal const int MaximumTextLength = 600;

    /// <summary>Returns the subject (also the issue title) of a report.</summary>
    /// <param name="appVersion">The app's version.</param>
    /// <returns>The subject.</returns>
    public static string Subject(string appVersion) => $"Wrong AI verdict ({appVersion})";

    /// <summary>Returns the text of a report.</summary>
    /// <param name="verdict">The verdict.</param>
    /// <param name="appVersion">The app's version.</param>
    /// <returns>The text.</returns>
    public static string Body(VerdictView verdict, string appVersion)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        var text = new StringBuilder()
            .AppendLine("What is wrong with this verdict:")
            .AppendLine()
            .AppendLine()
            .AppendLine("--- The verdict (written by the AI) ---")
            .AppendLine(string.Create(CultureInfo.InvariantCulture, $"Score: {verdict.Score.Value:0.0} / 10 · class: {verdict.SourceType} · confidence {verdict.Confidence:0.00}"))
            .AppendLine(CultureInfo.InvariantCulture, $"Reason: {Shorten(verdict.Reason)}");
        foreach (var note in verdict.FrameNotes.Take(5))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Frame {note.Index}: {Shorten(note.Note, 200)}");
        }

        return text
            .AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"Model: {verdict.ModelId}{(verdict.IsSecondOpinion ? " (second opinion)" : string.Empty)} · prompt {verdict.PromptVersion} · assessed {verdict.AssessedAtUtc:yyyy-MM-dd} (UTC)"))
            .AppendLine(CultureInfo.InvariantCulture, $"App: {appVersion}")
            .AppendLine()
            .Append("(The film's title, its files and its frames are not included — add them only if you wish.)")
            .ToString();
    }

    /// <summary>Returns a <c>mailto:</c> link with the report, or <see langword="null"/> without an address.</summary>
    /// <param name="address">The developer's support address, or <see langword="null"/> while none is set.</param>
    /// <param name="subject">Subject.</param>
    /// <param name="body">Text.</param>
    /// <returns>The link.</returns>
    public static Uri? Mail(string? address, string subject, string body) =>
        string.IsNullOrWhiteSpace(address) || !address.Contains('@', StringComparison.Ordinal)
            ? null
            : new Uri($"mailto:{address.Trim()}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}");

    /// <summary>Returns the link to a new issue with the report filled in, or <see langword="null"/> without a repository. The link names
    /// the repository's <c>ai-verdict.md</c> issue template, which labels the issue for anyone (a <c>labels</c> parameter alone is
    /// applied only for people who may label issues).</summary>
    /// <param name="issuesPage">The public repository's issues page (<c>https://github.com/owner/repo/issues</c>), or <see langword="null"/>.</param>
    /// <param name="title">Issue title.</param>
    /// <param name="body">Text.</param>
    /// <returns>The link.</returns>
    public static Uri? Issue(string? issuesPage, string title, string body)
    {
        if (string.IsNullOrWhiteSpace(issuesPage) || !Uri.TryCreate(issuesPage.Trim().TrimEnd('/'), UriKind.Absolute, out var page) ||
            page.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        return new Uri($"{page.AbsoluteUri.TrimEnd('/')}/new?template=ai-verdict.md&title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}&labels=ai-verdict");
    }

    private static string Shorten(string? text, int maximum = MaximumTextLength)
    {
        var flat = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return flat.Length <= maximum ? flat : flat[..(maximum - 1)].TrimEnd() + "…";
    }
}
