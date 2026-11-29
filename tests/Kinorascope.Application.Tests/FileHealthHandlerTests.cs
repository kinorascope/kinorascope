using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Health;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Health;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>The file health check and its actions on fakes.</summary>
public sealed class FileHealthHandlerTests
{
    private static readonly DateTime Now = new(2026, 10, 19, 21, 0, 0, DateTimeKind.Utc);
    private readonly FakeClock _clock = new() { UtcNow = Now };
    private readonly HealthFiles _files = new();
    private readonly HealthRecords _records = new();
    private readonly Checker _checker = new();
    private readonly Films _films = new();
    private readonly Shows _shows = new();
    private readonly LibraryId _series = LibraryId.New();
    private readonly LibraryId _movies = LibraryId.New();

    public FileHealthHandlerTests()
    {
        _files.Files.AddRange(
        [
            File(_movies, MediaItemKind.Movie, "Wolvenmoor", 2008, @"D:\Movies DivX\Wolvenmoor (2008)\Wolvenmoor (2008).avi"),
            File(_movies, MediaItemKind.Movie, "Brightwater High", 2008, @"D:\Movies DivX\Brightwater High (2008)\Brightwater High (2008).avi"),
            File(_series, MediaItemKind.Episode, "Lantern Hour", 1959, @"E:\Series\Lantern Hour (1959)\Season 01\S1E36 - A Clock Of His Own.avi", 1, 36),
        ]);
        var wolvenmoor = TrackedFilm.Track("Wolvenmoor", 2008, Now);
        wolvenmoor.ApplyServerMatch(731008, "Wolvenmoor", "tmdb:731008", Now);
        wolvenmoor.ApplyDetails(new FilmReference(731008, "Wolvenmoor", new DateOnly(2008, 6, 19), null, null, 110), Now);
        _films.Records.Add(wolvenmoor);
        var show = TrackedShow.Track(_series, "Lantern Hour", 1959, Now);
        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(46357, "The Lantern Hour", 1959, 1), []), Now);
        show.ApplyReference(new ShowReference(46357, "The Lantern Hour", null, ShowStatus.Ended, null, null, null,
            [new ReferenceEpisode(1, 36, null, 26, "A Clock of His Own")]), Now);
        _shows.Records.Add(show);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HealthFile File(LibraryId library, MediaItemKind kind, string title, int year, string path, int? season = null, int? episode = null) =>
        new(MediaFileId.New(), MediaItemId.New(), library, kind == MediaItemKind.Movie ? "Movies DivX" : "Series", kind, $"{title} ({year})", title, year, season, episode, null,
            path, Path.GetFileName(path), 700_000_000, Now.AddYears(-3), "mpeg4");

    private HealthFile Part(MediaItemId item, string path, int part) =>
        new(MediaFileId.New(), item, _movies, "Movies DivX", MediaItemKind.Movie, "Tarn (2001)", "Tarn", 2001, null, null, null,
            path, Path.GetFileName(path), 700_000_000, Now.AddYears(-3), "mpeg4", part, 2);

    private CheckFileHealthHandler Check() =>
        new(_files, _records, _checker, _films, _shows, TestServices.Registry(), new NoLimit(), _records, _clock, NullLogger<CheckFileHealthHandler>.Instance);

    [Fact]
    public async Task The_check_measures_the_due_files_with_tmdb_s_runtimes_and_keeps_each_result()
    {
        _checker.Results[@"D:\Movies DivX\Brightwater High (2008)\Brightwater High (2008).avi"] = Healthy() with { Zeros = new ZeroScan(68, 46, 0.015, false) };
        _checker.Failures.Add(@"E:\Series\Lantern Hour (1959)\Season 01\S1E36 - A Clock Of His Own.avi");

        var report = await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct);

        (report.Files, report.Checked, report.Problems, report.Failed).ShouldBe((3, 3, 1, 1));
        _checker.Requests.Single(r => r.Path.Contains("Wolvenmoor", StringComparison.Ordinal)).ExpectedMinutes.ShouldBe(110);
        var episode = _checker.Requests.Single(r => r.Path.Contains("Lantern", StringComparison.Ordinal));
        (episode.ExpectedMinutes, episode.IsEpisode).ShouldBe(((double?)26, true));
        _records.Records.Count.ShouldBe(3);

        // A second check: only the failed file again; Check all: everything.
        _checker.Failures.Clear();
        _checker.Requests.Clear();
        (await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct)).Checked.ShouldBe(1);
        (await Check().HandleAsync(new CheckFileHealthCommand(CheckAll: true), null, Ct)).Checked.ShouldBe(3);

        // An error nobody expected in one file is that file's failure; the others are checked (an episode whose FFprobe report ended unfinished).
        _checker.Unexpected.Add(@"D:\Movies DivX\Wolvenmoor (2008)\Wolvenmoor (2008).avi");
        var odd = await Check().HandleAsync(new CheckFileHealthCommand(CheckAll: true), null, Ct);
        (odd.Checked, odd.Failed).ShouldBe((3, 1));
        _records.Records.Single(r => r.FileId == _files.Files[0].FileId).LastError.ShouldNotBeNull();
        _checker.Unexpected.Clear();
        (await Check().HandleAsync(new CheckFileHealthCommand(CheckAll: true), null, Ct)).Failed.ShouldBe(0);

        var overview = await new GetFileHealthHandler(_files, _records).HandleAsync(Ct);
        overview.Rows[0].File.Title.ShouldBe("Brightwater High"); // problems first
        overview.Summary.ShouldBe(new HealthSummary(3, 3, 1, 0, 0, 0, 0));
    }

    [Fact]
    public async Task A_cancelled_check_keeps_what_it_checked_and_an_ignore_is_the_user_s()
    {
        using var cancel = new CancellationTokenSource();
        _checker.AfterCheck = () => cancel.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => Check().HandleAsync(new CheckFileHealthCommand(), null, cancel.Token));
        _records.Records.Count.ShouldBeGreaterThanOrEqualTo(1);

        _checker.AfterCheck = null;
        _checker.Results[@"D:\Movies DivX\Wolvenmoor (2008)\Wolvenmoor (2008).avi"] = Healthy() with { AudioChannels = 1 };
        await Check().HandleAsync(new CheckFileHealthCommand(CheckAll: true), null, Ct);
        var wolvenmoor = _files.Files[0].FileId;
        var ignore = new SetHealthIgnoreHandler(_records, _records, NullLogger<SetHealthIgnoreHandler>.Instance);
        (await ignore.HandleAsync(new SetHealthIgnoreCommand(wolvenmoor, HealthFindingKind.MonoOnly, true), Ct)).IsSuccess.ShouldBeTrue();
        _records.Records.Single(r => r.FileId == wolvenmoor).Verdict.ShouldBeNull();
        (await ignore.HandleAsync(new SetHealthIgnoreCommand(MediaFileId.New(), HealthFindingKind.MonoOnly, true), Ct)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task A_film_in_parts_is_checked_whole_with_its_length_on_the_last_part_and_one_changed_part_checks_all()
    {
        // A real run: every CD part was "half the film" against TMDB.
        var item = MediaItemId.New();
        var cd1 = Part(item, @"D:\Movies DivX\Tarn (2001)\Tarn (2001) CD1.avi", 1);
        var cd2 = Part(item, @"D:\Movies DivX\Tarn (2001)\Tarn (2001) CD2.avi", 2);
        _files.Files.Clear();
        _files.Files.AddRange([cd2, cd1]);
        var tarn = TrackedFilm.Track("Tarn", 2001, Now);
        tarn.ApplyServerMatch(738489, "Tarn", "tmdb:738489", Now);
        tarn.ApplyDetails(new FilmReference(738489, "Tarn", new DateOnly(2001, 12, 25), null, null, 157), Now);
        _films.Records.Add(tarn);
        _checker.Results[cd1.Path] = Healthy() with { Ends = new StreamEnds(82.6 * 60, 82.6 * 60, 82.6 * 60) };
        _checker.Results[cd2.Path] = Healthy() with { Ends = new StreamEnds(74.1 * 60, 74.1 * 60, 74.1 * 60) };

        var report = await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct);

        (report.Checked, report.Warnings).ShouldBe((2, 0));
        _checker.Requests.Select(r => r.Path).ShouldBe([cd1.Path, cd2.Path]); // in part order, one after another
        _checker.Requests.ShouldAllBe(r => r.ExpectedMinutes == null); // a part has no length of its own

        // CD2 is replaced by a cut copy: only it changed, both parts are checked again; the film's length is on its last part.
        _checker.Results[cd2.Path] = Healthy() with { Ends = new StreamEnds(37.4 * 60, 37.4 * 60, 37.4 * 60) };
        _files.Files[0] = cd2 with { SizeBytes = 350_000_000 };
        _checker.Requests.Clear();

        (await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct)).Checked.ShouldBe(2);

        _checker.Requests.Count.ShouldBe(2);
        _records.Records.Single(r => r.FileId == cd1.FileId).Findings.ShouldBeEmpty();
        var length = _records.Records.Single(r => r.FileId == cd2.FileId).Findings.Single();
        (length.Kind, length.Value, length.Expected, length.Detail).ShouldBe((HealthFindingKind.LengthDiffers, (double?)120, (double?)157, "2"));

        // A check of one part from the page is a check of the film.
        _checker.Requests.Clear();
        (await Check().HandleAsync(new CheckFileHealthCommand(Files: [cd1.FileId]), null, Ct)).Checked.ShouldBe(2);
        cd2.ProgressTitle.ShouldBe("Tarn (2001) 2/2");

        // A part judged alone by the first version (its length against the whole film) is checked again once; then nothing is due.
        _records.Records.Single(r => r.FileId == cd1.FileId).Record([new HealthFinding(HealthFindingKind.LengthDiffers, HealthSeverity.Warning, Value: 82.6, Expected: 157)],
            cd1.SizeBytes, cd1.LastWriteUtc, HealthCheckLevel.Quick, Now);
        (await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct)).Checked.ShouldBe(2);
        _records.Records.Single(r => r.FileId == cd1.FileId).Findings.ShouldBeEmpty();
        (await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct)).Checked.ShouldBe(0);
    }

    [Fact]
    public async Task Damage_told_by_a_message_now_known_harmless_is_checked_again_once()
    {
        await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct);
        var episode = _files.Files.Single(file => file.Path.Contains("Lantern", StringComparison.Ordinal));
        _records.Records.Single(r => r.FileId == episode.FileId).Record(
            [new HealthFinding(HealthFindingKind.DecodeErrors, HealthSeverity.Problem, 300, Value: 2, Expected: 6, Detail: "[hevc] Error constructing the frame RPS.")],
            episode.SizeBytes, episode.LastWriteUtc, HealthCheckLevel.Quick, Now);

        (await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct)).Checked.ShouldBe(1);
        _records.Records.Single(r => r.FileId == episode.FileId).Findings.ShouldBeEmpty();
        (await Check().HandleAsync(new CheckFileHealthCommand(), null, Ct)).Checked.ShouldBe(0);
    }

    [Fact]
    public async Task After_a_sync_only_the_new_and_replaced_titles_are_checked()
    {
        // the sync checks its new and replaced titles; the files never checked otherwise wait for Check files.
        var wolvenmoor = _files.Files[0];
        var report = await Check().HandleAsync(new CheckFileHealthCommand(Items: [wolvenmoor.ItemId]), null, Ct);

        report.Checked.ShouldBe(1);
        _checker.Requests.Single().Path.ShouldBe(wolvenmoor.Path);

        // Checked already: asked again, checked again (a replaced film keeps its item).
        (await Check().HandleAsync(new CheckFileHealthCommand(Items: [wolvenmoor.ItemId]), null, Ct)).Checked.ShouldBe(1);
    }

    [Fact]
    public void The_new_name_of_a_wrong_extension_comes_from_the_finding()
    {
        var record = FileHealthRecord.Start(MediaFileId.New(), MediaItemId.New());
        ChangeExtensionHandler.NewPath(record, @"F:\X\Juniper Hollow (2021).avi").ShouldBeNull();
        record.Record([new HealthFinding(HealthFindingKind.WrongExtension, HealthSeverity.Note, Detail: "mkv")], 1, Now, HealthCheckLevel.Quick, Now);
        ChangeExtensionHandler.NewPath(record, @"F:\X\Juniper Hollow (2021).avi").ShouldBe(@"F:\X\Juniper Hollow (2021).mkv");
        record.SetIgnored(HealthFindingKind.WrongExtension, true);
        ChangeExtensionHandler.NewPath(record, @"F:\X\Juniper Hollow (2021).avi").ShouldBeNull();
    }

    private static HealthMeasurement Healthy() =>
        new("avi", new ContainerFacts(ContainerKind.Avi, true), new ZeroScan(68, 0, null, false), new StreamEnds(6000, 6000, 6000),
            [.. Enumerable.Range(0, 6).Select(i => new DecodeWindow(i * 1000, 0, null, -25, -20))], true, 2);

    private sealed class HealthFiles : IHealthFileReadModel
    {
        public List<HealthFile> Files { get; } = [];

        public Task<IReadOnlyList<HealthFile>> GetFilesAsync(CancellationToken cancellationToken, MediaItemId? item = null) =>
            Task.FromResult<IReadOnlyList<HealthFile>>([.. Files.Where(file => item is null || file.ItemId == item)]);
    }

    private sealed class HealthRecords : IFileHealthRepository, IUnitOfWork
    {
        public List<FileHealthRecord> Records { get; } = [];

        public Task<IReadOnlyList<FileHealthRecord>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FileHealthRecord>>([.. Records]);

        public void Add(FileHealthRecord record) => Records.Add(record);

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => Task.FromResult(0);

        public void ClearTracking()
        {
        }
    }

    private sealed class Checker : IFileHealthChecker
    {
        public Dictionary<string, HealthMeasurement> Results { get; } = [];

        public HashSet<string> Failures { get; } = [];

        public HashSet<string> Unexpected { get; } = [];

        public List<HealthCheckRequest> Requests { get; } = [];

        public Action? AfterCheck { get; set; }

        public Task<HealthMeasurement> CheckAsync(HealthCheckRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (Requests)
            {
                Requests.Add(request);
            }

            AfterCheck?.Invoke();
            if (Failures.Contains(request.Path))
            {
                throw new IOException("The device is not ready.");
            }

            if (Unexpected.Contains(request.Path))
            {
                throw new FormatException("Expected depth to be zero at the end of the JSON payload.");
            }

            // A given result keeps its own length; otherwise the file is as long as TMDB says.
            var result = Results.TryGetValue(request.Path, out var given) ? given : Healthy() with { Ends = new StreamEnds((request.ExpectedMinutes ?? 100) * 60, null, null) };
            return Task.FromResult(result with { ExpectedMinutes = request.ExpectedMinutes, IsEpisode = request.IsEpisode });
        }
    }

    private sealed class Films : ITrackedFilmRepository
    {
        public List<TrackedFilm> Records { get; } = [];

        public Task<IReadOnlyList<TrackedFilm>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TrackedFilm>>([.. Records]);

        public void Add(TrackedFilm film) => Records.Add(film);
    }

    private sealed class Shows : ITrackedShowRepository
    {
        public List<TrackedShow> Records { get; } = [];

        public Task<IReadOnlyList<TrackedShow>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TrackedShow>>([.. Records]);

        public void Add(TrackedShow show) => Records.Add(show);
    }

    private sealed class NoLimit : IDiskConcurrencyLimiter
    {
        public Task<IDisposable> AcquireAsync(string path, CancellationToken cancellationToken) => Task.FromResult<IDisposable>(new Lease());

        private sealed class Lease : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
