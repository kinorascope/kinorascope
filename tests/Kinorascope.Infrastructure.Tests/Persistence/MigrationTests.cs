using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Kinorascope.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Persistence;

/// <summary>Migrations on a database that holds data from before them (an empty test database hides a data step's failure).</summary>
public sealed class MigrationTests : IAsyncDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"mm-migrate-{Guid.NewGuid():N}.db3");

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_library_on_the_old_built_in_sonnet_follows_the_default_and_another_model_stays_chosen()
    {
        // SQLite rebuilds a table for a changed column at the end of its migration: an update written in the same migration ran on the
        // old table, where model_alias still refused an empty value — every database with a library on sonnet failed to open.
        var ct = TestContext.Current.CancellationToken;
        await using (var db = CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261129025254_UsageProvider", cancellationToken: ct);
            foreach (var (id, model, root) in new[] { ("01A00000-0000-7000-8000-000000000001", "sonnet", @"D:\Movies\"), ("01A00000-0000-7000-8000-000000000002", "opus", @"E:\Series\") })
            {
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO libraries (id, name, root_path, kind, scoring_profile, is_enabled, video_extensions, excluded_folder_names, ai_mode, frames_per_item, " +
                    "model_alias, priority, series_sampling, weight_ai, weight_technical, weight_metrics, weight_provisional_technical, weight_provisional_metrics, created_at_utc) " +
                    "VALUES ({0}, 'Library', {1}, 'Movies', 'StandardDefinition', 1, '[]', '[]', 'AllItems', 5, {2}, 'Normal', 'OnePerEncodeGroup', 0.7, 0.2, 0.1, 0.85, 0.15, '2026-12-01 10:00:00')",
                    [id, root, model], ct);
            }
        }

        await using (var db = CreateContext())
        {
            await db.Database.MigrateAsync(ct);
            var models = await db.Database.SqlQueryRaw<string?>("SELECT model_alias AS Value FROM libraries ORDER BY root_path").ToListAsync(ct);
            models.ShouldBe([null, "opus"], "sonnet follows the default now, opus was chosen and stays");
        }
    }

    private KinorascopeDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<KinorascopeDbContext>()
            .UseSqlite(global::Kinorascope.Infrastructure.Persistence.DependencyInjection.BuildConnectionString(_databasePath))
            .UseSnakeCaseNamingConvention()
            .Options);
}
