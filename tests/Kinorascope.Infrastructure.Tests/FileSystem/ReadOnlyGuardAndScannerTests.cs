using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Domain.Catalog;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.FileSystem;

public sealed class ReadOnlyGuardAndScannerTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-fs-{Guid.NewGuid():N}");

    public ReadOnlyGuardAndScannerTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Theory]
    [InlineData(@"D:\Movies DivX\Hazelmere Rise (1979)\metrics.txt")]
    [InlineData(@"d:\movies divx\x.jpg")]
    [InlineData(@"D:\Movies DivX")]
    [InlineData(@"D:\Other\..\Movies DivX\sneaky.txt")]
    [InlineData(@"E:\Series\Show\Season 01\x.nfo")]
    public void Guard_rejects_writes_inside_libraries(string path)
    {
        var guard = CreateGuard();

        Should.Throw<ReadOnlyLibraryViolationException>(() => guard.EnsureWriteAllowed(path));
        guard.IsInsideLibrary(path).ShouldBeTrue();
    }

    [Theory]
    [InlineData(@"F:\KinorascopeData\frames\a.jpg")]
    [InlineData(@"D:\Movies\x.txt")]
    [InlineData(@"D:\Movies DivX2\x.txt")]
    public void Guard_allows_writes_outside_libraries(string path) =>
        Should.NotThrow(() => CreateGuard().EnsureWriteAllowed(path));

    [Theory]
    [InlineData("")]
    [InlineData(@"relative\path.txt")]
    public void Guard_fails_closed_for_non_absolute_paths(string path) =>
        Should.Throw<ReadOnlyLibraryViolationException>(() => CreateGuard().EnsureWriteAllowed(path));

    [Fact]
    public void Guarded_file_system_refuses_to_delete_inside_a_library_even_when_the_file_exists()
    {
        var library = Path.Combine(_temp, "Library");
        Directory.CreateDirectory(library);
        var movie = Path.Combine(library, "movie.avi");
        File.WriteAllText(movie, "not really a movie");
        var guard = new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance);
        guard.SetLibraryRoots([library]);
        var fileSystem = new GuardedFileSystem(guard);

        Should.Throw<ReadOnlyLibraryViolationException>(() => fileSystem.DeleteFileIfExists(movie));
        Should.Throw<ReadOnlyLibraryViolationException>(() => fileSystem.PrepareExternalOutput(Path.Combine(library, "frame.jpg")));
        File.Exists(movie).ShouldBeTrue();
    }

    [Fact]
    public async Task Scanner_lists_files_and_skips_extras_folders()
    {
        var root = Path.Combine(_temp, "Movies");
        Write(root, @"Hazelmere Rise (1979)\Hazelmere Rise (1979).avi");
        Write(root, @"Hazelmere Rise (1979)\Hazelmere Rise (1979) HR.srt");
        Write(root, @"Mistvale (2001)\Mistvale (2001).mkv");
        Write(root, @"Mistvale (2001)\Featurettes\Making Of.mkv");
        Write(root, @"Mistvale (2001)\Featurettes\Trailer.mkv");

        var listing = await new FileSystemMediaScanner(NullLogger<FileSystemMediaScanner>.Instance)
            .ScanAsync(root, ScanOptions.Default, null, TestContext.Current.CancellationToken);

        listing.Files.Select(f => f.RelativePath).OrderBy(p => p).ShouldBe(
            [@"Hazelmere Rise (1979)\Hazelmere Rise (1979) HR.srt", @"Hazelmere Rise (1979)\Hazelmere Rise (1979).avi", @"Mistvale (2001)\Mistvale (2001).mkv"]);
        listing.SkippedFolders.ShouldHaveSingleItem().VideoFileCount.ShouldBe(2);
        listing.Files.ShouldAllBe(f => f.LastWriteUtc.Kind == DateTimeKind.Utc);
    }

    [Fact]
    public async Task Settings_round_trip_and_defaults()
    {
        var layout = new DataFolderLayout(Path.Combine(_temp, "data"));
        var fileSystem = new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance));
        Infrastructure.DependencyInjection.EnsureDataFolder(layout, fileSystem);

        var store = new JsonSettingsStore(layout, fileSystem, NullLogger<JsonSettingsStore>.Instance);
        store.Current.QuotaGuard.FiveHourCeilingPercent.ShouldBe(70);
        store.Current.Claude.Workers.ShouldBe(1);

        var settings = store.Current;
        settings.Claude.DefaultModel = "opus";
        await store.SaveAsync(settings, TestContext.Current.CancellationToken);

        new JsonSettingsStore(layout, fileSystem, NullLogger<JsonSettingsStore>.Instance).Current.Claude.DefaultModel.ShouldBe("opus");
        layout.RequiredFolders.ShouldAllBe(folder => Directory.Exists(folder));
    }

    [Fact]
    public void Settings_validation_accepts_the_defaults_and_rejects_out_of_range_values()
    {
        Should.NotThrow(() => JsonSettingsStore.Validate(new Kinorascope.Application.Settings.AppSettings()));

        var effort = new Kinorascope.Application.Settings.AppSettings();
        effort.Claude.Effort = "extreme";
        Should.Throw<ArgumentException>(() => JsonSettingsStore.Validate(effort));

        var thumbnails = new Kinorascope.Application.Settings.AppSettings();
        thumbnails.Capture.ThumbnailWidth = 10;
        Should.Throw<ArgumentException>(() => JsonSettingsStore.Validate(thumbnails));

        var logLevel = new Kinorascope.Application.Settings.AppSettings();
        logLevel.General.LogLevel = "Verbose";
        Should.Throw<ArgumentException>(() => JsonSettingsStore.Validate(logLevel));

        var theme = new Kinorascope.Application.Settings.AppSettings();
        theme.General.Theme = (Kinorascope.Application.Settings.ThemeChoice)7;
        Should.Throw<ArgumentException>(() => JsonSettingsStore.Validate(theme));
    }

    [Fact]
    public void The_job_runner_lock_is_exclusive_and_released_on_dispose()
    {
        var runnerLock = new JobRunnerLock(new DataFolderLayout(_temp), new GuardedFileSystem(CreateGuard()));
        using (var first = runnerLock.TryAcquire())
        {
            first.ShouldNotBeNull();
            runnerLock.TryAcquire().ShouldBeNull("a second process (or runner) must not get the lock");
        }

        using var again = runnerLock.TryAcquire();
        again.ShouldNotBeNull();
    }

    private static ReadOnlyLibraryGuard CreateGuard()
    {
        var guard = new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance);
        guard.SetLibraryRoots([@"D:\Movies DivX\", @"D:\Movies HD", @"E:\Series\"]);
        return guard;
    }

    private static void Write(string root, string relative)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    [Fact]
    public void Only_an_user_confirmed_extension_change_may_touch_a_library_file()
    {
        // the one write into a library — the same file, the same folder, another video extension.
        var library = Path.Combine(_temp, "Movies DivX");
        var folder = Path.Combine(library, "Quillmere (2021)");
        Directory.CreateDirectory(folder);
        var avi = Path.Combine(folder, "Quillmere (2021).avi");
        File.WriteAllText(avi, "matroska inside");
        File.WriteAllText(Path.Combine(folder, "Quillmere (2021).mp4"), "taken");
        var guard = new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance);
        guard.SetLibraryRoots([library]);
        var fileSystem = new GuardedFileSystem(guard);

        Should.Throw<ReadOnlyLibraryViolationException>(() => fileSystem.ChangeExtension(avi, Path.Combine(folder, "Other (2021).mkv"))); // another name
        Should.Throw<ReadOnlyLibraryViolationException>(() => fileSystem.ChangeExtension(avi, Path.Combine(library, "Quillmere (2021).mkv"))); // another folder
        Should.Throw<ReadOnlyLibraryViolationException>(() => fileSystem.ChangeExtension(avi, Path.Combine(folder, "Quillmere (2021).txt"))); // no video extension
        Should.Throw<ReadOnlyLibraryViolationException>(() => fileSystem.ChangeExtension(avi, Path.Combine(folder, "Quillmere (2021).mp4"))); // taken
        Should.Throw<ReadOnlyLibraryViolationException>(() => fileSystem.ChangeExtension(Path.Combine(folder, "gone.avi"), Path.Combine(folder, "gone.mkv")));
        Should.Throw<ReadOnlyLibraryViolationException>(() => fileSystem.DeleteFileIfExists(avi)); // still no delete
        File.Exists(avi).ShouldBeTrue();

        fileSystem.ChangeExtension(avi, Path.Combine(folder, "Quillmere (2021).mkv"));

        (File.Exists(avi), File.ReadAllText(Path.Combine(folder, "Quillmere (2021).mkv"))).ShouldBe((false, "matroska inside"));
    }
}
