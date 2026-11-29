using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Series completeness handlers over in-memory fakes.</summary>
public sealed class CollectionHandlerTests
{
    private static readonly LibraryId Series = LibraryId.New();
    private readonly FakeClock _clock = new() { UtcNow = new DateTime(2026, 10, 6, 12, 0, 0, DateTimeKind.Utc) };
    private readonly FakeSeriesSource _source = new();
    private readonly FakeOwnedEpisodes _owned = new();
    private readonly FakeTrackedShows _shows = new();
    private readonly TmdbCheckGate _gate = new();
    private readonly FakeSettings _settings = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ShowKey Key(string title, int year) => new(Series, title, year);

    private static List<OwnedEpisode> Episodes(int season, params int[] numbers) => [.. numbers.Select(n => new OwnedEpisode(season, n, n, 2700))];

    private static ShowReference Reference(int id, string name, ShowStatus status, int seasons, int episodes, NextEpisodeInfo? next = null) =>
        new(id, name, $"tt{id:0000000}", status, new DateOnly(2020, 1, 1), null, next,
            [.. Enumerable.Range(1, seasons).SelectMany(s => Enumerable.Range(1, episodes).Select(e => new ReferenceEpisode(s, e, new DateOnly(2020 + s, 1, e), 45, $"E{e}")))]);

    private MetadataSources Sources() => TestServices.Sources(_source, settings: _settings);

    private MetadataSources Sources(FakeSeriesSource tvmaze) =>
        new([_source, tvmaze], [], TestServices.Registry(_settings));

    private CheckSeriesHandler Check(FakeSeriesSource tvmaze) => new(Sources(tvmaze), _owned, _shows, _shows, _clock, _gate, NullLogger<CheckSeriesHandler>.Instance);

    private GetSeriesCompletenessHandler Overview(FakeSeriesSource tvmaze) => new(_owned, _shows, Sources(tvmaze), _clock);

    private CheckSeriesHandler Check() => new(Sources(), _owned, _shows, _shows, _clock, _gate, NullLogger<CheckSeriesHandler>.Instance);

    private GetSeriesCompletenessHandler Overview() => new(_owned, _shows, Sources(), _clock);

    [Fact]
    public async Task First_check_matches_clear_shows_downloads_them_and_leaves_ambiguous_ones_to_the_user()
    {
        _owned.Add(Key("Vael", 2022), Episodes(1, 1, 2, 3));
        _owned.Add(Key("QSF Starlane Frontier", 2009), Episodes(1, 1, 2));
        _source.Hits["Vael"] = [new ShowSearchHit(1, "VAEL", null, new DateOnly(2022, 2, 20))];
        _source.Hits["QSF Starlane Frontier"] =
            [new ShowSearchHit(10, "QSF Starlane Frontier Logs", null, new DateOnly(2009, 10, 22)), new ShowSearchHit(11, "Starlane Frontier", null, new DateOnly(2009, 10, 2))];
        _source.Shows[1] = Reference(1, "VAEL", ShowStatus.Running, 3, 3, new NextEpisodeInfo(4, 1, new DateOnly(2027, 4, 1), null));

        var result = await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Checked.ShouldBe(2);
        result.Value.Updated.ShouldBe(1);
        result.Value.NeedsConfirmation.ShouldBe(1);
        _source.ShowCalls.ShouldBe([1], "the ambiguous show is not downloaded");

        var overview = await Overview().HandleAsync(Ct);
        var vael = overview.Shows.Single(s => s.Key.ShowTitle == "Vael");
        vael.Gaps.NewSeasons.Select(s => s.Season).ShouldBe([2, 3]);
        vael.Next!.Season.ShouldBe(4);
        overview.Summary.NeedsConfirmation.ShouldBe(1);
        overview.Summary.WithNewSeasons.ShouldBe(1);
        overview.Shows.Single(s => s.Key.ShowTitle.StartsWith("QSF", StringComparison.Ordinal)).Candidates.Count.ShouldBe(2);
    }

    [Fact]
    public async Task With_the_series_services_turned_off_nothing_is_called_and_the_data_comes_back_when_they_are_on_again()
    {
        _owned.Add(Key("Quillon", 2002), Episodes(1, 1, 2, 4));
        _source.Hits["Quillon"] = [new ShowSearchHit(5, "Quillon", null, new DateOnly(2002, 7, 12))];
        _source.Shows[5] = Reference(5, "Quillon", ShowStatus.Ended, 1, 4);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);
        _source.ShowCalls.Clear();
        _source.SearchCalls = 0;

        _settings.Current.Services.Off.AddRange(["tmdb", "tvmaze"]);
        (await Check().HandleAsync(new CheckSeriesCommand(CheckAll: true), null, Ct)).Error!.Code.ShouldBe(MetadataSources.NoServiceCode);
        _source.ShowCalls.ShouldBeEmpty();
        _source.SearchCalls.ShouldBe(0);
        (await Overview().HandleAsync(Ct)).SourceConfigured.ShouldBeFalse("the page says the services are off");
        _shows.Items.Single().LinkAt(ServiceId.Tmdb)!.Episodes.Count.ShouldBe(4, "a service turned off keeps what it found");

        _settings.Current.Services.Off.Clear();
        (await Overview().HandleAsync(Ct)).Shows.Single().Gaps.MissingEpisodes.Select(e => e.Code).ShouldBe(["S01E03"]);
    }

    [Fact]
    public async Task A_show_tmdb_does_not_find_is_answered_by_tvmaze_found_by_its_imdb_id()
    {
        var tvmaze = new FakeSeriesSource { Service = ServiceId.TvMaze, SplitsTwoPartEpisodes = true };
        _owned.Add(Key("Quillon", 2002), Episodes(1, 1, 2, 4));
        _owned.Add(Key("Vael", 2022), Episodes(1, 1));
        _source.Hits["Vael"] = [new ShowSearchHit(1, "VAEL", null, new DateOnly(2022, 2, 20))];
        _source.Shows[1] = Reference(1, "VAEL", ShowStatus.Running, 1, 1);
        tvmaze.ImdbHits["tt0000042"] = new ShowSearchHit(77, "Quillon", null, new DateOnly(2002, 7, 12));
        tvmaze.Shows[77] = Reference(77, "Quillon", ShowStatus.Ended, 1, 4);
        var show = TrackedShow.Track(Key("Quillon", 2002).LibraryId, "Quillon", 2002, _clock.UtcNow);
        show.SetOwnerImdbId("tt0000042", _clock.UtcNow);
        _shows.Add(show);

        var report = (await Check(tvmaze).HandleAsync(new CheckSeriesCommand(), null, Ct)).Value;

        report.Updated.ShouldBe(2);
        tvmaze.SearchCalls.ShouldBe(0, "found by the IMDb id, no title search");
        tvmaze.ShowCalls.ShouldBe([77], "TVmaze is not asked for the show TMDB has");
        var quillon = _shows.Items.Single(s => s.ShowTitle == "Quillon");
        quillon.LinkAt(ServiceId.Tmdb)!.State.ShouldBe(ShowMatchState.NotFound);
        quillon.LinkAt(ServiceId.TvMaze)!.Source.ShouldBe(LinkSource.Crosswalk);
        var row = (await Overview(tvmaze).HandleAsync(Ct)).Shows.Single(s => s.Key.ShowTitle == "Quillon");
        row.Source.ShouldBe(ServiceId.TvMaze);
        row.Gaps.MissingEpisodes.Select(e => e.Code).ShouldBe(["S01E03"]);
        row.ReferencePage!.ToString().ShouldContain("tvmaze");
    }

    [Fact]
    public async Task Without_a_tmdb_key_tvmaze_answers_and_tmdb_turned_off_is_not_asked()
    {
        var tvmaze = new FakeSeriesSource { Service = ServiceId.TvMaze };
        _owned.Add(Key("Vael", 2022), Episodes(1, 1));
        tvmaze.Hits["Vael"] = [new ShowSearchHit(5, "VAEL", null, new DateOnly(2022, 2, 20))];
        tvmaze.Shows[5] = Reference(5, "VAEL", ShowStatus.Running, 1, 2);
        _source.Configured = false;

        (await Check(tvmaze).HandleAsync(new CheckSeriesCommand(), null, Ct)).IsSuccess.ShouldBeTrue();
        _source.SearchCalls.ShouldBe(0);
        tvmaze.ShowCalls.ShouldBe([5]);

        _source.Configured = true;
        _settings.Current.Services.Off.Add("tmdb");
        (await Check(tvmaze).HandleAsync(new CheckSeriesCommand(CheckAll: true), null, Ct)).IsSuccess.ShouldBeTrue();
        _source.SearchCalls.ShouldBe(0, "a service turned off is never called");
    }

    [Fact]
    public async Task A_double_length_file_covers_the_two_numbers_tvmaze_gives_a_two_part_episode()
    {
        var tvmaze = new FakeSeriesSource { Service = ServiceId.TvMaze, SplitsTwoPartEpisodes = true };
        _settings.Current.Services.Off.Add("tmdb");
        // The user's files: S01E01 of double length (the two-part pilot) and E02–E05; TVmaze numbers the pilot E01 + E02.
        _owned.Add(Key("Quillon", 2002), [
            new OwnedEpisode(1, 1, 1, 88 * 60), new OwnedEpisode(1, 2, 2, 44 * 60), new OwnedEpisode(1, 3, 3, 44 * 60),
            new OwnedEpisode(1, 4, 4, 44 * 60), new OwnedEpisode(1, 5, 5, 44 * 60)]);
        tvmaze.Hits["Quillon"] = [new ShowSearchHit(9, "Quillon", null, new DateOnly(2002, 7, 12))];
        tvmaze.Shows[9] = Reference(9, "Quillon", ShowStatus.Ended, 1, 6);
        await Check(tvmaze).HandleAsync(new CheckSeriesCommand(), null, Ct);

        (await Overview(tvmaze).HandleAsync(Ct)).Shows.Single().Gaps.IsComplete.ShouldBeTrue("the double file holds E01 and E02, E06 is the fifth file");
    }

    [Fact]
    public async Task An_added_episode_leaves_the_list_without_a_new_check()
    {
        _owned.Add(Key("Quillon", 2002), Episodes(1, 1, 2, 4));
        _source.Hits["Quillon"] = [new ShowSearchHit(5, "Quillon", null, new DateOnly(2002, 7, 12))];
        _source.Shows[5] = Reference(5, "Quillon", ShowStatus.Ended, 1, 4);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);

        (await Overview().HandleAsync(Ct)).Shows.Single().Gaps.MissingEpisodes.Select(e => e.Code).ShouldBe(["S01E03"]);

        _owned.Add(Key("Quillon", 2002), Episodes(1, 1, 2, 3, 4)); // the user added S01E03 and ran Sync libraries
        var calls = _source.ShowCalls.Count;
        var row = (await Overview().HandleAsync(Ct)).Shows.Single();
        row.Gaps.IsComplete.ShouldBeTrue();
        _source.ShowCalls.Count.ShouldBe(calls, "computed from the catalogue — no call");
    }

    [Fact]
    public async Task User_choice_is_confirmed_downloaded_and_survives_a_full_recheck()
    {
        _owned.Add(Key("QSF Starlane Frontier", 2009), Episodes(1, 1, 2));
        _source.Hits["QSF Starlane Frontier"] =
            [new ShowSearchHit(10, "QSF Starlane Frontier Logs", null, new DateOnly(2009, 10, 22)), new ShowSearchHit(11, "Starlane Frontier", null, new DateOnly(2009, 10, 2))];
        _source.Shows[11] = Reference(11, "Starlane Frontier", ShowStatus.Ended, 2, 2);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);

        var decide = new DecideShowMatchHandler(Sources(), _shows, _shows, _clock, _gate, NullLogger<DecideShowMatchHandler>.Instance);
        (await decide.HandleAsync(new DecideShowMatchCommand(Key("QSF Starlane Frontier", 2009), ShowMatchChoice.UseId, "11"), Ct)).IsSuccess.ShouldBeTrue();
        _source.SearchCalls = 0;
        await Check().HandleAsync(new CheckSeriesCommand(CheckAll: true), null, Ct);

        var show = _shows.Items.Single();
        show.MatchState.ShouldBe(ShowMatchState.Confirmed);
        show.ExternalId.ShouldBe(11);
        _source.SearchCalls.ShouldBe(0, "a confirmed show is never searched again");
        (await Overview().HandleAsync(Ct)).Shows.Single().Gaps.NewSeasons.Select(s => s.Season).ShouldBe([2]);
    }

    [Fact]
    public async Task A_pasted_imdb_link_is_resolved_and_a_bad_link_is_refused()
    {
        _owned.Add(Key("Crown Of Embers", 2011), Episodes(1, 1));
        _source.ImdbHits["tt7700001"] = new ShowSearchHit(71399, "Crown of Embers", null, new DateOnly(2011, 4, 17));
        _source.Shows[71399] = Reference(71399, "Crown of Embers", ShowStatus.Ended, 1, 1);
        var decide = new DecideShowMatchHandler(Sources(), _shows, _shows, _clock, _gate, NullLogger<DecideShowMatchHandler>.Instance);

        (await decide.HandleAsync(new DecideShowMatchCommand(Key("Crown Of Embers", 2011), ShowMatchChoice.UseLink, Link: "https://www.imdb.com/title/tt7700001/"), Ct))
            .IsSuccess.ShouldBeTrue();
        _shows.Items.Single().ExternalId.ShouldBe(71399);
        (await decide.HandleAsync(new DecideShowMatchCommand(Key("Crown Of Embers", 2011), ShowMatchChoice.UseLink, Link: "nonsense"), Ct))
            .Error!.Code.ShouldBe("Series.InvalidLink");
    }

    [Theory]
    [InlineData("https://www.themoviedb.org/tv/71399-crown-of-embers", 71399, null)]
    [InlineData("https://www.imdb.com/title/tt7700001/?ref_=nv", null, "tt7700001")]
    [InlineData("TT7700001", null, "tt7700001")]
    [InlineData("71399", 71399, null)]
    public void Reference_links_are_parsed(string text, int? id, string? imdb)
    {
        var link = ReferenceLink.TryParse(text).ShouldNotBeNull();
        (link.ExternalId, link.ImdbId).ShouldBe((id, imdb));
        ReferenceLink.TryParse("https://example.com").ShouldBeNull();
    }

    [Fact]
    public async Task A_rejected_key_stops_the_check_and_other_failures_are_recorded_per_show()
    {
        _owned.Add(Key("Ashgrove", 2004), Episodes(1, 1));
        _owned.Add(Key("Quillon", 2002), Episodes(1, 1));
        _source.Hits["Ashgrove"] = [new ShowSearchHit(123, "Ashgrove", null, new DateOnly(2004, 9, 22))];
        _source.Hits["Quillon"] = [new ShowSearchHit(5, "Quillon", null, new DateOnly(2002, 7, 12))];
        _source.Shows[5] = Reference(5, "Quillon", ShowStatus.Ended, 1, 1);
        _source.Failures[123] = new MetadataSourceException(MetadataFailureKind.Unavailable, "timeout");

        var report = (await Check().HandleAsync(new CheckSeriesCommand(), null, Ct)).Value;
        report.Failed.ShouldBe(1);
        report.Updated.ShouldBe(1);
        _shows.Items.Single(s => s.ShowTitle == "Ashgrove").LastError.ShouldBe("timeout");

        _source.Failures[5] = new MetadataSourceException(MetadataFailureKind.Unauthorized, "HTTP 401");
        (await Check().HandleAsync(new CheckSeriesCommand(CheckAll: true), null, Ct)).Error!.Code.ShouldBe(CheckSeriesHandler.KeyRejectedCode);
        _source.Configured = false;
        (await Check().HandleAsync(new CheckSeriesCommand(), null, Ct)).Error!.Code.ShouldBe(CheckSeriesHandler.NoKeyCode);
    }

    [Fact]
    public async Task Ignored_seasons_leave_the_list_and_come_back_when_restored()
    {
        _owned.Add(Key("Vael", 2022), Episodes(1, 1, 2, 3));
        _source.Hits["Vael"] = [new ShowSearchHit(1, "VAEL", null, new DateOnly(2022, 2, 20))];
        _source.Shows[1] = Reference(1, "VAEL", ShowStatus.Running, 2, 3);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);
        var ignore = new SetSeriesIgnoreHandler(_shows, _shows, _clock, NullLogger<SetSeriesIgnoreHandler>.Instance);

        await ignore.HandleAsync(new SetSeriesIgnoreCommand(Key("Vael", 2022), true, 2), Ct);
        (await Overview().HandleAsync(Ct)).Shows.Single().Gaps.IsComplete.ShouldBeTrue();

        await ignore.HandleAsync(new SetSeriesIgnoreCommand(Key("Vael", 2022), false, 2), Ct);
        (await Overview().HandleAsync(Ct)).Shows.Single().Gaps.NewSeasons.Count.ShouldBe(1);

        await ignore.HandleAsync(new SetSeriesIgnoreCommand(Key("Vael", 2022), true), Ct);
        var overview = await Overview().HandleAsync(Ct);
        overview.Summary.Ignored.ShouldBe(1);
        overview.Summary.WithGaps.ShouldBe(0, "an ignored show is not counted");
    }

    [Fact]
    public async Task Owning_as_many_episodes_as_aired_flags_a_numbering_difference()
    {
        // A title with a slash: TMDB splits the last season in two — the user has all 6 episodes as S01E01–E06.
        _owned.Add(Key("Pin Thread", 2003), Episodes(1, 1, 2, 3, 4, 5, 6));
        _owned.Add(Key("Skerrymen", 2013), Episodes(1, 1, 2));
        _source.Hits["Pin Thread"] = [new ShowSearchHit(1, "Pin/Thread", null, new DateOnly(2003, 7, 22))];
        _source.Hits["Skerrymen"] = [new ShowSearchHit(2, "Skerrymen", null, new DateOnly(2013, 3, 3))];
        _source.Shows[1] = Reference(1, "Pin/Thread", ShowStatus.Ended, 2, 3);
        _source.Shows[2] = Reference(2, "Skerrymen", ShowStatus.Ended, 1, 4);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);

        var rows = (await Overview().HandleAsync(Ct)).Shows;

        rows.Single(r => r.Key.ShowTitle == "Pin Thread").NumberingMayDiffer.ShouldBeTrue();
        rows.Single(r => r.Key.ShowTitle == "Skerrymen").NumberingMayDiffer.ShouldBeFalse("2 of 4 aired episodes — a real gap");
    }

    [Fact]
    public async Task A_show_kept_in_two_folders_splits_the_tmdb_seasons_once_the_second_folder_is_mapped()
    {
        // TMDB keeps one show of two seasons with titles of their own (#88474 = S1 The First Voyage + S2 Distant Shores); the user keeps one folder per season.
        var voyage = Key("Lumenarc - The First Voyage", 2014);
        var shores = Key("Lumenarc - Distant Shores", 2020);
        _owned.Add(voyage, [.. Enumerable.Range(1, 13).Select(n => new OwnedEpisode(1, n, n, 2700, $"Voyage {n}"))]);
        _owned.Add(shores, [.. Enumerable.Range(1, 13).Select(n => new OwnedEpisode(1, n, n, 2600, $"Shores {n}"))]);
        _source.Hits[voyage.ShowTitle] = [new ShowSearchHit(88474, "Lumenarc", null, new DateOnly(2014, 3, 9))];
        _source.Shows[88474] = new ShowReference(88474, "Lumenarc", "tt7395695", ShowStatus.Ended, new DateOnly(2014, 3, 9), new DateOnly(2020, 4, 20), null,
            [.. Enumerable.Range(1, 13).SelectMany(n => new[] { new ReferenceEpisode(1, n, new DateOnly(2014, 3, 9), 45, $"Voyage {n}"), new ReferenceEpisode(2, n, new DateOnly(2020, 3, 9), 43, $"Shores {n}") })]);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);
        var decide = new DecideShowMatchHandler(Sources(), _shows, _shows, _clock, _gate, NullLogger<DecideShowMatchHandler>.Instance);
        (await decide.HandleAsync(new DecideShowMatchCommand(shores, ShowMatchChoice.UseLink, Link: "https://www.themoviedb.org/tv/88474-lumenarc"), Ct)).IsSuccess.ShouldBeTrue();

        var rows = (await Overview().HandleAsync(Ct)).Shows;
        rows.Single(r => r.Key == voyage).Gaps.NewSeasons.Select(s => s.Season).ShouldBe([2], "both folders look like season 1 so far");
        var options = rows.Single(r => r.Key == shores).NumberingOptions;
        options.Single(o => o.Mode == EpisodeNumberingMode.Titles).ShouldBe(new NumberingOption(EpisodeNumberingMode.Titles, 13, 13, 0), "season 1 is the other folder's");

        var numbering = new SetEpisodeNumberingHandler(_shows, _shows, _clock, NullLogger<SetEpisodeNumberingHandler>.Instance);
        (await numbering.HandleAsync(new SetEpisodeNumberingCommand(shores, EpisodeNumberingMode.SeasonTable, [new SeasonMapping(1, 1, 2, 1)]), Ct)).IsSuccess.ShouldBeTrue();

        rows = (await Overview().HandleAsync(Ct)).Shows;
        var voyageRow = rows.Single(r => r.Key == voyage);
        var shoresRow = rows.Single(r => r.Key == shores);
        voyageRow.Gaps.IsComplete.ShouldBeTrue();
        shoresRow.Gaps.IsComplete.ShouldBeTrue();
        (shoresRow.Gaps.OwnedAiredEpisodes, shoresRow.Gaps.AiredEpisodes).ShouldBe((13, 13));
        shoresRow.Seasons.ShouldHaveSingleItem().Season.ShouldBe(2);
        var shared = shoresRow.SharedWith.ShouldHaveSingleItem();
        (shared.Key, shared.DisplayTitle).ShouldBe((voyage, "Lumenarc - The First Voyage (2014)"));
        shared.Seasons.ShouldBe([1]);
        voyageRow.SharedWith.ShouldHaveSingleItem().Seasons.ShouldBe([2]);
        (await numbering.HandleAsync(new SetEpisodeNumberingCommand(shores, EpisodeNumberingMode.SeasonTable, []), Ct)).Error!.Code.ShouldBe("Series.InvalidNumbering");
    }

    [Fact]
    public async Task The_users_imdb_id_replaces_tmdbs_for_the_imdb_button()
    {
        var shores = Key("Lumenarc - Distant Shores", 2020);
        _owned.Add(shores, Episodes(1, 1, 2));
        _source.Hits[shores.ShowTitle] = [new ShowSearchHit(88474, "Lumenarc", null, new DateOnly(2020, 3, 9))];
        _source.Shows[88474] = Reference(88474, "Lumenarc", ShowStatus.Ended, 1, 2);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);
        var imdb = new SetOwnerImdbIdHandler(_shows, _shows, _clock, NullLogger<SetOwnerImdbIdHandler>.Instance);

        (await imdb.HandleAsync(new SetOwnerImdbIdCommand(shores, "https://www.imdb.com/title/tt17170862/?ref_=fn"), Ct)).IsSuccess.ShouldBeTrue();
        var row = (await Overview().HandleAsync(Ct)).Shows.Single();
        row.ImdbPage.ShouldBe(new Uri("https://www.imdb.com/title/tt17170862/"));
        row.ImdbId.ShouldBe("tt0088474", "TMDB's id is kept");

        (await imdb.HandleAsync(new SetOwnerImdbIdCommand(shores, "88474"), Ct)).Error!.Code.ShouldBe("Series.InvalidImdb");
        (await imdb.HandleAsync(new SetOwnerImdbIdCommand(shores, " "), Ct)).IsSuccess.ShouldBeTrue();
        (await Overview().HandleAsync(Ct)).Shows.Single().ImdbPage.ShouldBe(new Uri("https://www.imdb.com/title/tt0088474/"));
    }

    [Fact]
    public async Task Numbering_options_show_what_each_way_finds_and_the_choice_survives_a_full_recheck()
    {
        // A show in small whose 2 seasons of 3 are TMDB's 3 seasons of 2; its folder drops the original title's accents.
        _owned.Add(Key("Jez Kolczatek", 1975), [.. Episodes(1, 1, 2, 3), .. Episodes(2, 1, 2, 3)]);
        _source.Hits["Jez Kolczatek"] = [new ShowSearchHit(46048, "Spiky the Hedgehog", "Jeż Kolczatek", new DateOnly(1975, 1, 1))];
        _source.Shows[46048] = Reference(46048, "Spiky the Hedgehog", ShowStatus.Ended, 3, 2);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);

        var row = (await Overview().HandleAsync(Ct)).Shows.Single();
        row.NumberingMayDiffer.ShouldBeTrue();
        row.NumberingOptions.Select(o => (o.Mode, o.OwnedAired)).ShouldBe(
            [(EpisodeNumberingMode.FileNumbers, 4), (EpisodeNumberingMode.Titles, 0), (EpisodeNumberingMode.Order, 6)]);

        await new SetEpisodeNumberingHandler(_shows, _shows, _clock, NullLogger<SetEpisodeNumberingHandler>.Instance)
            .HandleAsync(new SetEpisodeNumberingCommand(Key("Jez Kolczatek", 1975), EpisodeNumberingMode.Order, []), Ct);
        await Check().HandleAsync(new CheckSeriesCommand(CheckAll: true), null, Ct);

        row = (await Overview().HandleAsync(Ct)).Shows.Single();
        row.NumberingMode.ShouldBe(EpisodeNumberingMode.Order);
        row.Gaps.IsComplete.ShouldBeTrue();
        row.NumberingMayDiffer.ShouldBeFalse();
    }

    [Fact]
    public async Task Unchecked_shows_get_the_local_check()
    {
        _owned.Add(Key("The Tinkerlings", 1982), [.. Episodes(1, 1, 2, 4), .. Episodes(3, 1)]);

        var row = (await Overview().HandleAsync(Ct)).Shows.Single();

        row.Gaps.IsLocalOnly.ShouldBeTrue();
        row.Gaps.MissingSeasons.Select(s => s.Season).ShouldBe([2]);
        row.Gaps.MissingEpisodes.Select(e => e.Code).ShouldBe(["S01E03"]);
    }

    [Fact]
    public async Task Csv_export_lists_new_seasons_missing_seasons_and_episodes()
    {
        _owned.Add(Key("Vael", 2022), [.. Episodes(1, 1, 3), .. Episodes(3, 1, 2, 3)]);
        _source.Hits["Vael"] = [new ShowSearchHit(1, "VAEL", null, new DateOnly(2022, 2, 20))];
        _source.Shows[1] = Reference(1, "VAEL", ShowStatus.Running, 4, 3);
        await Check().HandleAsync(new CheckSeriesCommand(), null, Ct);
        var writer = new DatasetExportTests.MemoryExportWriter();

        var result = await new ExportSeriesGapsCsvHandler(Overview(), writer, _clock, NullLogger<ExportSeriesGapsCsvHandler>.Instance).HandleAsync(Ct);

        result.Rows.ShouldBe(3, "S04 new, S02 missing, S01E02 missing");
        var lines = writer.Lines(ExportSeriesGapsCsvHandler.FileName);
        lines.ShouldContain(l => l.Contains("new season", StringComparison.Ordinal) && l.Contains(",4,", StringComparison.Ordinal));
        lines.ShouldContain(l => l.Contains("missing episode", StringComparison.Ordinal) && l.Contains(",1,2,", StringComparison.Ordinal));
    }

    internal sealed class FakeSeriesSource : ISeriesMetadataSource
    {
        public bool Configured { get; set; } = true;

        public Dictionary<string, IReadOnlyList<ShowSearchHit>> Hits { get; } = [];

        public Dictionary<string, ShowSearchHit> ImdbHits { get; } = [];

        public Dictionary<int, ShowReference> Shows { get; } = [];

        public Dictionary<int, MetadataSourceException> Failures { get; } = [];

        public List<int> ShowCalls { get; } = [];

        public int SearchCalls { get; set; }

        public bool IsConfigured => Configured;

        public ServiceId Service { get; init; } = ServiceId.Tmdb;

        public string Name => Service == ServiceId.Tmdb ? "TMDB" : "TVmaze";

        public bool SplitsTwoPartEpisodes { get; init; }

        public Task<IReadOnlyList<ShowSearchHit>> SearchShowsAsync(string title, int? year, CancellationToken cancellationToken)
        {
            SearchCalls++;
            return Task.FromResult(Hits.TryGetValue(title, out var hits) ? hits : (IReadOnlyList<ShowSearchHit>)[]);
        }

        public Task<ShowSearchHit?> FindByImdbIdAsync(string imdbId, CancellationToken cancellationToken) =>
            Task.FromResult(ImdbHits.TryGetValue(imdbId, out var hit) ? hit : null);

        public Task<ShowReference> GetShowAsync(int externalId, CancellationToken cancellationToken)
        {
            ShowCalls.Add(externalId);
            return Failures.TryGetValue(externalId, out var failure) ? throw failure : Task.FromResult(Shows[externalId]);
        }

        public Task<string> TestConnectionAsync(string? candidateKey, CancellationToken cancellationToken) => Task.FromResult("ok");

        public Uri ShowPage(int externalId) => Service == ServiceId.Tmdb ? new($"https://www.themoviedb.org/tv/{externalId}") : new($"https://www.tvmaze.com/shows/{externalId}");
    }

    internal sealed class FakeOwnedEpisodes : IOwnedEpisodeReadModel
    {
        private readonly Dictionary<ShowKey, List<OwnedEpisode>> _shows = [];

        public void Add(ShowKey key, List<OwnedEpisode> episodes) => _shows[key] = episodes;

        public Task<IReadOnlyList<OwnedShow>> GetOwnedShowsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OwnedShow>>([.. _shows.Select(s => new OwnedShow(s.Key, "Series", s.Value))]);
    }

    internal sealed class FakeTrackedShows : ITrackedShowRepository, IUnitOfWork
    {
        public List<TrackedShow> Items { get; } = [];

        public Task<IReadOnlyList<TrackedShow>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TrackedShow>>([.. Items]);

        public void Add(TrackedShow show) => Items.Add(show);

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);

        public void ClearTracking()
        {
        }
    }
}
