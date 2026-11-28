using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Bitrate;
using Kinorascope.Domain.Bitrate;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media.Capture;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Bitrate;

/// <summary>
/// Measures a file's bitrate and sound over time: one FFmpeg run reads the
/// file once — the video stream copied into <c>framecrc</c> (every packet's time, size and key flag, nothing decoded) and each chosen audio
/// track downmixed to stereo (mono stays mono) through <c>ebur128=metadata=1</c> (momentary loudness every 0.1 s, printed by
/// <c>ametadata</c>). The outputs go to the data folder's <c>temp\bitrate\…</c> (relative names — a drive letter breaks a filter
/// argument) and are removed afterwards. Ranges of frames are read with FFprobe's <c>-read_intervals</c>; a picture of a moment with a
/// fast seek (HDR tonemapped). Only reads the file.
/// </summary>
/// <param name="locator">FFmpeg / FFprobe.</param>
/// <param name="runner">Short process runs.</param>
/// <param name="dataFolder">Data folder (temporary files).</param>
/// <param name="fileSystem">Guarded file system (the data folder's temporary files only).</param>
/// <param name="logger">Logger.</param>
public sealed class FfmpegBitrateProfiler(
    FfmpegToolLocator locator, ExternalProcessRunner runner, IDataFolder dataFolder, GuardedFileSystem fileSystem, ILogger<FfmpegBitrateProfiler> logger)
    : IBitrateProfiler
{
    private const long NoPts = long.MinValue;
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(90);

    /// <inheritdoc />
    public async Task<BitrateFileFacts> ReadFactsAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureExists(path);
        var ffprobe = locator.FindFfprobe() ?? throw new InvalidOperationException("ffprobe.exe was not found (PATH or Settings → Media tools).");
        var result = await runner.RunAsync(new ProcessRequest(ffprobe,
            ["-v", "error", "-of", "json", "-show_entries",
             "format=duration:stream=index,codec_type,codec_name,width,height,r_frame_rate,avg_frame_rate,channels,color_transfer:stream_disposition=default,attached_pic:stream_tags=language,title",
             path], dataFolder.TempRoot, ShortTimeout), null, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded && string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            throw new InvalidOperationException("FFprobe could not read the file: " + FirstLine(result.StandardError));
        }

        return ParseFacts(result.StandardOutput);
    }

    /// <inheritdoc />
    public async Task<BitrateMeasurement> MeasureAsync(BitrateMeasureRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExists(request.Path);
        var ffmpeg = locator.FindFfmpeg() ?? throw new InvalidOperationException("ffmpeg.exe was not found (PATH or Settings → Media tools).");
        if (!request.Video && request.AudioIndexes.Count == 0)
        {
            return new BitrateMeasurement(MeasuredFrames.Empty, [], TimeSpan.Zero);
        }

        var work = Path.Combine(dataFolder.TempRoot, "bitrate", Guid.NewGuid().ToString("N"));
        fileSystem.CreateDirectory(work);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var arguments = MeasureArguments(request);
            var duration = request.Facts.DurationSeconds;
            using var process = LongRunningProcess.Start(new LongProcessRequest(ffmpeg, arguments, work), line =>
            {
                if (duration > 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal)
                    && long.TryParse(line.AsSpan("out_time_us=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var micros) && micros > 0)
                {
                    progress?.Report(Math.Clamp(micros / 1e6 / duration, 0, 1));
                }
            }, logger);
            var exit = await process.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (exit != 0)
            {
                throw new InvalidOperationException("FFmpeg could not read the file: " + string.Join(" ", process.StandardErrorTail().TakeLast(3)));
            }

            var frames = request.Video ? ParseFramecrc(File.ReadLines(Path.Combine(work, "packets.txt")), request.Facts.FrameRate) : MeasuredFrames.Empty;
            var loudness = request.AudioIndexes
                .Select(index => new MeasuredLoudness(index, ParseMomentary(File.ReadLines(Path.Combine(work, LoudnessFile(index))))))
                .ToList();
            progress?.Report(1);
            stopwatch.Stop();
            logger.LogDebug("Measured {Path}: {Frames} frames, {Tracks} track(s) in {Elapsed}", request.Path, frames.Count, loudness.Count, stopwatch.Elapsed);
            return new BitrateMeasurement(frames, loudness, stopwatch.Elapsed);
        }
        finally
        {
            try
            {
                fileSystem.DeleteDirectoryIfExists(work);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The temporary folder {Folder} could not be removed", work);
            }
        }
    }

    /// <inheritdoc />
    public async Task<FrameWindow> ReadFramesAsync(BitrateFrameRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExists(request.Path);
        var ffprobe = locator.FindFfprobe() ?? throw new InvalidOperationException("ffprobe.exe was not found (PATH or Settings → Media tools).");
        var from = Math.Max(0, request.StartSeconds + request.From - 1);
        var to = request.StartSeconds + request.To + 0.5;
        var result = await runner.RunAsync(new ProcessRequest(ffprobe,
            ["-v", "error", "-select_streams", request.VideoStreamIndex.ToString(CultureInfo.InvariantCulture),
             "-read_intervals", string.Create(CultureInfo.InvariantCulture, $"{from:0.###}%{to:0.###}"),
             "-show_entries", "packet=pts_time,dts_time,size,flags", "-of", "csv=p=0", request.Path], dataFolder.TempRoot, ShortTimeout), null, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("FFprobe could not read the frames: " + FirstLine(result.StandardError));
        }

        return ParsePacketWindow(result.StandardOutput.Split('\n'), request);
    }

    /// <inheritdoc />
    public async Task<string?> GrabPictureAsync(BitratePictureRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!File.Exists(request.Path))
        {
            return null;
        }

        var ffmpeg = locator.FindFfmpeg() ?? throw new InvalidOperationException("ffmpeg.exe was not found (PATH or Settings → Media tools).");
        var folder = Path.Combine(dataFolder.TempRoot, "bitrate", "pictures");
        fileSystem.CreateDirectory(folder);
        var key = string.Create(CultureInfo.InvariantCulture, $"{request.Path.ToUpperInvariant()}|{request.Seconds:0.0}|{request.Width}").GetHashCode(StringComparison.Ordinal);
        var name = string.Create(CultureInfo.InvariantCulture, $"{(uint)key:x8}.jpg");
        var output = Path.Combine(folder, name);
        if (File.Exists(output))
        {
            return output;
        }

        var seconds = Math.Max(0, request.StartSeconds + request.Seconds);
        var filter = request.IsHdr ? FfmpegCapturePlan.ZscaleHableChain + "," : string.Empty;
        filter += string.Create(CultureInfo.InvariantCulture, $"scale={request.Width}:-2");
        fileSystem.PrepareExternalOutput(output);
        var result = await runner.RunAsync(new ProcessRequest(ffmpeg,
            ["-nostdin", "-hide_banner", "-v", "error", "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", request.Path,
             "-map", "0:" + request.VideoStreamIndex.ToString(CultureInfo.InvariantCulture), "-an", "-sn", "-dn", "-frames:v", "1",
             "-vf", filter, "-q:v", "4", "-y", name], folder, ShortTimeout), null, cancellationToken).ConfigureAwait(false);
        return result.Succeeded && File.Exists(output) ? output : null;
    }

    /// <summary>Returns the measurement's FFmpeg arguments (relative output names — run in the work folder).</summary>
    /// <param name="request">What to read.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> MeasureArguments(BitrateMeasureRequest request)
    {
        var arguments = new List<string> { "-nostdin", "-hide_banner", "-v", "error", "-nostats", "-progress", "pipe:1", "-i", request.Path };
        if (request.Video)
        {
            arguments.AddRange(["-map", "0:" + request.Facts.VideoStreamIndex.ToString(CultureInfo.InvariantCulture), "-c", "copy", "-f", "framecrc", "packets.txt"]);
        }

        foreach (var index in request.AudioIndexes)
        {
            arguments.AddRange(["-map", "0:a:" + index.ToString(CultureInfo.InvariantCulture),
                "-af", $"aformat=channel_layouts=stereo|mono,ebur128=metadata=1,ametadata=mode=print:key=lavfi.r128.M:file={LoudnessFile(index)}",
                "-f", "null", "-"]);
        }

        return arguments;
    }

    /// <summary>Reads FFprobe's JSON of the streams (pure; tested).</summary>
    /// <param name="json">FFprobe's output.</param>
    /// <returns>The facts.</returns>
    /// <exception cref="InvalidOperationException">The file has no video stream.</exception>
    internal static BitrateFileFacts ParseFacts(string json)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        var root = document.RootElement;
        double duration = 0;
        if (root.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var d))
        {
            double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
        }

        int? video = null;
        string? codec = null;
        int width = 0, height = 0;
        double frameRate = 0;
        var hdr = false;
        var audio = new List<AudioTrackInfo>();
        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var type = Text(stream, "codec_type");
                var index = stream.TryGetProperty("index", out var i) ? i.GetInt32() : 0;
                var disposition = stream.TryGetProperty("disposition", out var disp) ? disp : default;
                var isDefault = disposition.ValueKind == JsonValueKind.Object && disposition.TryGetProperty("default", out var def) && def.GetInt32() == 1;
                var attached = disposition.ValueKind == JsonValueKind.Object && disposition.TryGetProperty("attached_pic", out var pic) && pic.GetInt32() == 1;
                if (type == "video" && !attached && video is null)
                {
                    video = index;
                    codec = Text(stream, "codec_name");
                    width = stream.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                    height = stream.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                    frameRate = Rate(Text(stream, "avg_frame_rate")) is { } average and > 0 and < 240 ? average : Rate(Text(stream, "r_frame_rate")) ?? 0;
                    hdr = Text(stream, "color_transfer") is "smpte2084" or "arib-std-b67";
                }
                else if (type == "audio")
                {
                    var tags = stream.TryGetProperty("tags", out var t) ? t : default;
                    audio.Add(new AudioTrackInfo(audio.Count, index, Tag(tags, "language"), Tag(tags, "title"), Text(stream, "codec_name"),
                        stream.TryGetProperty("channels", out var c) ? c.GetInt32() : 0, isDefault));
                }
            }
        }

        if (video is null)
        {
            throw new InvalidOperationException("The file has no video stream.");
        }

        return new BitrateFileFacts(video.Value, codec, width, height, frameRate, duration, hdr, audio);
    }

    /// <summary>Reads the <c>framecrc</c> lines of the video (pure; tested): presentation order, times from the first frame.</summary>
    /// <param name="lines">The lines.</param>
    /// <param name="frameRate">The nominal frame rate.</param>
    /// <returns>The frames.</returns>
    internal static MeasuredFrames ParseFramecrc(IEnumerable<string> lines, double frameRate)
    {
        var timeBase = 1 / 1000.0;
        var packets = new List<(double Time, int Size, bool Key)>();
        double? previous = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("#tb 0:", StringComparison.Ordinal))
            {
                var parts = line["#tb 0:".Length..].Trim().Split('/');
                if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) && denominator > 0)
                {
                    timeBase = numerator / denominator;
                }

                continue;
            }

            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length < 5 || fields[0] != "0"
                || !long.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var dts)
                || !long.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pts)
                || !int.TryParse(fields[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
            {
                continue;
            }

            var key = true;
            foreach (var field in fields.Skip(6))
            {
                if (field.StartsWith("F=0x", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(field.AsSpan(4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags))
                {
                    key = (flags & 1) == 1;
                }
            }

            var stamp = pts != NoPts ? pts : dts;
            double time = stamp != NoPts ? stamp * timeBase : (previous ?? 0) + (frameRate > 0 ? 1 / frameRate : 0.04);
            previous = time;
            packets.Add((time, size, key));
        }

        if (packets.Count == 0)
        {
            return new MeasuredFrames(frameRate, 0, [], [], []);
        }

        packets.Sort((a, b) => a.Time.CompareTo(b.Time));
        var start = packets[0].Time;
        return new MeasuredFrames(frameRate, start, [.. packets.Select(p => Math.Max(0, p.Time - start))], [.. packets.Select(p => p.Size)], [.. packets.Select(p => p.Key)]);
    }

    /// <summary>Reads the momentary loudness printed by <c>ametadata</c> (pure; tested): a non-number (<c>-inf</c>, <c>nan</c>) is silence.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>One byte per 0.1 s.</returns>
    internal static IReadOnlyList<byte> ParseMomentary(IEnumerable<string> lines)
    {
        const string Key = "lavfi.r128.M=";
        var values = new List<byte>();
        foreach (var line in lines)
        {
            if (!line.StartsWith(Key, StringComparison.Ordinal))
            {
                continue;
            }

            values.Add(double.TryParse(line.AsSpan(Key.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out var lufs)
                ? LoudnessScale.ToByte(lufs)
                : LoudnessScale.Silence);
        }

        return values;
    }

    /// <summary>Reads FFprobe's packets of a range (pure; tested): <c>pts_time,dts_time,size,flags</c>, kept from the range's start.</summary>
    /// <param name="lines">The lines.</param>
    /// <param name="request">The range.</param>
    /// <returns>The frames.</returns>
    internal static FrameWindow ParsePacketWindow(IEnumerable<string> lines, BitrateFrameRequest request)
    {
        var packets = new List<(double Time, int Size, bool Key)>();
        foreach (var raw in lines)
        {
            var fields = raw.Trim().Split(',');
            if (fields.Length < 4 || !int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
            {
                continue;
            }

            var stamp = double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var pts) ? pts
                : double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var dts) ? dts : double.NaN;
            if (double.IsNaN(stamp))
            {
                continue;
            }

            var time = stamp - request.StartSeconds;
            if (time >= request.From - 1e-6 && time < request.To)
            {
                packets.Add((time, size, fields[3].Contains('K', StringComparison.Ordinal)));
            }
        }

        packets.Sort((a, b) => a.Time.CompareTo(b.Time));
        return new FrameWindow(request.From, request.To, [.. packets.Select(p => p.Time)], [.. packets.Select(p => p.Size)], [.. packets.Select(p => p.Key)], request.FirstNumber);
    }

    private static string LoudnessFile(int index) => string.Create(CultureInfo.InvariantCulture, $"loud-{index}.txt");

    private static void EnsureExists(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The file is gone — run Sync libraries.", path);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Tag(JsonElement tags, string name)
    {
        if (tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in tags.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }
        }

        return null;
    }

    private static double? Rate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) && denominator > 0)
        {
            return numerator / denominator;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static string FirstLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "no message";
}
