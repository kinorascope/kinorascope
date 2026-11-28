using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Infrastructure.Processes;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Processes;

/// <summary>
/// A heavy tool step run to completion the way of an encode: VMAF through the plain runner ran five times slower while the app
/// was in the background, and the fixed ten minutes stopped two whole-clip verifications).
/// </summary>
public sealed class LongRunningProcessTests
{
    private static readonly string Shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public async Task A_step_run_to_completion_returns_its_output_and_exit_code()
    {
        var result = await LongRunningProcess.RunAsync(
            new LongProcessRequest(Shell, ["/c", "echo measured& echo complaint 1>&2& exit /b 3"], Path.GetTempPath()),
            TimeSpan.FromMinutes(1),
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        result.ExitCode.ShouldBe(3);
        result.TimedOut.ShouldBeFalse();
        result.Succeeded.ShouldBeFalse();
        result.StandardOutput.Trim().ShouldBe("measured");
        result.StandardError.ShouldContain("complaint");
        result.ProcessorTime.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_step_that_runs_past_its_time_limit_is_stopped_and_reported_as_timed_out()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await LongRunningProcess.RunAsync(
            new LongProcessRequest(Shell, ["/c", "ping -n 30 127.0.0.1 > nul"], Path.GetTempPath()),
            TimeSpan.FromSeconds(1),
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        result.TimedOut.ShouldBeTrue();
        result.ExitCode.ShouldBe(-1);
        result.Succeeded.ShouldBeFalse();
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Cancelling_a_step_kills_it_and_throws()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(1));

        await Should.ThrowAsync<OperationCanceledException>(() => LongRunningProcess.RunAsync(
            new LongProcessRequest(Shell, ["/c", "ping -n 30 127.0.0.1 > nul"], Path.GetTempPath()),
            TimeSpan.FromMinutes(1),
            NullLogger.Instance,
            cancellation.Token));
    }

    [Fact]
    public async Task The_bytes_a_running_tool_has_read_can_be_followed_and_none_once_it_ended()
    {
        // The progress of a tool step that prints none (dovi_tool reading a source through): its read counter against the file's size.
        var name = $"mm-read-{Guid.NewGuid():N}.txt";
        var file = Path.Combine(Path.GetTempPath(), name);
        await File.WriteAllTextAsync(file, new string('a', 4 * 1024 * 1024), TestContext.Current.CancellationToken); // named without quotes: ArgumentList escapes a quote as \" and cmd reads that as part of the name
        try
        {
            using var process = LongRunningProcess.Start(
                new LongProcessRequest(Shell, ["/c", $"type {name} > nul & ping -n 30 127.0.0.1 > nul"], Path.GetTempPath()),
                null,
                NullLogger.Instance);
            long read = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (read < 4 * 1024 * 1024 && watch.Elapsed < TimeSpan.FromSeconds(20))
            {
                read = process.BytesRead() ?? 0;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            read.ShouldBeGreaterThanOrEqualTo(4 * 1024 * 1024);
            process.Kill();
            await process.WaitAsync(TestContext.Current.CancellationToken);
            process.BytesRead().ShouldBeNull();
        }
        finally
        {
            File.Delete(file);
        }
    }
}
