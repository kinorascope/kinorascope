using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Collection;
using Kinorascope.Infrastructure.Persistence.MediaServers;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Persistence;

/// <summary>
/// Film ids from Plex's library database: a small database with Plex's tables (the columns the reader uses), in WAL mode and
/// held open by another connection like the running server's — read, never changed.
/// </summary>
public sealed class PlexLibraryReaderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mm-plex-" + Guid.NewGuid().ToString("N"));
    private readonly string _database;
    private readonly SqliteConnection _server;

    public PlexLibraryReaderTests()
    {
        Directory.CreateDirectory(_folder);
        _database = Path.Combine(_folder, PlexLibraryReader.DatabaseFileName);
        _server = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false }.ToString());
        _server.Open();
        Execute("""
            PRAGMA journal_mode = wal;
            CREATE TABLE metadata_items (id INTEGER PRIMARY KEY, metadata_type INTEGER, guid TEXT, title TEXT, year INTEGER, deleted_at INTEGER);
            CREATE TABLE media_items (id INTEGER PRIMARY KEY, metadata_item_id INTEGER, deleted_at INTEGER);
            CREATE TABLE media_parts (id INTEGER PRIMARY KEY, media_item_id INTEGER, file TEXT, deleted_at INTEGER);
            CREATE TABLE tags (id INTEGER PRIMARY KEY, tag TEXT, tag_type INTEGER);
            CREATE TABLE taggings (id INTEGER PRIMARY KEY, metadata_item_id INTEGER, tag_id INTEGER);
            INSERT INTO metadata_items VALUES (1, 1, 'plex://movie/5d776831880197001ec90a17', '[VESK]', 2007, NULL);
            INSERT INTO metadata_items VALUES (2, 1, 'com.plexapp.agents.themoviedb://611?lang=en', 'The Copper Grid', 1999, NULL);
            INSERT INTO metadata_items VALUES (3, 1, 'com.plexapp.agents.imdb://tt0110472?lang=en', 'The Wexford Reprieve', 1994, NULL);
            INSERT INTO metadata_items VALUES (4, 1, 'com.plexapp.agents.none://55d3184c?lang=en', 'Home Video', NULL, NULL);
            INSERT INTO metadata_items VALUES (5, 4, 'plex://episode/1', 'Pilot', 2005, NULL);
            INSERT INTO metadata_items VALUES (6, 1, 'plex://movie/6', 'Gone', 2001, 1700000000);
            INSERT INTO media_items VALUES (1, 1, NULL), (2, 2, NULL), (3, 3, NULL), (4, 4, NULL), (5, 5, NULL), (6, 6, NULL), (7, 1, NULL);
            INSERT INTO media_parts VALUES (1, 1, 'D:\Movies DivX\[Vesk] 1 (2007)\[Vesk] 1 (2007).avi', NULL);
            INSERT INTO media_parts VALUES (2, 2, 'D:\Movies HD\The Copper Grid (1999)\The Copper Grid (1999).mkv', NULL);
            INSERT INTO media_parts VALUES (3, 3, 'D:\Movies DivX\Wexford (1994)\Wexford (1994).avi', NULL);
            INSERT INTO media_parts VALUES (4, 4, 'D:\Movies DivX\Home (2001)\Home (2001).avi', NULL);
            INSERT INTO media_parts VALUES (5, 5, 'E:\Series\Show\S01E01.mkv', NULL);
            INSERT INTO media_parts VALUES (6, 6, 'D:\Movies DivX\Gone (2001)\Gone (2001).avi', NULL);
            INSERT INTO media_parts VALUES (7, 7, 'D:\Movies DivX\[Vesk] 1 (2007)\old.avi', 1700000000);
            INSERT INTO tags VALUES (1, 'imdb://tt1041273', 314), (2, 'tmdb://8356', 314), (3, 'tvdb://3357', 314), (4, 'Horror', 1), (5, 'tmdb://1', 1);
            INSERT INTO taggings VALUES (1, 1, 1), (2, 1, 2), (3, 1, 3), (4, 1, 4), (5, 2, 5);
            """);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _server.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void The_film_files_are_read_with_their_tmdb_and_imdb_ids_and_the_database_is_not_changed()
    {
        var before = Fingerprint();

        var films = PlexLibraryReader.Read(_database, Ct);

        films.OrderBy(film => film.FilePath, StringComparer.Ordinal).ShouldBe(
        [
            new MediaServerFilm(@"D:\Movies DivX\Home (2001)\Home (2001).avi", null, null, "Home Video", null),
            new MediaServerFilm(@"D:\Movies DivX\Wexford (1994)\Wexford (1994).avi", null, "tt0110472", "The Wexford Reprieve", 1994),
            new MediaServerFilm(@"D:\Movies DivX\[Vesk] 1 (2007)\[Vesk] 1 (2007).avi", 8356, "tt1041273", "[VESK]", 2007),
            new MediaServerFilm(@"D:\Movies HD\The Copper Grid (1999)\The Copper Grid (1999).mkv", 611, null, "The Copper Grid", 1999), // a genre tag 'tmdb://1' is no id
        ]);
        Fingerprint().ShouldBe(before);
    }

    [Fact]
    public async Task The_reader_follows_the_settings_and_reports_a_missing_or_unreadable_database()
    {
        var settings = new AppSettings();
        var store = Substitute.For<ISettingsStore>();
        store.Current.Returns(settings);
        var reader = new PlexLibraryReader(store, NullLogger<PlexLibraryReader>.Instance);
        (await reader.ReadFilmsAsync(Ct)).Status.ShouldBe(MediaServerReadStatus.Off, "off for a new installation");

        settings.Metadata.UsePlexIds = true;
        settings.Metadata.PlexDatabasePath = _database;
        var read = await reader.ReadFilmsAsync(Ct);
        (read.Status, read.Location, read.Films.Count, read.WithTmdbId).ShouldBe((MediaServerReadStatus.Read, _database, 4, 2));

        settings.Metadata.PlexDatabasePath = _folder; // the folder holding the file
        (await reader.ReadFilmsAsync(Ct)).Status.ShouldBe(MediaServerReadStatus.Read);

        settings.Metadata.PlexDatabasePath = Path.Combine(_folder, "missing.db");
        (await reader.ReadFilmsAsync(Ct)).Status.ShouldBe(MediaServerReadStatus.NotFound);

        var notPlex = Path.Combine(_folder, "other.db");
        await File.WriteAllTextAsync(notPlex, "not a database", Ct);
        settings.Metadata.PlexDatabasePath = notPlex;
        var failed = await reader.ReadFilmsAsync(Ct);
        (failed.Status, failed.Message).ShouldBe((MediaServerReadStatus.Failed, failed.Message));
        failed.Message.ShouldNotBeNullOrWhiteSpace();

        settings.Metadata.UsePlexIds = false;
        (await reader.ReadFilmsAsync(Ct)).Status.ShouldBe(MediaServerReadStatus.Off);
    }

    [Fact]
    public void The_database_is_found_in_the_user_s_folder_plex_s_registry_folder_or_the_default_one()
    {
        var plexData = Path.Combine(_folder, "PlexData");
        var databases = Path.Combine(plexData, "Plex Media Server", "Plug-in Support", "Databases");
        Directory.CreateDirectory(databases);
        var inData = Path.Combine(databases, PlexLibraryReader.DatabaseFileName);
        File.WriteAllText(inData, string.Empty);

        PlexLibraryReader.Locate(null, plexData, @"C:\nowhere").ShouldBe(inData);
        PlexLibraryReader.Locate(null, @"C:\nowhere", plexData).ShouldBe(inData);
        PlexLibraryReader.Locate(null, null, @"C:\nowhere").ShouldBeNull();
        PlexLibraryReader.Locate(plexData, null, null).ShouldBe(inData);
        PlexLibraryReader.Locate($"\"{_database}\"", null, null).ShouldBe(_database);
    }

    private void Execute(string sql)
    {
        using var command = _server.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private string Fingerprint() =>
        string.Join('|', new[] { _database, _database + "-wal" }.Where(File.Exists).Select(path =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(stream));
        }));
}
