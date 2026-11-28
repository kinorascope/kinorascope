using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Collection;

namespace Kinorascope.Infrastructure.Persistence.MediaServers;

/// <summary>
/// Reads the films of the user's Plex Media Server from its library database on this PC: every film file
/// (<c>media_parts.file</c>) with the external ids Plex matched (<c>tags.tag_type = 314</c>: <c>tmdb://…</c>, <c>imdb://tt…</c>; the
/// legacy agents' <c>guid</c>). The database belongs to Plex: it is opened <b>read-only</b> (<c>Mode=ReadOnly</c>,
/// <c>query_only</c>) and never written. The folder comes from the registry value <c>LocalAppDataPath</c> (the user's is
/// <c>D:\PlexData\</c>), else <c>%LOCALAPPDATA%\Plex Media Server</c>, or the user's path in Settings.
/// </summary>
/// <param name="settings">Settings (<see cref="MetadataSettings.UsePlexIds"/>, <see cref="MetadataSettings.PlexDatabasePath"/>).</param>
/// <param name="logger">Logger.</param>
public sealed partial class PlexLibraryReader(ISettingsStore settings, ILogger<PlexLibraryReader> logger) : IMediaServerLibrary
{
    /// <summary>File name of Plex's library database.</summary>
    public const string DatabaseFileName = "com.plexapp.plugins.library.db";

    private const string RegistryKey = @"Software\Plex, Inc.\Plex Media Server";
    private const string DatabaseFolder = @"Plex Media Server\Plug-in Support\Databases";

    private const string FilmsQuery = """
        SELECT mp.file, mi.title, mi.year, mi.guid,
               (SELECT group_concat(t.tag, ' ') FROM taggings tg JOIN tags t ON t.id = tg.tag_id
                 WHERE tg.metadata_item_id = mi.id AND t.tag_type = 314) AS ids
        FROM metadata_items mi
        JOIN media_items m ON m.metadata_item_id = mi.id
        JOIN media_parts mp ON mp.media_item_id = m.id
        WHERE mi.metadata_type = 1 AND mi.deleted_at IS NULL AND m.deleted_at IS NULL AND mp.deleted_at IS NULL AND mp.file IS NOT NULL
        """;

    /// <inheritdoc />
    public string Name => "Plex";

    /// <inheritdoc />
    public Task<MediaServerRead> ReadFilmsAsync(CancellationToken cancellationToken)
    {
        var metadata = settings.Current.Metadata;
        return metadata.UsePlexIds
            ? ReadFilmsAsync(metadata.PlexDatabasePath, cancellationToken)
            : Task.FromResult(new MediaServerRead(MediaServerReadStatus.Off, null, []));
    }

    /// <inheritdoc />
    public async Task<MediaServerRead> ReadFilmsAsync(string? databasePath, CancellationToken cancellationToken)
    {
        var path = Locate(databasePath, FromRegistry(), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        if (path is null || !File.Exists(path))
        {
            return new MediaServerRead(MediaServerReadStatus.NotFound, path, []);
        }

        try
        {
            var films = await Task.Run(() => Read(path, cancellationToken), cancellationToken).ConfigureAwait(false);
            return new MediaServerRead(MediaServerReadStatus.Read, path, films);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning("Plex database {Path} could not be read: {Message}", path, ex.Message);
            return new MediaServerRead(MediaServerReadStatus.Failed, path, [], ex.Message);
        }
    }

    /// <summary>
    /// Returns where Plex's library database is: the user's path (the file, or a folder holding it or Plex's data folder), else the
    /// registry's data folder, else the default one under <c>%LOCALAPPDATA%</c>.
    /// </summary>
    /// <param name="configured">The user's path, or <see langword="null"/>.</param>
    /// <param name="registryFolder">Plex's <c>LocalAppDataPath</c>, or <see langword="null"/>.</param>
    /// <param name="localAppData">The user's local application data folder.</param>
    /// <returns>The database path (it may not exist), or <see langword="null"/>.</returns>
    public static string? Locate(string? configured, string? registryFolder, string? localAppData)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var path = configured.Trim().Trim('"');
            if (path.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }

            var inFolder = Path.Combine(path, DatabaseFileName);
            return File.Exists(inFolder) ? inFolder : Path.Combine(path, DatabaseFolder, DatabaseFileName);
        }

        foreach (var folder in new[] { registryFolder, localAppData })
        {
            if (!string.IsNullOrWhiteSpace(folder) && Path.Combine(folder, DatabaseFolder, DatabaseFileName) is var candidate && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Reads the film files and their ids from a Plex library database (read-only).</summary>
    /// <param name="databasePath">The database.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The film files.</returns>
    public static IReadOnlyList<MediaServerFilm> Read(string databasePath, CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA query_only = 1";
            pragma.ExecuteNonQuery();
        }

        using var command = connection.CreateCommand();
        command.CommandText = FilmsQuery;
        using var reader = command.ExecuteReader();
        var films = new List<MediaServerFilm>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ids = $"{(reader.IsDBNull(4) ? null : reader.GetString(4))} {(reader.IsDBNull(3) ? null : reader.GetString(3))}";
            var tmdb = TmdbId().Match(ids);
            var imdb = ImdbId().Match(ids);
            films.Add(new MediaServerFilm(
                reader.GetString(0),
                tmdb.Success ? int.Parse(tmdb.Groups["id"].Value, CultureInfo.InvariantCulture) : null,
                imdb.Success ? imdb.Groups["id"].Value : null,
                reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2)));
        }

        return films;
    }

    private static string? FromRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var key = Registry.CurrentUser.OpenSubKey(RegistryKey);
        return key?.GetValue("LocalAppDataPath") as string;
    }

    // tmdb://8329 (new agents) or com.plexapp.agents.themoviedb://603?lang=en (legacy).
    [GeneratedRegex(@"(?:^|[\s.])(?:tmdb|themoviedb)://(?<id>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex TmdbId();

    // imdb://tt1234567 (new agents) or com.plexapp.agents.imdb://tt7654321?lang=en (legacy).
    [GeneratedRegex(@"(?:^|[\s.])imdb://(?<id>tt\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex ImdbId();
}
