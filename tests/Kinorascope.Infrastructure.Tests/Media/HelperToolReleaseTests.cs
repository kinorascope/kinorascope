using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media;
using Kinorascope.Infrastructure.Media.Tools;
using Kinorascope.Infrastructure.Processes;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>
/// What a click on <em>Download…</em> offers: FFmpeg's newest release of the tested major version (a newer major only named), and
/// MKVToolNix' zip only while the publisher still has it and lists its checksum — otherwise its download page. No network: the
/// answers are recorded shapes of GitHub's and mkvtoolnix.download's.
/// </summary>
public sealed class HelperToolReleaseTests
{
    private const string Sha = "c860a10c707cb1ee587d1464f6171842f2ada3bb6f031dfff55fec75542f0417";

    [Fact]
    public void FFmpeg_takes_the_newest_release_of_the_tested_major_version_and_names_a_newer_major_apart()
    {
        HelperToolRelease[] releases =
        [
            Ffmpeg("10.0"), Ffmpeg("9.1"), Ffmpeg("9.0.2"), Ffmpeg("9.0"), Ffmpeg("8.1.2"), Ffmpeg("2026-11-19-git-01ca75d350"),
        ];

        var (tested, newer) = HelperToolReleasePolicy.ChooseFfmpeg(releases, 9);
        tested.ShouldNotBeNull().Version.ShouldBe("9.1");
        newer.ShouldNotBeNull().Version.ShouldBe("10.0");

        // A patch release of the tested major published after the newer major still wins within its major.
        (tested, newer) = HelperToolReleasePolicy.ChooseFfmpeg([Ffmpeg("10.1"), Ffmpeg("9.1.1"), Ffmpeg("10.0"), Ffmpeg("9.1")], 9);
        tested!.Version.ShouldBe("9.1.1");
        newer!.Version.ShouldBe("10.1");

        // No newer major: nothing is named.
        (tested, newer) = HelperToolReleasePolicy.ChooseFfmpeg([Ffmpeg("9.1"), Ffmpeg("8.1.2")], 9);
        tested!.Version.ShouldBe("9.1");
        newer.ShouldBeNull();

        // Only a newer major: no tested release is offered (an older major neither), the newer one is named.
        (tested, newer) = HelperToolReleasePolicy.ChooseFfmpeg([Ffmpeg("10.0"), Ffmpeg("8.1.2")], 9);
        tested.ShouldBeNull();
        newer!.Version.ShouldBe("10.0");
    }

    [Theory]
    [InlineData("9", 9)]
    [InlineData("9.1", 9)]
    [InlineData("9.0.2", 9)]
    [InlineData("10.0", 10)]
    public void FFmpeg_versions_are_plain_release_numbers(string text, int major) => HelperToolReleasePolicy.ParseVersion(text)!.Major.ShouldBe(major);

    [Theory]
    [InlineData("2026-11-19-git-01ca75d350")]
    [InlineData("n9.1")]
    [InlineData("9.")]
    [InlineData(".9")]
    [InlineData("9..1")]
    [InlineData("")]
    public void FFmpeg_snapshots_and_odd_tags_are_no_release_numbers(string text) => HelperToolReleasePolicy.ParseVersion(text).ShouldBeNull();

    [Fact]
    public void A_release_list_keeps_the_published_releases_with_a_Windows_zip()
    {
        const string Json = """
            [
              {"tag_name":"10.0","draft":false,"prerelease":true,"assets":[{"name":"ffmpeg-10.0-full_build.zip","browser_download_url":"https://github.com/GyanD/codexffmpeg/releases/download/10.0/ffmpeg-10.0-full_build.zip","size":3}]},
              {"tag_name":"9.1","draft":false,"prerelease":false,"assets":[
                {"name":"ffmpeg-9.1-full_build-shared.zip","browser_download_url":"https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-full_build-shared.zip","size":1},
                {"name":"ffmpeg-9.1-full_build.zip","browser_download_url":"https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-full_build.zip","size":2,"digest":"sha256:ab12"}]},
              {"tag_name":"2026-11-19-git-01ca75d350","draft":false,"prerelease":false,"assets":[{"name":"ffmpeg-2026-11-19-git-01ca75d350-full_build.zip","browser_download_url":"https://github.com/GyanD/codexffmpeg/releases/download/x/y.zip","size":4}]},
              {"tag_name":"9.0.2","draft":true,"prerelease":false,"assets":[{"name":"ffmpeg-9.0.2-full_build.zip","browser_download_url":"https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/ffmpeg-9.0.2-full_build.zip","size":5}]}
            ]
            """;
        var releases = HelperToolCatalog.ParseGitHubReleases(HelperTool.Ffmpeg, Json, new Regex(@"^ffmpeg-[0-9.]+-full_build\.zip$"), "GyanD/codexffmpeg");

        var release = releases.ShouldHaveSingleItem();
        release.Version.ShouldBe("9.1");
        release.Url.AbsoluteUri.ShouldEndWith("ffmpeg-9.1-full_build.zip");
        release.Sha256.ShouldBe("ab12");
        release.SizeBytes.ShouldBe(2);
    }

    [Fact]
    public void MKVToolNix_is_downloaded_only_when_the_zip_is_there_and_listed_in_the_checksums()
    {
        var zip = new Uri("https://mkvtoolnix.download/windows/releases/103.0/mkvtoolnix-64-bit-103.0.zip");
        var sums = $"{Sha}  mkvtoolnix-64-bit-103.0.zip\n01d76dbfdbd5615d9e02f69b0710d1429a902d47a98c8eee33bd884c4fcb3cbf  mkvtoolnix-64-bit-103.0.7z\n";

        var offered = HelperToolReleasePolicy.ChooseMkvToolNix("103.0", zip, zipFound: true, 103_859_301, sums);
        offered.Release.ShouldNotBeNull().Sha256.ShouldBe(Sha);
        offered.Release.SizeBytes.ShouldBe(103_859_301);
        offered.ManualDownloadPage.ShouldBeNull();

        // The zip answered 404: the download page.
        Manual(HelperToolReleasePolicy.ChooseMkvToolNix("103.0", zip, zipFound: false, null, sums));

        // The checksums no longer name the zip, or are missing: never downloaded unchecked.
        Manual(HelperToolReleasePolicy.ChooseMkvToolNix("103.0", zip, zipFound: true, 1, "01d76dbfdbd5615d9e02f69b0710d1429a902d47a98c8eee33bd884c4fcb3cbf  mkvtoolnix-64-bit-103.0.7z"));
        Manual(HelperToolReleasePolicy.ChooseMkvToolNix("103.0", zip, zipFound: true, 1, null));

        static void Manual(HelperToolLookup lookup)
        {
            lookup.Release.ShouldBeNull();
            lookup.ManualDownloadPage.ShouldBe(new Uri("https://mkvtoolnix.download/downloads.html#windows"));
        }
    }

    [Fact]
    public async Task The_MKVToolNix_look_up_falls_back_to_the_download_page_when_the_zip_answers_404()
    {
        using var catalog = Catalog(request => request.RequestUri!.AbsolutePath switch
        {
            "/latest-release.xml" => Text("<?xml version=\"1.0\"?><mkvtoolnix-releases><latest-source><version>104.0</version></latest-source></mkvtoolnix-releases>"),
            "/windows/releases/104.0/mkvtoolnix-64-bit-104.0.zip" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => Text($"{Sha}  mkvtoolnix-64-bit-104.0.zip"),
        });

        var lookup = await catalog.LookUpAsync(HelperTool.MkvToolNix, TestContext.Current.CancellationToken);

        lookup.IsSuccess.ShouldBeTrue();
        lookup.Value.Release.ShouldBeNull();
        lookup.Value.ManualDownloadPage!.AbsoluteUri.ShouldBe("https://mkvtoolnix.download/downloads.html#windows");
    }

    [Fact]
    public async Task The_MKVToolNix_look_up_offers_the_zip_with_its_checksum_and_size_when_both_are_there()
    {
        var methods = new List<HttpMethod>();
        using var catalog = Catalog(request =>
        {
            methods.Add(request.Method);
            return request.RequestUri!.AbsolutePath switch
            {
                "/latest-release.xml" => Text("<?xml version=\"1.0\"?><mkvtoolnix-releases><latest-source><version>103.0</version></latest-source></mkvtoolnix-releases>"),
                "/windows/releases/103.0/mkvtoolnix-64-bit-103.0.zip" => Sized(103_859_301),
                "/windows/releases/103.0/sha256sums.txt" => Text($"{Sha}  mkvtoolnix-64-bit-103.0.zip"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        var lookup = await catalog.LookUpAsync(HelperTool.MkvToolNix, TestContext.Current.CancellationToken);

        var release = lookup.Value.Release.ShouldNotBeNull();
        release.Version.ShouldBe("103.0");
        release.Sha256.ShouldBe(Sha);
        release.SizeBytes.ShouldBe(103_859_301);
        methods.ShouldContain(HttpMethod.Head, "the zip is only asked about, not downloaded, by the look-up");
    }

    [Fact]
    public async Task The_FFmpeg_look_up_reads_the_release_list_and_offers_the_tested_major_version()
    {
        var addresses = new List<string>();
        using var catalog = Catalog(request =>
        {
            addresses.Add(request.RequestUri!.PathAndQuery);
            return Text("""
                [
                  {"tag_name":"10.0","draft":false,"prerelease":false,"assets":[{"name":"ffmpeg-10.0-full_build.zip","browser_download_url":"https://github.com/GyanD/codexffmpeg/releases/download/10.0/ffmpeg-10.0-full_build.zip","size":3}]},
                  {"tag_name":"9.1","draft":false,"prerelease":false,"assets":[{"name":"ffmpeg-9.1-full_build.zip","browser_download_url":"https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-full_build.zip","size":2}]}
                ]
                """);
        });

        var lookup = await catalog.LookUpAsync(HelperTool.Ffmpeg, TestContext.Current.CancellationToken);

        lookup.Value.Release!.Version.ShouldBe("9.1");
        lookup.Value.NewerUntested!.Version.ShouldBe("10.0");
        addresses.ShouldBe(["/repos/GyanD/codexffmpeg/releases?per_page=100&page=1"]);
    }

    private static HelperToolRelease Ffmpeg(string version) =>
        new(HelperTool.Ffmpeg, version, new Uri($"https://github.com/GyanD/codexffmpeg/releases/download/{version}/ffmpeg-{version}-full_build.zip"), 1, null, "github.com/GyanD/codexffmpeg");

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    private static HttpResponseMessage Sized(long bytes)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        response.Content.Headers.ContentLength = bytes;
        return response;
    }

    private static HelperToolCatalog Catalog(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(new AppSettings());
        var layout = new DataFolderLayout(Path.Combine(Path.GetTempPath(), $"mm-tools-{Guid.NewGuid():N}"));
        var locator = new HelperToolLocator(new FfmpegToolLocator(settings, layout), settings, layout, new ExternalProcessRunner(NullLogger<ExternalProcessRunner>.Instance),
            NullLogger<HelperToolLocator>.Instance);
        var fileSystem = new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance));
        return new HelperToolCatalog(locator, fileSystem, layout, NullLogger<HelperToolCatalog>.Instance, new Answering(answer));
    }

    private sealed class Answering(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = answer(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
