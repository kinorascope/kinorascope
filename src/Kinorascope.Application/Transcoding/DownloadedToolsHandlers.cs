using Microsoft.Extensions.Logging;
using Kinorascope.Application.Bitrate;
using Kinorascope.Application.Health;
using Kinorascope.Application.Jobs;

namespace Kinorascope.Application.Transcoding;

/// <summary>One folder of the data folder's <c>tools</c> (a downloaded helper tool, one folder per version).</summary>
/// <param name="Path">Absolute path of the folder.</param>
/// <param name="Name">Folder name, e.g. <c>ffmpeg-9.1</c>.</param>
/// <param name="Tool">The tool it belongs to by its name, or <see langword="null"/> for a folder the app did not name.</param>
/// <param name="Bytes">Size of everything in it.</param>
/// <param name="LastWriteUtc">Latest write inside it.</param>
public sealed record DownloadedToolFolder(string Path, string Name, HelperTool? Tool, long Bytes, DateTime LastWriteUtc);

/// <summary>The data folder's <c>tools</c>: what was downloaded there, and the removal of a folder the user confirmed.</summary>
public interface IDownloadedToolStore
{
    /// <summary>Lists the folders directly in the tools folder with their sizes (none when the folder does not exist).</summary>
    /// <returns>The folders, by name.</returns>
    IReadOnlyList<DownloadedToolFolder> List();

    /// <summary>Removes one folder of the tools folder (its path must lie directly inside it).</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The bytes freed.</returns>
    long Remove(DownloadedToolFolder folder);
}

/// <summary>Work that runs the helper tools (FFmpeg, FFprobe, mkvmerge …) — while one runs, the downloaded tools stay.</summary>
public enum ToolUse
{
    /// <summary>The encode queue runs.</summary>
    Encode = 0,

    /// <summary><em>Analyse &amp; suggest</em> runs.</summary>
    EncodeAnalysis = 1,

    /// <summary>An analysis job runs (frame capture, metrics).</summary>
    AnalysisJob = 2,

    /// <summary>A file health check runs.</summary>
    HealthCheck = 3,

    /// <summary>A bitrate &amp; sound measurement runs.</summary>
    BitrateMeasure = 4,
}

/// <summary>Tells which work that runs the helper tools is running now.</summary>
public interface IToolUseMonitor
{
    /// <summary>Returns the work running now.</summary>
    /// <returns>The kinds of work, empty when none runs.</returns>
    IReadOnlyList<ToolUse> Current();
}

/// <summary>Pure: which running work keeps the downloaded tools in use.</summary>
public static class ToolUsePolicy
{
    /// <summary>Lists the work that runs, in a fixed order.</summary>
    /// <param name="encodeQueue">The encode queue runs.</param>
    /// <param name="encodeAnalysis"><em>Analyse &amp; suggest</em> runs.</param>
    /// <param name="analysisJob">An analysis job runs.</param>
    /// <param name="healthCheck">A health check runs.</param>
    /// <param name="bitrate">A bitrate measurement runs or waits.</param>
    /// <returns>The work running, empty when none.</returns>
    public static IReadOnlyList<ToolUse> InUse(bool encodeQueue, bool encodeAnalysis, bool analysisJob, bool healthCheck, bool bitrate)
    {
        var uses = new List<ToolUse>();
        if (encodeQueue)
        {
            uses.Add(ToolUse.Encode);
        }

        if (encodeAnalysis)
        {
            uses.Add(ToolUse.EncodeAnalysis);
        }

        if (analysisJob)
        {
            uses.Add(ToolUse.AnalysisJob);
        }

        if (healthCheck)
        {
            uses.Add(ToolUse.HealthCheck);
        }

        if (bitrate)
        {
            uses.Add(ToolUse.BitrateMeasure);
        }

        return uses;
    }
}

/// <summary>The running work, read from the runners of this process.</summary>
/// <param name="queue">The encode queue.</param>
/// <param name="suggest">The analysis line of <em>Analyse &amp; suggest</em>.</param>
/// <param name="jobs">The analysis job runner.</param>
/// <param name="bitrate">The bitrate measuring line.</param>
/// <param name="health">The running health checks.</param>
public sealed class ToolUseMonitor(TranscodeQueueRunner queue, TranscodeSuggestRunner suggest, JobRunner jobs, BitrateMeasureRunner bitrate, HealthCheckActivity health)
    : IToolUseMonitor
{
    /// <inheritdoc />
    public IReadOnlyList<ToolUse> Current() =>
        ToolUsePolicy.InUse(queue.IsRunning, suggest.Snapshot.IsRunning, jobs.IsRunning, health.IsRunning, bitrate.Snapshot.IsRunning);
}

/// <summary>What the tools folder holds and what runs now (Settings → Media tools → <em>Remove downloaded tools…</em>).</summary>
/// <param name="Folders">The folders of the tools folder.</param>
/// <param name="InUse">The work running now; while any runs nothing is removed.</param>
public sealed record DownloadedToolsView(IReadOnlyList<DownloadedToolFolder> Folders, IReadOnlyList<ToolUse> InUse)
{
    /// <summary>Gets the size of every folder.</summary>
    public long TotalBytes => Folders.Sum(folder => folder.Bytes);
}

/// <summary>Removes the folders of the tools folder the user confirmed.</summary>
/// <param name="Paths">Exactly the paths of the list the user saw.</param>
public sealed record RemoveDownloadedToolsCommand(IReadOnlyCollection<string> Paths);

/// <summary>What a removal of downloaded tools did.</summary>
/// <param name="Removed">Folders removed.</param>
/// <param name="BytesFreed">Bytes freed.</param>
/// <param name="NotRemoved">Names of confirmed folders that could not be removed (a file in use or locked).</param>
/// <param name="RefusedFor">The running work that stopped the removal (nothing removed), empty when it ran.</param>
public sealed record ToolRemovalReport(int Removed, long BytesFreed, IReadOnlyList<string> NotRemoved, IReadOnlyList<ToolUse> RefusedFor);

/// <summary>Lists the tools folder and the running work.</summary>
/// <param name="store">The tools folder.</param>
/// <param name="monitor">The running work.</param>
public sealed class ListDownloadedToolsHandler(IDownloadedToolStore store, IToolUseMonitor monitor)
{
    /// <summary>Lists.</summary>
    /// <returns>The view.</returns>
    public DownloadedToolsView Handle() => new(store.List(), monitor.Current());
}

/// <summary>
/// Removes the downloaded tools the user confirmed: refused while an encode, an analysis, a health check or a bitrate measurement runs
/// (a tool could be running); otherwise only the folders of the list he saw that are still there, each removal logged.
/// </summary>
/// <param name="store">The tools folder.</param>
/// <param name="monitor">The running work.</param>
/// <param name="logger">Logger.</param>
public sealed class RemoveDownloadedToolsHandler(IDownloadedToolStore store, IToolUseMonitor monitor, ILogger<RemoveDownloadedToolsHandler> logger)
{
    /// <summary>Removes.</summary>
    /// <param name="command">The confirmed list.</param>
    /// <returns>What was removed, or why nothing was.</returns>
    public ToolRemovalReport Handle(RemoveDownloadedToolsCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var running = monitor.Current();
        if (running.Count > 0)
        {
            logger.LogWarning("Removing downloaded tools refused: {Running} is running ({Confirmed} confirmed folder(s) kept)", string.Join(", ", running), command.Paths.Count);
            return new ToolRemovalReport(0, 0, [], running);
        }

        var confirmed = new HashSet<string>(command.Paths, StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        var freed = 0L;
        var notRemoved = new List<string>();
        foreach (var folder in store.List().Where(folder => confirmed.Contains(folder.Path)))
        {
            try
            {
                freed += store.Remove(folder);
                removed++;
                logger.LogInformation("Removed the downloaded tool folder {Path} ({Tool}, {Megabytes:0.0} MB) — confirmed by the user", folder.Path,
                    folder.Tool?.ToString() ?? "unknown", folder.Bytes / 1e6);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notRemoved.Add(folder.Name);
                logger.LogWarning(ex, "The downloaded tool folder {Path} could not be removed (in use or locked)", folder.Path);
            }
        }

        logger.LogInformation("Downloaded tools removed by the user (Settings → Media tools): {Removed} of {Confirmed} confirmed folder(s), {Megabytes:0.0} MB freed",
            removed, confirmed.Count, freed / 1e6);
        return new ToolRemovalReport(removed, freed, notRemoved, []);
    }
}
