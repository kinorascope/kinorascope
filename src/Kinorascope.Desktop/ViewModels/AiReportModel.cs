namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// What the question <i>Report a wrong AI verdict</i> shows (template in <c>SimpleViews.xaml</c>): the report's text to read and copy, and a
/// note while the e-mail address or the GitHub page is not set yet.
/// </summary>
/// <param name="Text">The report.</param>
/// <param name="Note">The note, or <see langword="null"/> when both ways are set.</param>
public sealed record AiReportModel(string Text, string? Note)
{
    /// <summary>Gets a value indicating whether the note shows.</summary>
    public bool HasNote => Note is not null;
}

/// <summary>
/// Where a report of a wrong AI verdict goes (Microsoft Store policy 11.16; both ways are offered — e-mail, private, and a GitHub
/// issue, public): the support address on the website's domain and the public repository's issues page. While one is empty its button
/// stays off and the report can still be copied.
/// </summary>
public static class AiReportChannels
{
    /// <summary>The support e-mail address.</summary>
    public const string SupportEmail = "support@kinorascope.com";

    /// <summary>The public repository's issues page.</summary>
    public const string IssuesPage = "https://github.com/kinorascope/kinorascope/issues";
}
