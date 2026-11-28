using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Duplicates: the open and kept groups, <i>Keep all copies</i> / <i>Show again</i>, the CSV export.</summary>
public sealed class DuplicateHandlerTests
{
    private readonly FakeStore _store = new();
    private readonly FakeClock _clock = new();
    private readonly FakeIgnores _ignores = new();
    private readonly FakeCatalog _catalog;

    public DuplicateHandlerTests()
    {
        _catalog = new FakeCatalog(_store);
        _catalog.Duplicates.AddRange(
        [
            Film("Movies DivX", "Dusty Ledgers", 2005, 3.6, 430_000_000, "mpeg4"),
            Film("Movies HD", "Dusty Ledgers", 2005, 6.5, 5_980_000_000, "h264"),
            Film("Movies HD", "Halden Vor - Live in Lisbon", 2017, 8.0, 83_000_000_000, "hevc", "4k"),
            Film("Movies HD", "Halden Vor - Live in Lisbon", 2017, 8.0, 6_450_000_000, "hevc"),
            Film("Movies HD", "Hollowmere", 1995, 8.4, 9_000_000_000, "h264"),
        ]);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DuplicateCandidate Film(string library, string title, int year, double score, long bytes, string codec, string? edition = null) =>
        new(MediaItemId.New(), library, MediaItemKind.Movie, title, year, edition, null, null, null, $@"F:\{library}\{title} ({year})", [$"{title} ({year}).mkv"],
            bytes, 1920, 1080, "1080p", codec, QualityScore.From(score), null, null);

    [Fact]
    public async Task A_kept_group_is_hidden_until_its_copies_change_and_shows_again_on_request()
    {
        var get = new GetDuplicatesHandler(_catalog, _ignores);
        var keep = new KeepDuplicateGroupHandler(_catalog, _ignores, _store, _clock, NullLogger<KeepDuplicateGroupHandler>.Instance);

        var view = await get.HandleAsync(Ct);
        view.Groups.Select(group => group.Key).ShouldBe(["film|dusty ledgers|2005", "film|halden vor live in lisbon|2017"]);
        view.FreeableBytes.ShouldBe(430_000_000);
        view.Kept.ShouldBeEmpty();

        // Two versions of the concert on purpose: Keep all copies.
        (await keep.HandleAsync(new KeepDuplicateGroupCommand("film|halden vor live in lisbon|2017", Keep: true), Ct)).ShouldBeTrue();
        _store.SaveCount.ShouldBe(1);
        view = await get.HandleAsync(Ct);
        view.Groups.ShouldHaveSingleItem().Key.ShouldBe("film|dusty ledgers|2005");
        view.Kept.ShouldHaveSingleItem().Key.ShouldBe("film|halden vor live in lisbon|2017");

        // A third copy appears: the group is open again.
        _catalog.Duplicates.Add(Film("Movies DivX", "Halden Vor - Live in Lisbon", 2017, 5.0, 1_400_000_000, "mpeg4"));
        view = await get.HandleAsync(Ct);
        view.Groups.Count.ShouldBe(2);
        view.Kept.ShouldBeEmpty();

        // Show again removes what was stored; a group that does not exist changes nothing.
        (await keep.HandleAsync(new KeepDuplicateGroupCommand("film|halden vor live in lisbon|2017", Keep: false), Ct)).ShouldBeTrue();
        _ignores.Records.ShouldBeEmpty();
        (await keep.HandleAsync(new KeepDuplicateGroupCommand("film|nothing|1999", Keep: true), Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task The_csv_lists_every_copy_with_its_group_and_role()
    {
        var writer = new DatasetExportTests.MemoryExportWriter();
        var export = new ExportDuplicatesHandler(new GetDuplicatesHandler(_catalog, _ignores), writer, _clock, NullLogger<ExportDuplicatesHandler>.Instance);

        var result = await export.HandleAsync(Ct);

        result.Rows.ShouldBe(4);
        var lines = writer.Lines(ExportDuplicatesHandler.FileName);
        lines[0].TrimStart('\uFEFF').ShouldStartWith("group,match,kept_by_user,role,library");
        lines.ShouldContain(line => line.StartsWith("film|dusty ledgers|2005,SameFilm,false,Keep,Movies HD,", StringComparison.Ordinal));
        lines.ShouldContain(line => line.StartsWith("film|dusty ledgers|2005,SameFilm,false,CouldGo,Movies DivX,", StringComparison.Ordinal));
        lines.Count(line => line.Contains(",DifferentEditions,false,None,", StringComparison.Ordinal)).ShouldBe(2);
    }

    private sealed class FakeIgnores : IDuplicateIgnoreRepository
    {
        public List<DuplicateIgnore> Records { get; } = [];

        public Task<IReadOnlyList<DuplicateIgnore>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DuplicateIgnore>>([.. Records]);

        public void Add(DuplicateIgnore ignore) => Records.Add(ignore);

        public void Remove(DuplicateIgnore ignore) => Records.Remove(ignore);
    }
}
