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
}
