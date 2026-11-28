using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.FileSystem;

/// <summary>
/// Defaults of a new installation against an existing settings file: System.Text.Json sets only the values the file holds, so a stored
/// value survives a changed default. A temp data folder.
/// </summary>
public sealed class SettingsDefaultsTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-settings-{Guid.NewGuid():N}");
    private readonly DataFolderLayout _layout;
    private readonly GuardedFileSystem _fileSystem = new(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance));

    public SettingsDefaultsTests()
    {
        _layout = new DataFolderLayout(_temp);
        Directory.CreateDirectory(_temp);
    }

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public void Film_ids_from_Plex_are_off_for_a_new_installation() => Load().Current.Metadata.UsePlexIds.ShouldBeFalse();

    [Fact]
    public void A_settings_file_that_has_Plex_on_keeps_it_on()
    {
        File.WriteAllText(_layout.SettingsPath, """{ "metadata": { "language": "en-US", "usePlexIds": true } }""");

        Load().Current.Metadata.UsePlexIds.ShouldBeTrue();
    }

    [Fact]
    public void A_settings_file_without_the_Plex_value_takes_the_new_default()
    {
        File.WriteAllText(_layout.SettingsPath, """{ "metadata": { "language": "de-DE" } }""");

        var settings = Load().Current;

        settings.Metadata.Language.ShouldBe("de-DE");
        settings.Metadata.UsePlexIds.ShouldBeFalse();
    }

    [Fact]
    public async Task A_saved_file_stores_the_Plex_choice_either_way()
    {
        var store = Load();
        var settings = store.Current;
        settings.Metadata.UsePlexIds = true;
        await store.SaveAsync(settings, TestContext.Current.CancellationToken);

        (await File.ReadAllTextAsync(_layout.SettingsPath, TestContext.Current.CancellationToken)).ShouldContain("\"usePlexIds\": true");
        Load().Current.Metadata.UsePlexIds.ShouldBeTrue();
    }

    private JsonSettingsStore Load() => new(_layout, _fileSystem, NullLogger<JsonSettingsStore>.Instance);
}
