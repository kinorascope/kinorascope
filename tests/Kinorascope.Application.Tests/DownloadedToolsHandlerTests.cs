using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Health;
using Kinorascope.Application.Transcoding;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>
/// Settings → Media tools → <em>Remove downloaded tools…</em>: refused while work that runs the tools runs, otherwise only the confirmed
/// folders of the list that are still there go.
/// </summary>
public sealed class DownloadedToolsHandlerTests
{
    private static readonly DownloadedToolFolder Ffmpeg = new(@"D:\KinorascopeData\tools\ffmpeg-9.1", "ffmpeg-9.1", HelperTool.Ffmpeg, 500_000_000, DateTime.UtcNow);
    private static readonly DownloadedToolFolder MkvToolNix = new(@"D:\KinorascopeData\tools\mkvtoolnix-103.0", "mkvtoolnix-103.0", HelperTool.MkvToolNix, 100_000_000, DateTime.UtcNow);

    private readonly IDownloadedToolStore _store = Substitute.For<IDownloadedToolStore>();
    private readonly IToolUseMonitor _monitor = Substitute.For<IToolUseMonitor>();

    public DownloadedToolsHandlerTests()
    {
        _store.List().Returns([Ffmpeg, MkvToolNix]);
        _store.Remove(Arg.Any<DownloadedToolFolder>()).Returns(call => call.Arg<DownloadedToolFolder>().Bytes);
        _monitor.Current().Returns([]);
    }

    [Fact]
    public void Nothing_is_removed_while_an_encode_an_analysis_or_a_health_check_runs()
    {
        _monitor.Current().Returns([ToolUse.Encode, ToolUse.HealthCheck]);

        var report = Handler().Handle(new RemoveDownloadedToolsCommand([Ffmpeg.Path, MkvToolNix.Path]));

        report.RefusedFor.ShouldBe([ToolUse.Encode, ToolUse.HealthCheck]);
        report.Removed.ShouldBe(0);
        _store.DidNotReceive().Remove(Arg.Any<DownloadedToolFolder>());
    }

    [Fact]
    public void Only_the_confirmed_folders_still_in_the_tools_folder_are_removed()
    {
        var report = Handler().Handle(new RemoveDownloadedToolsCommand([Ffmpeg.Path.ToUpperInvariant(), @"D:\KinorascopeData\tools\dovi_tool-2.3.1", @"C:\Program Files\MKVToolNix"]));

        report.Removed.ShouldBe(1);
        report.BytesFreed.ShouldBe(Ffmpeg.Bytes);
        report.RefusedFor.ShouldBeEmpty();
        _store.Received(1).Remove(Ffmpeg);
        _store.DidNotReceive().Remove(MkvToolNix);
    }

    [Fact]
    public void A_folder_that_cannot_be_removed_is_named_and_the_others_still_go()
    {
        _store.Remove(Ffmpeg).Throws(new IOException("ffmpeg.exe is in use"));

        var report = Handler().Handle(new RemoveDownloadedToolsCommand([Ffmpeg.Path, MkvToolNix.Path]));

        report.Removed.ShouldBe(1);
        report.BytesFreed.ShouldBe(MkvToolNix.Bytes);
        report.NotRemoved.ShouldBe(["ffmpeg-9.1"]);
    }

    [Fact]
    public void The_list_shows_the_folders_with_their_total_and_what_runs()
    {
        _monitor.Current().Returns([ToolUse.BitrateMeasure]);

        var view = new ListDownloadedToolsHandler(_store, _monitor).Handle();

        view.Folders.ShouldBe([Ffmpeg, MkvToolNix]);
        view.TotalBytes.ShouldBe(600_000_000);
        view.InUse.ShouldBe([ToolUse.BitrateMeasure]);
    }

    [Fact]
    public void The_running_work_is_named_in_a_fixed_order()
    {
        ToolUsePolicy.InUse(false, false, false, false, false).ShouldBeEmpty();
        ToolUsePolicy.InUse(true, true, true, true, true)
            .ShouldBe([ToolUse.Encode, ToolUse.EncodeAnalysis, ToolUse.AnalysisJob, ToolUse.HealthCheck, ToolUse.BitrateMeasure]);
        ToolUsePolicy.InUse(false, true, false, true, false).ShouldBe([ToolUse.EncodeAnalysis, ToolUse.HealthCheck]);
    }

    [Fact]
    public void A_health_check_counts_as_running_until_its_mark_is_disposed()
    {
        var activity = new HealthCheckActivity();
        activity.IsRunning.ShouldBeFalse();

        var first = activity.Begin();
        using (activity.Begin())
        {
            activity.IsRunning.ShouldBeTrue();
        }

        activity.IsRunning.ShouldBeTrue("the first check still runs");
        first.Dispose();
        first.Dispose();
        activity.IsRunning.ShouldBeFalse();
    }

    private RemoveDownloadedToolsHandler Handler() => new(_store, _monitor, NullLogger<RemoveDownloadedToolsHandler>.Instance);
}
