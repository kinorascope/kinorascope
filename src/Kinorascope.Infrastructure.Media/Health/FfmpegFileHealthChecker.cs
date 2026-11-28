using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Health;
using Kinorascope.Domain.Health;
using Kinorascope.Infrastructure.Media.Transcoding;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Health;

/// <summary>
/// The health check of one file: the container's structure and the
/// zero-filled blocks (a few reads), FFprobe's streams and their ends (the last 120 s), six decode samples of 4 s with the first audio
/// measured (EBU R128 loudness, the L−R difference's peak), and on request the whole file decoded. FFmpeg's messages go through
/// <see cref="DecodeLogPolicy"/>. Only reads the file.
/// </summary>
/// <param name="locator">FFmpeg / FFprobe.</param>
/// <param name="runner">Process runner (short runs).</param>
/// <param name="dataFolder">Data folder (working directory).</param>
/// <param name="logger">Logger.</param>
public sealed partial class FfmpegFileHealthChecker(FfmpegToolLocator locator, ExternalProcessRunner runner, IDataFolder dataFolder, ILogger<FfmpegFileHealthChecker> logger)
    : IFileHealthChecker
{
    /// <summary>Decode samples per file.</summary>
    public const int Windows = 6;

    /// <summary>Length of one sample.</summary>
    public const double WindowSeconds = 4;

    /// <summary>The stream ends are read from this many seconds before the end.</summary>
    public const double TailSeconds = 120;

    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(120);

    /// <inheritdoc />
    public async Task<HealthMeasurement> CheckAsync(HealthCheckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ffmpeg = locator.FindFfmpeg() ?? throw new InvalidOperationException("ffmpeg.exe was not found (PATH or Settings → Media tools).");
        var ffprobe = locator.FindFfprobe() ?? throw new InvalidOperationException("ffprobe.exe was not found (PATH or Settings → Media tools).");
        if (!File.Exists(request.Path))
        {
            throw new FileNotFoundException("The file is gone — run Sync libraries.", request.Path);
        }

        var container = ContainerStructureReader.Read(request.Path);
        var zeros = ZeroBlockSampler.Scan(request.Path);
        var extension = Path.GetExtension(request.Path).TrimStart('.').ToLowerInvariant();
        if (container.Kind == ContainerKind.Zeros)
        {
            return new HealthMeasurement(extension, container, zeros, null, [], false, 0, request.ExpectedMinutes, request.IsEpisode, request.Level);
        }

        var streams = await StreamsAsync(ffprobe, request.Path, cancellationToken).ConfigureAwait(false);
        var ends = streams.Duration is { } duration and > 0
            ? await EndsAsync(ffprobe, request.Path, duration, streams, cancellationToken).ConfigureAwait(false)
            : null;
        var windows = streams.Duration is { } length and > 0 && streams.VideoIndex is not null
            ? await DecodeSamplesAsync(ffmpeg, request.Path, length, streams.AudioChannels, cancellationToken).ConfigureAwait(false)
            : [];
        int? fullErrors = null;
        double? firstAt = null;
        string? firstError = null;
        if (request.Level == HealthCheckLevel.Full && streams.VideoIndex is not null)
        {
            (fullErrors, firstAt, firstError) = await FullDecodeAsync(ffmpeg, request.Path, cancellationToken).ConfigureAwait(false);
        }

        return new HealthMeasurement(extension, container, zeros, ends, windows, streams.VideoIndex is not null, streams.AudioChannels,
            request.ExpectedMinutes, request.IsEpisode, request.Level, fullErrors, firstAt, firstError, streams.AudioError);
    }

    /// <summary>Reads the loudness and the left − right peak of one window's FFmpeg output (pure; tested).</summary>
    /// <param name="stderr">FFmpeg's error output with the <c>ebur128</c> summary and <c>volumedetect</c>.</param>
    /// <returns>Integrated loudness (LUFS) and the peak (dB).</returns>
    internal static (double? Loudness, double? Peak) ParseAudio(string stderr)
    {
        double? loudness = null;
        foreach (Match match in Integrated().Matches(stderr ?? string.Empty))
        {
            loudness = match.Groups["v"].Value == "-inf" ? -70 : double.Parse(match.Groups["v"].Value, CultureInfo.InvariantCulture);
        }

        double? peak = null;
        foreach (Match match in MaxVolume().Matches(stderr ?? string.Empty))
        {
            peak = match.Groups["v"].Value == "-inf" ? -91 : double.Parse(match.Groups["v"].Value, CultureInfo.InvariantCulture);
        }

        return (loudness, peak);
    }

    /// <summary>Reads FFprobe's packets of the end of a file: the last end of the first video and audio stream (pure; tested).</summary>
    /// <param name="json">FFprobe JSON with <c>packets</c>.</param>
    /// <param name="videoIndex">The first video stream.</param>
    /// <param name="audioIndex">The first audio stream.</param>
    /// <returns>Their ends in seconds.</returns>
    internal static (double? Video, double? Audio) ParseEnds(string json, int? videoIndex, int? audioIndex)
    {
        double? video = null, audio = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        }
        catch (JsonException)
        {
            // FFprobe stops with an unfinished JSON when a stream's decoder cannot be opened.
            return (null, null);
        }

        using var _ = document;
        if (!document.RootElement.TryGetProperty("packets", out var packets))
        {
            return (null, null);
        }

        foreach (var packet in packets.EnumerateArray())
        {
            if (!packet.TryGetProperty("stream_index", out var indexElement) || Seconds(packet, "pts_time") is not { } pts)
            {
                continue;
            }

            var end = pts + (Seconds(packet, "duration_time") ?? 0);
            var index = indexElement.GetInt32();
            if (index == videoIndex)
            {
                video = Math.Max(video ?? 0, end);
            }
            else if (index == audioIndex)
            {
                audio = Math.Max(audio ?? 0, end);
            }
        }

        return (video, audio);
    }

    private static double? Seconds(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : null;

    /// <summary>Reads FFprobe's JSON of the streams (pure; tested), or <see langword="null"/> when it is not whole JSON.</summary>
    /// <param name="json">FFprobe JSON with <c>format</c> and <c>streams</c>.</param>
    /// <returns>The streams, or <see langword="null"/>.</returns>
    internal static StreamFacts? ParseStreamsJson(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            double? duration = root.TryGetProperty("format", out var format) ? Seconds(format, "duration") : null;
            int? video = null, audio = null;
            var channels = 0;
            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    var type = stream.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                    var cover = stream.TryGetProperty("disposition", out var d) && d.TryGetProperty("attached_pic", out var pic) && pic.GetInt32() == 1;
                    var index = stream.TryGetProperty("index", out var i) ? i.GetInt32() : -1;
                    if (type == "video" && !cover && video is null)
                    {
                        video = index;
                    }
                    else if (type == "audio" && audio is null)
                    {
                        audio = index;
                        channels = stream.TryGetProperty("channels", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 2;
                    }
                }
            }

            return new StreamFacts(duration, video, audio, channels);
        }
    }

    /// <summary>
    /// Reads FFprobe's plain report (<c>ffprobe -hide_banner</c>) when its JSON fails (pure; tested): FFprobe stops with an unfinished
    /// JSON when it cannot open one stream's decoder (an Ogg file with a Vorbis track whose headers are missing — <c>{</c>
    /// and exit 1; a check of thousands of files once stopped on it). The report still names the duration and the streams; a decoder
    /// that cannot be opened on the first audio track becomes its <see cref="StreamFacts.AudioError"/>.
    /// </summary>
    /// <param name="report">FFprobe's error output.</param>
    /// <returns>The streams.</returns>
    internal static StreamFacts ParseStreamsReport(string report)
    {
        report ??= string.Empty;
        double? duration = null;
        if (ReportDuration().Match(report) is { Success: true } d)
        {
            duration = (int.Parse(d.Groups["h"].Value, CultureInfo.InvariantCulture) * 3600) + (int.Parse(d.Groups["m"].Value, CultureInfo.InvariantCulture) * 60) +
                double.Parse(d.Groups["s"].Value, CultureInfo.InvariantCulture);
        }

        int? video = null, audio = null;
        var channels = 0;
        string? codec = null;
        foreach (Match stream in ReportStream().Matches(report))
        {
            var index = int.Parse(stream.Groups["i"].Value, CultureInfo.InvariantCulture);
            var rest = stream.Groups["rest"].Value;
            if (stream.Groups["type"].Value == "Video" && video is null && !rest.Contains("(attached pic)", StringComparison.Ordinal))
            {
                video = index;
            }
            else if (stream.Groups["type"].Value == "Audio" && audio is null)
            {
                audio = index;
                codec = stream.Groups["codec"].Value;
                channels = ReportChannels(rest);
            }
        }

        string? audioError = null;
        if (audio is { } a && (channels == 0 || report.Contains($"input stream {a}", StringComparison.Ordinal) ||
            report.Contains($"parameters for stream {a} ", StringComparison.Ordinal)))
        {
            var message = ReportMessage().Matches(report).FirstOrDefault(m => m.Groups["codec"].Value == codec)?.Groups["text"].Value.Trim();
            audioError = string.IsNullOrEmpty(message) ? $"{codec}: the decoder cannot be opened" : $"{codec}: {message.TrimEnd('.')}";
            channels = 0;
        }

        return new StreamFacts(duration, video, audio, channels, audioError);
    }

    private static int ReportChannels(string rest)
    {
        if (ReportChannelCount().Match(rest) is { Success: true } count)
        {
            return int.Parse(count.Groups["n"].Value, CultureInfo.InvariantCulture);
        }

        if (ReportLayout().Match(rest) is { Success: true } layout)
        {
            return int.Parse(layout.Groups["a"].Value, CultureInfo.InvariantCulture) + int.Parse(layout.Groups["b"].Value, CultureInfo.InvariantCulture);
        }

        return rest.Contains(", mono", StringComparison.Ordinal) ? 1 : 2;
    }

    private async Task<StreamFacts> StreamsAsync(string ffprobe, string path, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(new ProcessRequest(ffprobe,
            ["-v", "error", "-of", "json", "-show_entries", "format=duration:stream=index,codec_type,channels:stream_disposition=attached_pic", path],
            dataFolder.TempRoot, ShortTimeout), null, cancellationToken).ConfigureAwait(false);
        if (result.TimedOut)
        {
            throw new TimeoutException($"ffprobe did not answer within {ShortTimeout.TotalSeconds:0} s.");
        }

        if (ParseStreamsJson(result.StandardOutput) is { } parsed)
        {
            return parsed;
        }

        var report = await runner.RunAsync(new ProcessRequest(ffprobe, ["-hide_banner", path], dataFolder.TempRoot, ShortTimeout), null, cancellationToken)
            .ConfigureAwait(false);
        var facts = ParseStreamsReport(report.StandardError);
        logger.LogInformation("FFprobe could not describe {Path} as JSON ({Error}); read its report instead: audio {Audio}", path,
            result.StandardError.Trim().ReplaceLineEndings(" | "), facts.AudioError ?? "readable");
        return facts;
    }

    private async Task<StreamEnds> EndsAsync(string ffprobe, string path, double duration, StreamFacts streams, CancellationToken cancellationToken)
    {
        // A closed interval reaching a minute past the stated end: FFprobe 9.1 returned no packets for an open one
        // (START%) in about a fifth of the runs — exit 0, nothing on stderr — and the stream-end check was skipped.
        var start = Math.Max(0, duration - TailSeconds);
        var interval = string.Create(CultureInfo.InvariantCulture, $"{start:0.###}%+{TailSeconds + 60:0}");
        (double? Video, double? Audio) ends = (null, null);
        for (var attempt = 1; attempt <= 2 && ends is (null, null); attempt++)
        {
            var result = await runner.RunAsync(new ProcessRequest(ffprobe,
                ["-v", "error", "-of", "json", "-read_intervals", interval, "-show_entries", "packet=stream_index,pts_time,duration_time", path],
                dataFolder.TempRoot, ShortTimeout), null, cancellationToken).ConfigureAwait(false);
            if (result.TimedOut)
            {
                break;
            }

            ends = ParseEnds(result.StandardOutput, streams.VideoIndex, streams.AudioIndex);
            if (ends is (null, null) && attempt == 1)
            {
                logger.LogDebug("FFprobe gave no packets of the last {Seconds} s of {Path}; reading them once more", TailSeconds, path);
            }
        }

        return new StreamEnds(duration, ends.Video, ends.Audio);
    }

    private async Task<IReadOnlyList<DecodeWindow>> DecodeSamplesAsync(string ffmpeg, string path, double duration, int audioChannels, CancellationToken cancellationToken)
    {
        var windows = new List<DecodeWindow>();
        for (var i = 0; i < Windows; i++)
        {
            var at = Math.Max(0, (duration * (i + 0.5) / Windows) - (WindowSeconds / 2));
            List<string> args = ["-hide_banner", "-nostdin", "-ss", at.ToString("0.###", CultureInfo.InvariantCulture), "-i", path, "-t", WindowSeconds.ToString(CultureInfo.InvariantCulture)];
            if (audioChannels >= 2)
            {
                args.AddRange(["-filter_complex", "[0:a:0]asplit=2[a][b];[a]ebur128=peak=true[x];[b]pan=mono|c0=c0-c1,volumedetect[y]", "-map", "[x]", "-map", "[y]"]);
            }
            else if (audioChannels == 1)
            {
                args.AddRange(["-filter_complex", "[0:a:0]ebur128=peak=true[x]", "-map", "[x]"]);
            }

            args.AddRange(["-map", "0:v:0", "-f", "null", "-"]);
            var result = await runner.RunAsync(new ProcessRequest(ffmpeg, args, dataFolder.TempRoot, ShortTimeout), null, cancellationToken).ConfigureAwait(false);
            if (result.TimedOut)
            {
                logger.LogWarning("A decode sample of {Path} at {At:0} s did not finish in time", path, at);
                windows.Add(new DecodeWindow(at, 1, "the sample did not finish in time"));
                continue;
            }

            var (errors, first) = DecodeLogPolicy.Count(result.StandardError);
            var (loudness, peak) = audioChannels > 0 ? ParseAudio(result.StandardError) : (null, null);
            windows.Add(new DecodeWindow(at, errors, first, loudness, audioChannels >= 2 ? peak : null));
        }

        return windows;
    }

    private async Task<(int Errors, double? FirstAt, string? First)> FullDecodeAsync(string ffmpeg, string path, CancellationToken cancellationToken)
    {
        var parser = new FfmpegProgressParser();
        var gate = new Lock();
        var position = TimeSpan.Zero;
        var errors = 0;
        double? firstAt = null;
        string? first = null;
        using (var process = LongRunningProcess.Start(
            new LongProcessRequest(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-nostats", "-progress", "pipe:1", "-i", path, "-map", "0:v:0", "-map", "0:a:0?", "-f", "null", "-"],
                dataFolder.TempRoot),
            line =>
            {
                if (parser.Feed(line) is { } block)
                {
                    lock (gate)
                    {
                        position = block.OutTime;
                    }
                }
            },
            logger,
            line =>
            {
                if (!DecodeLogPolicy.IsRealError(line))
                {
                    return;
                }

                lock (gate)
                {
                    errors++;
                    if (first is null)
                    {
                        first = DecodeLogPolicy.Count(line).First;
                        firstAt = position.TotalSeconds;
                    }
                }
            }))
        {
            await process.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        lock (gate)
        {
            return (errors, firstAt, first);
        }
    }

    [GeneratedRegex(@"\bI:\s+(?<v>-?[\d.]+|-inf) LUFS", RegexOptions.CultureInvariant)]
    private static partial Regex Integrated();

    [GeneratedRegex(@"max_volume: (?<v>-?[\d.]+|-inf) dB", RegexOptions.CultureInvariant)]
    private static partial Regex MaxVolume();

    [GeneratedRegex(@"Duration: (?<h>\d+):(?<m>\d\d):(?<s>\d\d(?:\.\d+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex ReportDuration();

    [GeneratedRegex(@"Stream #\d+:(?<i>\d+)[^:]*: (?<type>Video|Audio): (?<codec>[A-Za-z0-9_]+)(?<rest>[^\r\n]*)", RegexOptions.CultureInvariant)]
    private static partial Regex ReportStream();

    [GeneratedRegex(@"(?<n>\d+) channels", RegexOptions.CultureInvariant)]
    private static partial Regex ReportChannelCount();

    [GeneratedRegex(@", (?<a>\d)\.(?<b>\d)(?:\(|,|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ReportLayout();

    [GeneratedRegex(@"^\[(?<codec>[A-Za-z0-9_]+) @ [0-9a-fA-Fx]+\] (?<text>[^\r\n]+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ReportMessage();

    /// <summary>What FFprobe says of a file's streams.</summary>
    /// <param name="Duration">The container's duration.</param>
    /// <param name="VideoIndex">The first video stream (not a cover picture).</param>
    /// <param name="AudioIndex">The first audio stream.</param>
    /// <param name="AudioChannels">Its channels (0 when it cannot be decoded).</param>
    /// <param name="AudioError">Why its decoder cannot be opened, or <see langword="null"/>.</param>
    internal sealed record StreamFacts(double? Duration, int? VideoIndex, int? AudioIndex, int AudioChannels, string? AudioError = null);
}
