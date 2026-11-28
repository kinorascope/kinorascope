using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Kinorascope.Infrastructure.Processes;

/// <summary>How to start an external tool.</summary>
/// <param name="FileName">Executable path.</param>
/// <param name="Arguments">Arguments (passed via <see cref="ProcessStartInfo.ArgumentList"/>, never concatenated).</param>
/// <param name="WorkingDirectory">Working directory (inside the data folder).</param>
/// <param name="Timeout">Hard timeout; the whole process tree is killed when it expires.</param>
/// <param name="StandardInput">Text written to stdin (then stdin is closed), if any.</param>
/// <param name="RemovedEnvironmentVariables">
/// Environment variables removed from the child environment; an entry ending with <c>*</c> is a prefix
/// (e.g. <c>CLAUDE_CODE_*</c>, so a nested Claude CLI does not believe it runs inside a Claude Code session).
/// </param>
public sealed record ProcessRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    TimeSpan Timeout,
    string? StandardInput = null,
    IReadOnlyList<string>? RemovedEnvironmentVariables = null);

/// <summary>Outcome of an external tool run.</summary>
/// <param name="ExitCode">Exit code (-1 when killed).</param>
/// <param name="StandardOutput">Captured stdout.</param>
/// <param name="StandardError">Captured stderr.</param>
/// <param name="TimedOut"><see langword="true"/> when the timeout killed the process.</param>
/// <param name="Duration">Wall-clock duration.</param>
/// <param name="ProcessorTime">Processor time the process used (all its threads), when it could be read.</param>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut, TimeSpan Duration, TimeSpan? ProcessorTime = null)
{
    /// <summary>Gets a value indicating whether the process exited with code 0.</summary>
    public bool Succeeded => !TimedOut && ExitCode == 0;
}

/// <summary>
/// Runs external tools (FFmpeg, FFprobe, Claude CLI) safely: argument lists, UTF-8 streams, asynchronous output
/// reading, timeout with process-tree kill, optional per-line callback for streaming output.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed class ExternalProcessRunner(ILogger<ExternalProcessRunner> logger)
{
    /// <summary>Runs a process to completion.</summary>
    /// <param name="request">What to run.</param>
    /// <param name="onStandardOutputLine">Optional callback for every stdout line (streaming tools).</param>
    /// <param name="cancellationToken">Cancellation token (kills the process tree).</param>
    /// <returns>The result.</returns>
    public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? onStandardOutputLine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var startInfo = new ProcessStartInfo(request.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = request.StandardInput is not null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = request.WorkingDirectory ?? string.Empty,
        };
        if (request.StandardInput is not null)
        {
            startInfo.StandardInputEncoding = new UTF8Encoding(false);
        }

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        RemoveEnvironmentVariables(startInfo, request.RemovedEnvironmentVariables);

        logger.LogTrace("Starting {FileName} {Arguments}", request.FileName, string.Join(' ', request.Arguments.Select(Quote)));
        var stopwatch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            lock (stdout)
            {
                stdout.AppendLine(e.Data);
            }

            onStandardOutputLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (stderr)
                {
                    stderr.AppendLine(e.Data);
                }
            }
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (request.StandardInput is not null)
        {
            try
            {
                await process.StandardInput.WriteAsync(request.StandardInput.AsMemory(), cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException ex)
            {
                // The tool exited before reading all input (e.g. an argument error); its exit code and stderr tell why.
                logger.LogDebug(ex, "{FileName} closed stdin early", Path.GetFileName(request.FileName));
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                throw;
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !cancellationToken.IsCancellationRequested;
            Kill(process);
            if (!timedOut)
            {
                throw;
            }
        }

        // Make sure the asynchronous readers drained the streams.
        process.WaitForExit();
        stopwatch.Stop();

        string output, error;
        lock (stdout)
        {
            output = stdout.ToString();
        }

        lock (stderr)
        {
            error = stderr.ToString();
        }

        var exitCode = timedOut ? -1 : process.ExitCode;
        logger.LogTrace("{FileName} exited with {ExitCode} after {Duration} (timed out: {TimedOut})", Path.GetFileName(request.FileName), exitCode, stopwatch.Elapsed, timedOut);
        return new ProcessResult(exitCode, output, error, timedOut, stopwatch.Elapsed, ProcessorTimeOf(process));
    }

    private static TimeSpan? ProcessorTimeOf(Process process)
    {
        try
        {
            return process.TotalProcessorTime;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static void RemoveEnvironmentVariables(ProcessStartInfo startInfo, IReadOnlyList<string>? names)
    {
        if (names is null || names.Count == 0)
        {
            return;
        }

        var environment = startInfo.Environment;
        foreach (var key in environment.Keys.ToList())
        {
            var remove = names.Any(name => name.EndsWith('*')
                ? key.StartsWith(name[..^1], StringComparison.OrdinalIgnoreCase)
                : string.Equals(key, name, StringComparison.OrdinalIgnoreCase));
            if (remove)
            {
                environment.Remove(key);
            }
        }
    }

    private void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);

                // Kill is asynchronous: wait (bounded) so that the caller's cleanup does not hit files the process still holds.
                process.WaitForExit(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogDebug(ex, "Process already exited while killing it");
        }
    }

    private static string Quote(string argument) =>
        argument.Length > 300 ? $"<{argument.Length} chars>" : argument.Contains(' ', StringComparison.Ordinal) ? $"\"{argument}\"" : argument;
}
