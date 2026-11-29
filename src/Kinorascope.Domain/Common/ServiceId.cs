using System.Text.RegularExpressions;

namespace Kinorascope.Domain.Common;

/// <summary>
/// An online service or an id namespace: <c>plex</c>, <c>tmdb</c>, <c>tvmaze</c>, <c>wikidata</c>, <c>imdb</c>, <c>tvdb</c>,
/// <c>anthropic-api</c>, <c>claude-code</c> … A value, never a column: a new service needs no schema change.
/// </summary>
public readonly partial record struct ServiceId
{
    /// <summary>Initializes a new instance of the <see cref="ServiceId"/> struct.</summary>
    /// <param name="value">Lower-case letters, digits and hyphens, 2–32 characters.</param>
    /// <exception cref="ArgumentException">The value is not such a name.</exception>
    public ServiceId(string value)
    {
        if (value is null || !Pattern().IsMatch(value))
        {
            throw new ArgumentException($"'{value}' is not a service id (lower-case letters, digits and hyphens, 2–32 characters).", nameof(value));
        }

        Value = value;
    }

    /// <summary>Gets Plex Media Server on the user's PC (film ids from the user's files).</summary>
    public static ServiceId Plex { get; } = new("plex");

    /// <summary>Gets TMDB (Full edition only).</summary>
    public static ServiceId Tmdb { get; } = new("tmdb");

    /// <summary>Gets TVmaze.</summary>
    public static ServiceId TvMaze { get; } = new("tvmaze");

    /// <summary>Gets Wikidata.</summary>
    public static ServiceId Wikidata { get; } = new("wikidata");

    /// <summary>Gets IMDb ids (an id namespace — the app calls no IMDb service).</summary>
    public static ServiceId Imdb { get; } = new("imdb");

    /// <summary>Gets TheTVDB ids (an id namespace — the app calls no TheTVDB service).</summary>
    public static ServiceId Tvdb { get; } = new("tvdb");

    /// <summary>Gets the Anthropic API with the user's own key.</summary>
    public static ServiceId AnthropicApi { get; } = new("anthropic-api");

    /// <summary>Gets the user's own Claude Code and plan (Full edition only).</summary>
    public static ServiceId ClaudeCode { get; } = new("claude-code");

    /// <summary>Gets the id.</summary>
    public string Value { get => field ?? string.Empty; }

    /// <inheritdoc />
    public override string ToString() => Value;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
