namespace Kinorascope.Domain.Transcoding;

/// <summary>One audio or subtitle track's share of an encode's file.</summary>
/// <param name="Plan">What happens to the track (copied, converted, left out).</param>
/// <param name="Bytes">Its expected bytes in the output — 0 when it is left out.</param>
/// <param name="SourceBytes">Its bytes in the source.</param>
public sealed record TrackSize(TrackPlan Plan, long Bytes, long SourceBytes)
{
    /// <summary>Gets a value indicating whether the track stays in the output.</summary>
    public bool IsKept => Plan.Action != TrackAction.Drop;
}

/// <summary>An encode's file in its parts: the video and every audio and subtitle track of the source.</summary>
/// <param name="VideoBytes">The expected bytes of the video.</param>
/// <param name="SourceVideoBytes">The bytes of the source's video.</param>
/// <param name="Tracks">Every track of the source, in source order.</param>
public sealed record FileSize(long VideoBytes, long SourceVideoBytes, IReadOnlyList<TrackSize> Tracks)
{
    /// <summary>Gets the expected bytes of the sound tracks that stay.</summary>
    public long AudioBytes => Kept(TrackKind.Audio).Sum(track => track.Bytes);

    /// <summary>Gets the expected bytes of the subtitle tracks that stay.</summary>
    public long SubtitleBytes => Kept(TrackKind.Subtitle).Sum(track => track.Bytes);

    /// <summary>Gets how many sound tracks stay.</summary>
    public int AudioTracks => Kept(TrackKind.Audio).Count();

    /// <summary>Gets how many subtitle tracks stay.</summary>
    public int SubtitleTracks => Kept(TrackKind.Subtitle).Count();

    /// <summary>Gets the source's bytes of the tracks left out.</summary>
    public long LeftOutBytes => Tracks.Where(track => !track.IsKept).Sum(track => track.SourceBytes);

    /// <summary>Gets the expected bytes of the whole file (video and the tracks that stay).</summary>
    public long TotalBytes => VideoBytes + AudioBytes + SubtitleBytes;

    /// <summary>Gets the video's change against the source's video in percent (−84 = 84 % smaller), or 0 when the source's video is unknown.</summary>
    public double VideoChangePercent => FileSizePolicy.ChangePercent(VideoBytes, SourceVideoBytes);

    private IEnumerable<TrackSize> Kept(TrackKind kind) => Tracks.Where(track => track.IsKept && track.Plan.Track.Kind == kind);
}

/// <summary>
/// How big an encode's file gets, part by part: the video (measured on samples, or estimated) and every track as it is copied, converted or
/// left out — always with the tracks ticked now. <em>Analyse &amp; suggest</em> measures the video only; the tracks are added to it here, so a
/// track unticked after the analysis changes the file at once, while the analysis's table and chart show the video alone.
/// </summary>
public static class FileSizePolicy
{
    /// <summary>Returns the bytes of the source's video: the container's own count, otherwise the file less every track.</summary>
    /// <param name="source">The source.</param>
    /// <returns>Bytes.</returns>
    public static long SourceVideoBytes(TranscodeSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.VideoBytes is { } video)
        {
            return video;
        }

        var tracks = source.Tracks.Sum(track => SourceTrackBytes(track, source.Duration));
        return Math.Max(source.SizeBytes - tracks, source.SizeBytes / 3);
    }

    /// <summary>Returns the bytes of one track in the source (its own count, its bitrate, or a typical size).</summary>
    /// <param name="track">The track.</param>
    /// <param name="duration">The film's length.</param>
    /// <returns>Bytes.</returns>
    public static long SourceTrackBytes(SourceTrack track, TimeSpan duration) =>
        TranscodePlanner.ExpectedBytes(new TrackPlan(track, TrackAction.Copy, null, null, null, null, string.Empty), duration);

    /// <summary>Returns the video's bytes of the whole film from a measured rate.</summary>
    /// <param name="bytesPerSecond">Encoded video bytes per second of film.</param>
    /// <param name="duration">The film's length.</param>
    /// <returns>Bytes.</returns>
    public static long VideoBytes(double bytesPerSecond, TimeSpan duration) => (long)(bytesPerSecond * duration.TotalSeconds);

    /// <summary>
    /// Returns the encoded video's bytes per second of the whole film from samples: the share of the original's bytes the encode keeps in
    /// the samples, times the original's video, over the film's length. A sample in a scene busier than the film's average no longer makes
    /// the whole film too big (38 verified encodes: typically 7.4 % off against 10.8 % for the samples' own rate times the length, the worst
    /// +29 % against +64 %). Without the original's bytes the samples' own rate.
    /// </summary>
    /// <param name="encodedBytes">Bytes of the encoded samples.</param>
    /// <param name="encodedSeconds">Length of the encoded samples.</param>
    /// <param name="referenceBytes">Bytes of the original's video in the same samples, or 0 when unknown.</param>
    /// <param name="sourceVideoBytes">Bytes of the original's whole video (<see cref="SourceVideoBytes"/>), or 0 when unknown.</param>
    /// <param name="duration">The film's length.</param>
    /// <returns>Bytes per second of film.</returns>
    public static double FilmBytesPerSecond(long encodedBytes, double encodedSeconds, long referenceBytes, long sourceVideoBytes, TimeSpan duration) =>
        referenceBytes > 0 && sourceVideoBytes > 0 && duration > TimeSpan.Zero
            ? (double)encodedBytes / referenceBytes * sourceVideoBytes / duration.TotalSeconds
            : encodedSeconds > 0 ? encodedBytes / encodedSeconds : 0;

    /// <summary>Returns the file of a plan with the given video: every track as the plan treats it.</summary>
    /// <param name="plan">The plan (the tracks ticked now).</param>
    /// <param name="videoBytes">The video's expected bytes.</param>
    /// <returns>The file in parts.</returns>
    public static FileSize Of(TranscodePlan plan, long videoBytes)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var duration = plan.Source.Duration;
        var tracks = plan.Tracks.Tracks
            .Select(track => new TrackSize(track, track.Action == TrackAction.Drop ? 0 : TranscodePlanner.ExpectedBytes(track, duration), SourceTrackBytes(track.Track, duration)))
            .ToList();
        return new FileSize(videoBytes, SourceVideoBytes(plan.Source), tracks);
    }

    /// <summary>Returns a size's change against another in percent (−78 = 78 % smaller), or 0 when the other is unknown.</summary>
    /// <param name="bytes">The size.</param>
    /// <param name="sourceBytes">The size it is compared with.</param>
    /// <returns>Percent.</returns>
    public static double ChangePercent(long bytes, long sourceBytes) => sourceBytes > 0 ? 100.0 * (bytes - sourceBytes) / sourceBytes : 0;
}
