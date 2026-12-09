using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>The Encode page's candidate list: resolutions, HDR, already efficient files, the order.</summary>
public sealed class CandidateListTests
{
    private static readonly TranscodeCandidate[] Films =
    [
        Film("Amberline (1979)", 1979, 9.0, ResolutionClass.Fhd1080),
        Film("Brass Lantern (1982)", 1982, 30.0, ResolutionClass.Uhd2160, HdrFormat.Hdr10),
        Film("Corvanna (1942)", 1942, 1.4, ResolutionClass.Sd, kind: CandidateKind.StandardDefinition),
        Film("Dunmarrow (2021)", 2021, 12.0, ResolutionClass.Fhd1080, HdrFormat.DolbyVision),
        Film("Elmsworth (1996)", 1996, 4.0, ResolutionClass.Hd720),
        Film("Fellhaven (1996)", 1996, 0.7, ResolutionClass.SubSd, kind: CandidateKind.StandardDefinition),
        Film("Glimmerholt (2013)", 2013, 6.0, ResolutionClass.Fhd1080, kind: CandidateKind.AlreadyEfficient),
    ];

    private static TranscodeCandidate Film(string title, int year, double gigabytes, ResolutionClass resolution, HdrFormat hdr = HdrFormat.Sdr,
        CandidateKind kind = CandidateKind.Candidate)
    {
        var size = (long)(gigabytes * 1e9);
        return new TranscodeCandidate(MediaItemId.New(), title, "Movies HD", $@"D:\Movies HD\{title}\{title}.mkv", size, resolution.ToString(), "h264", "dts 6ch",
            new CandidateEstimate(kind, size / 2, size / 2 - (year % 7) * 10_000_000, null), false, year, resolution, hdr);
    }

    private static string[] Titles(CandidateListSettings settings) => [.. CandidateList.Apply(Films, settings).Select(film => film.Title[..film.Title.IndexOf(' ', StringComparison.Ordinal)])];

    [Fact]
    public void By_default_4K_and_SD_are_left_out_and_the_largest_film_is_first()
    {
        // The user: 4K HDR films keep the best picture he has — not encoded now; size descending by default.
        Titles(new CandidateListSettings()).ShouldBe(["Dunmarrow", "Amberline", "Elmsworth"]);
    }

    [Fact]
    public void The_user_chooses_resolutions_hdr_and_already_efficient_files()
    {
        Titles(new CandidateListSettings { Resolutions = [ResolutionClass.Sd] }).ShouldBe(["Corvanna", "Fellhaven"]); // SD includes below SD
        Titles(new CandidateListSettings { Resolutions = [ResolutionClass.Uhd2160, ResolutionClass.Fhd1080], IncludeHdr = false }).ShouldBe(["Amberline"]);
        Titles(new CandidateListSettings { Resolutions = [ResolutionClass.Uhd2160] }).ShouldBe(["Brass"]);
        Titles(new CandidateListSettings { IncludeEfficient = true }).ShouldBe(["Dunmarrow", "Amberline", "Glimmerholt", "Elmsworth"]);
    }

    [Fact]
    public void The_list_is_sorted_by_size_saving_title_or_year_either_way()
    {
        var all = new CandidateListSettings { Resolutions = [ResolutionClass.Sd, ResolutionClass.Hd720, ResolutionClass.Fhd1080, ResolutionClass.Uhd2160], IncludeEfficient = true };
        Titles(all).ShouldBe(["Brass", "Dunmarrow", "Amberline", "Glimmerholt", "Elmsworth", "Corvanna", "Fellhaven"]);
        all.Descending = false;
        Titles(all).ShouldBe(["Fellhaven", "Corvanna", "Elmsworth", "Glimmerholt", "Amberline", "Dunmarrow", "Brass"]);
        all.Sort = CandidateSort.Title;
        Titles(all).ShouldBe(["Amberline", "Brass", "Corvanna", "Dunmarrow", "Elmsworth", "Fellhaven", "Glimmerholt"]);
        all.Sort = CandidateSort.Year;
        all.Descending = true;
        Titles(all).ShouldBe(["Dunmarrow", "Glimmerholt", "Elmsworth", "Fellhaven", "Brass", "Amberline", "Corvanna"]); // same year → by title
        all.Sort = CandidateSort.Saving;
        Titles(all)[0].ShouldBe("Brass");
    }

    [Fact]
    public void The_listed_episodes_of_one_season_are_one_row_and_the_rows_are_ordered_by_their_totals()
    {
        // The user: "a row per season" — thirteen episodes of 0.24 GB saving 0.1 GB each were thirteen rows.
        TranscodeCandidate Episode(string show, int season, int episode, double gigabytes, string library = "Series") =>
            Film($"{show} S{season:00}E{episode:00}", 2018, gigabytes, ResolutionClass.Hd720) with
            {
                LibraryName = library, Show = show, Season = season, Path = $@"G:\{show}\Season {season}\{show} S{season:00}E{episode:00}.mkv",
            };
        var film = Films[0]; // Amberline (1979), 9 GB
        var listed = new[]
        {
            Episode("Kestrel Point (2018)", 3, 2, 0.24), Episode("Kestrel Point (2018)", 3, 1, 0.24), Episode("Kestrel Point (2018)", 3, 3, 0.25),
            Episode("Kestrel Point (2018)", 4, 1, 0.30), film, Episode("Kestrel Point (2018)", 3, 4, 0.2, library: "Other series"),
        };

        var rows = CandidateList.Group(listed, new CandidateListSettings());

        rows.Select(row => row.Title).ShouldBe(["Amberline (1979)", "Kestrel Point (2018) S03", "Kestrel Point (2018) S04E01", "Kestrel Point (2018) S03E04"]);
        var season = rows[1];
        season.IsSeason.ShouldBeTrue();
        season.Files.Select(file => file.Title[^6..]).ShouldBe(["S03E01", "S03E02", "S03E03"], "the episodes in their order");
        season.SizeBytes.ShouldBe(listed[..3].Sum(file => file.SizeBytes));
        season.SavingBytes.ShouldBe(listed[..3].Sum(file => file.Estimate.ExpectedSavingBytes));
        season.SavingPercent.ShouldBe(100.0 * season.SavingBytes / season.SizeBytes, 1e-9);
        rows[2].IsSeason.ShouldBeFalse("a lone episode of a season stays a row of its own");
        rows[3].IsSeason.ShouldBeFalse("the same show in another library is another row");
        rows.Select(row => row.Key).Distinct().Count().ShouldBe(4);
        CandidateList.Group(listed, new CandidateListSettings { Sort = CandidateSort.Title, Descending = false })[0].Title.ShouldBe("Amberline (1979)");
        CandidateList.Group(listed, new CandidateListSettings { Descending = false })[0].Title.ShouldBe("Kestrel Point (2018) S03E04", "the smallest row first");
    }

    [Fact]
    public void A_film_expected_to_save_less_than_the_required_saving_is_listed_only_on_request()
    {
        // The user: "films that save under the 20 % of Settings → Required saving out of Candidates, a tick shows them all".
        var amberline = Films[0];
        var little = amberline with { Title = "Harrowgate (2004)", Path = @"D:\Movies HD\Harrowgate.mkv", Estimate = amberline.Estimate with { ExpectedSavingBytes = (long)(amberline.SizeBytes * 0.19) } };
        var enough = amberline with { Title = "Ivybridge (2005)", Path = @"D:\Movies HD\Ivybridge.mkv", Estimate = amberline.Estimate with { ExpectedSavingBytes = (long)(amberline.SizeBytes * 0.2) } };
        string[] Listed(CandidateListSettings settings, double required) =>
            [.. CandidateList.Apply([little, enough], settings, required).Select(film => film.Title[..film.Title.IndexOf(' ', StringComparison.Ordinal)])];

        Listed(new CandidateListSettings(), 20).ShouldBe(["Ivybridge"]);
        Listed(new CandidateListSettings { IncludeSmallSaving = true }, 20).ShouldBe(["Harrowgate", "Ivybridge"], ignoreOrder: true);
        Listed(new CandidateListSettings(), 0).ShouldBe(["Harrowgate", "Ivybridge"], ignoreOrder: true);
        CandidateList.SavesTooLittle(little, 20).ShouldBeTrue();
        CandidateList.SavesTooLittle(enough, 20).ShouldBeFalse();
    }
}
