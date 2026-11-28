using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Infrastructure.FileSystem;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>
/// The log file of one encode: every command line, everything FFmpeg and
/// the helper tools write to stderr (FFmpeg at <c>verbose</c>: stream mapping, the x265 settings, per-part frame statistics) and the
/// app's own steps, with the time. One file per queue entry in the data folder's <c>logs\encodes</c>; a continued encode appends to
/// it. Shared for reading, so the encode monitor can follow it live. Thread-safe; never throws (a log problem must not stop an
/// encode).
/// </summary>
internal sealed class TranscodeLog : IDisposable
{
    private readonly Lock _gate = new();
    private readonly ILogger _logger;
    private TextWriter? _writer;

    private TranscodeLog(TextWriter? writer, ILogger logger)
    {
        _writer = writer;
        _logger = logger;
    }

    /// <summary>Opens (appends to) the log of an encode.</summary>
    /// <param name="fileSystem">Guarded file system.</param>
    /// <param name="path">Log path (data folder).</param>
    /// <param name="logger">Application logger (for problems with the log file itself).</param>
    /// <returns>The log; without a file when it cannot be opened.</returns>
    public static TranscodeLog Open(GuardedFileSystem fileSystem, string path, ILogger logger)
    {
        try
        {
            return new TranscodeLog(fileSystem.AppendTextFile(path), logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogWarning(ex, "The encode log {Path} cannot be written", path);
            return new TranscodeLog(null, logger);
        }
    }

    /// <summary>Writes a step of the app.</summary>
    /// <param name="text">The text.</param>
    public void Step(string text) => Write($"[{Now()}] {text}");

    /// <summary>Writes a section header (a new attempt, a new part).</summary>
    /// <param name="text">The text.</param>
    public void Section(string text) => Write($"{Environment.NewLine}[{Now()}] ===== {text} =====");

    /// <summary>Writes a command line that is about to run.</summary>
    /// <param name="commandLine">The command line.</param>
    public void Command(string commandLine) => Write($"[{Now()}] $ {commandLine}");

    /// <summary>Writes one line of a tool's output.</summary>
    /// <param name="line">The line.</param>
    public void Output(string line) => Write("    " + line);

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private static string Now() => DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private void Write(string line)
    {
        lock (_gate)
        {
            if (_writer is null)
            {
                return;
            }

            try
            {
                _writer.WriteLine(line);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Writing the encode log failed; it is closed");
                _writer.Dispose();
                _writer = null;
            }
        }
    }
}
