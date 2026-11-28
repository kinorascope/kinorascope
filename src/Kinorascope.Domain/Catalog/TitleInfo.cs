using System.Globalization;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// Title information parsed from Plex-style folder/file names. Both raw names are kept because they
/// may differ (e.g. folder <c>The Keeper Of The Lanterns 1 - …</c> vs file <c>The Keeper Of The Lanterns - …</c>).
/// </summary>
/// <param name="Title">Clean title, e.g. <c>12 - Lantern Watch</c>.</param>
/// <param name="Year">Release year, when recognised.</param>
/// <param name="Edition">Edition text (Plex <c>{edition-…}</c> or free text after the year).</param>
/// <param name="CollectionName">Name of the enclosing collection folder (e.g. <c>Heroverse</c>), if any.</param>
/// <param name="RawFolderName">Folder name the title was parsed from.</param>
/// <param name="RawFileName">Main file name (without extension).</param>
/// <param name="IsRecognised"><see langword="true"/> when a title and a year were found.</param>
public sealed record TitleInfo(
    string Title,
    int? Year,
    string? Edition,
    string? CollectionName,
    string? RawFolderName,
    string? RawFileName,
    bool IsRecognised)
{
    /// <summary>Gets the display title, e.g. <c>The Glass Orchard (2010)</c>.</summary>
    public string DisplayTitle => Year is { } year
        ? string.Create(CultureInfo.InvariantCulture, $"{Title} ({year})")
        : Title;
}
