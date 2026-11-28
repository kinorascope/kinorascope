namespace Kinorascope.Domain.Catalog;

/// <summary>An external subtitle file next to the media.</summary>
/// <param name="RelativePath">Path relative to the library root.</param>
/// <param name="LanguageCode">Lower-case language code (e.g. <c>hr</c>, <c>sr</c>), when recognised.</param>
/// <param name="Format">Lower-case extension without the dot (e.g. <c>srt</c>, <c>sub</c>).</param>
public sealed record SubtitleFile(string RelativePath, string? LanguageCode, string Format);
