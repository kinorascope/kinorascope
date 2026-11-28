using System.Globalization;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>One block of FFmpeg <c>-progress</c> output.</summary>
/// <param name="Frame">Frames written.</param>
/// <param name="Fps">Current speed.</param>
/// <param name="OutTime">Position reached.</param>
/// <param name="TotalSize">Bytes written.</param>
/// <param name="IsEnd"><see langword="true"/> for the final block (<c>progress=end</c>).</param>
/// <param name="Quantizer">Current quantizer of the video encoder (<c>stream_0_0_q</c>), when reported.</param>
/// <param name="BitrateKbps">Average output bitrate so far, when reported.</param>
/// <param name="Speed">Encode speed as a multiple of real time, when reported.</param>
internal sealed record FfmpegProgressBlock(long Frame, double Fps, TimeSpan OutTime, long TotalSize, bool IsEnd, double? Quantizer = null, double? BitrateKbps = null, double? Speed = null);

/// <summary>
/// Reads FFmpeg's machine-readable <c>-progress pipe:1</c> output (<c>key=value</c> lines, each block ending with
/// <c>progress=continue|end</c>). Not thread-safe; FFmpeg writes stdout from one thread.
/// </summary>
internal sealed class FfmpegProgressParser
{
    private long _frame;
    private double _fps;
    private TimeSpan _outTime;
    private long _totalSize;
    private double? _quantizer;
    private double? _bitrate;
    private double? _speed;

    /// <summary>Feeds one line.</summary>
    /// <param name="line">A stdout line.</param>
    /// <returns>A finished block, or <see langword="null"/>.</returns>
    public FfmpegProgressBlock? Feed(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var equals = line.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0)
        {
            return null;
        }

        var key = line[..equals].Trim();
        var value = line[(equals + 1)..].Trim();
        switch (key)
        {
            case "frame":
                _frame = ParseLong(value) ?? _frame;
                break;
            case "fps":
                _fps = ParseDouble(value) ?? _fps;
                break;
            case "out_time_us":
            case "out_time_ms":
                // Both are microseconds (out_time_ms is misnamed); "N/A" before the first packet.
                if (ParseLong(value) is { } microseconds and >= 0)
                {
                    _outTime = TimeSpan.FromTicks(microseconds * 10);
                }

                break;
            case "total_size":
                _totalSize = ParseLong(value) ?? _totalSize;
                break;
            case "stream_0_0_q":
                _quantizer = ParseDouble(value) is { } q and >= 0 ? q : _quantizer;
                break;
            case "bitrate":
                // "2345.6kbits/s" or "N/A".
                _bitrate = ParseDouble(value.Replace("kbits/s", string.Empty, StringComparison.Ordinal)) ?? _bitrate;
                break;
            case "speed":
                // "0.85x" or "N/A".
                _speed = ParseDouble(value.TrimEnd('x')) ?? _speed;
                break;
            case "progress":
                return new FfmpegProgressBlock(_frame, _fps, _outTime, _totalSize, value == "end", _quantizer, _bitrate, _speed);
        }

        return null;
    }

    private static long? ParseLong(string value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static double? ParseDouble(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
}
