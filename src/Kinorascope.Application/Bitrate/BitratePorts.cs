using Kinorascope.Domain.Bitrate;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Bitrate;

/// <summary>What one measurement reads.</summary>
/// <param name="Path">Absolute path (only read).</param>
/// <param name="Facts">What the file is (<see cref="IBitrateProfiler.ReadFactsAsync"/>).</param>
/// <param name="Video">Whether the video frames are read (false: only the sound of more tracks).</param>
/// <param name="AudioIndexes">The audio tracks measured (<c>a:N</c>).</param>
public sealed record BitrateMeasureRequest(string Path, BitrateFileFacts Facts, bool Video, IReadOnlyList<int> AudioIndexes);

/// <summary>What a measurement read.</summary>
/// <param name="Frames">The video frames (empty when not read).</param>
/// <param name="Loudness">The measured tracks' loudness.</param>
/// <param name="Took">How long it took.</param>
public sealed record BitrateMeasurement(MeasuredFrames Frames, IReadOnlyList<MeasuredLoudness> Loudness, TimeSpan Took);

/// <summary>The frames of a range read from the file (a profile kept per second, zoomed into frames).</summary>
/// <param name="Path">Absolute path (only read).</param>
/// <param name="VideoStreamIndex">The video stream.</param>
/// <param name="StartSeconds">The file's first frame time (the profile's).</param>
/// <param name="From">Range start, seconds from the first frame.</param>
/// <param name="To">Range end.</param>
/// <param name="FirstNumber">The number of the first frame at or after <paramref name="From"/>.</param>
public sealed record BitrateFrameRequest(string Path, int VideoStreamIndex, double StartSeconds, double From, double To, long FirstNumber);

/// <summary>A small picture of one moment (the graph's hover).</summary>
/// <param name="Path">Absolute path (only read).</param>
/// <param name="VideoStreamIndex">The video stream.</param>
/// <param name="Seconds">The moment, seconds from the first frame.</param>
/// <param name="StartSeconds">The file's first frame time.</param>
/// <param name="IsHdr">Whether the picture is tonemapped.</param>
/// <param name="Width">The picture's width.</param>
public sealed record BitratePictureRequest(string Path, int VideoStreamIndex, double Seconds, double StartSeconds, bool IsHdr, int Width);

/// <summary>
/// Measures a file's video bitrate and sound over time with FFmpeg: one read of the file —
/// the video packets copied (time, size, key flag; nothing decoded) and the chosen audio tracks downmixed to stereo and measured as EBU
/// R128 momentary loudness every 0.1 s. Only reads the file. Throws <see cref="FileNotFoundException"/> when the file is gone and
/// <see cref="InvalidOperationException"/> when FFmpeg / FFprobe are missing or fail.
/// </summary>
public interface IBitrateProfiler
{
    /// <summary>Reads what the file is (streams, length, audio tracks).</summary>
    /// <param name="path">Absolute path.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The facts.</returns>
    Task<BitrateFileFacts> ReadFactsAsync(string path, CancellationToken cancellationToken);

    /// <summary>Measures the file.</summary>
    /// <param name="request">What to read.</param>
    /// <param name="progress">Share done (0–1).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was read.</returns>
    Task<BitrateMeasurement> MeasureAsync(BitrateMeasureRequest request, IProgress<double>? progress, CancellationToken cancellationToken);

    /// <summary>Reads the frames of a range.</summary>
    /// <param name="request">The range.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The frames.</returns>
    Task<FrameWindow> ReadFramesAsync(BitrateFrameRequest request, CancellationToken cancellationToken);

    /// <summary>Grabs a small picture of a moment into the data folder's temporary files.</summary>
    /// <param name="request">The moment.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The picture's path, or <see langword="null"/> when none could be read.</returns>
    Task<string?> GrabPictureAsync(BitratePictureRequest request, CancellationToken cancellationToken);
}

/// <summary>A stored profile without its blocks (lists, storage).</summary>
/// <param name="Id">The profile.</param>
/// <param name="FileId">Its media file, or <see langword="null"/>.</param>
/// <param name="ItemId">Its item, or <see langword="null"/>.</param>
/// <param name="Path">The path measured.</param>
/// <param name="Title">The title shown.</param>
/// <param name="Role">Current or earlier.</param>
/// <param name="MeasuredSizeBytes">The size measured.</param>
/// <param name="MeasuredLastWriteUtc">The last write measured.</param>
/// <param name="MeasuredAtUtc">When.</param>
/// <param name="Detail">How fine.</param>
/// <param name="StoredBytes">Stored size.</param>
/// <param name="VideoBytes">Every byte of the video.</param>
/// <param name="DurationSeconds">The file's length.</param>
/// <param name="HighestKbps">The highest second, or <see langword="null"/> for a profile stored before it was kept.</param>
/// <param name="WeakestMinuteKbps">The weakest minute, or <see langword="null"/> (shorter than a minute, or stored before it was kept).</param>
public sealed record BitrateProfileSummary(
    BitrateProfileId Id,
    MediaFileId? FileId,
    MediaItemId? ItemId,
    string Path,
    string Title,
    BitrateProfileRole Role,
    long MeasuredSizeBytes,
    DateTime MeasuredLastWriteUtc,
    DateTime MeasuredAtUtc,
    BitrateDetail Detail,
    long StoredBytes,
    long VideoBytes,
    double DurationSeconds,
    double? HighestKbps,
    double? WeakestMinuteKbps)
{
    /// <summary>Gets the average video bitrate in kbit/s.</summary>
    public double AverageKbps => DurationSeconds > 0 ? VideoBytes * 8 / 1000.0 / DurationSeconds : 0;
}

/// <summary>Persistence of the profiles (<see cref="BitrateProfile"/>).</summary>
public interface IBitrateProfileRepository
{
    /// <summary>Loads the profiles of media files (with their blocks).</summary>
    /// <param name="files">The files.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The profiles.</returns>
    Task<IReadOnlyList<BitrateProfile>> GetForFilesAsync(IReadOnlyCollection<MediaFileId> files, CancellationToken cancellationToken);

    /// <summary>Loads the profiles of an item (with their blocks), also of files the catalogue no longer has.</summary>
    /// <param name="item">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The profiles.</returns>
    Task<IReadOnlyList<BitrateProfile>> GetForItemAsync(MediaItemId item, CancellationToken cancellationToken);

    /// <summary>Loads the profiles of a file outside the catalogue by its path (with their blocks).</summary>
    /// <param name="path">Absolute path.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The profiles.</returns>
    Task<IReadOnlyList<BitrateProfile>> GetForPathAsync(string path, CancellationToken cancellationToken);

    /// <summary>Loads profiles by id (with their blocks).</summary>
    /// <param name="ids">The ids.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The profiles found.</returns>
    Task<IReadOnlyList<BitrateProfile>> GetAsync(IReadOnlyCollection<BitrateProfileId> ids, CancellationToken cancellationToken);

    /// <summary>Loads every profile without its blocks.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summaries.</returns>
    Task<IReadOnlyList<BitrateProfileSummary>> GetSummariesAsync(CancellationToken cancellationToken);

    /// <summary>Adds a profile.</summary>
    /// <param name="profile">The profile.</param>
    void Add(BitrateProfile profile);

    /// <summary>Removes a profile.</summary>
    /// <param name="profile">The profile.</param>
    void Remove(BitrateProfile profile);

    /// <summary>Removes the profiles of items (the user's confirmed removal of missing items).</summary>
    /// <param name="items">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number removed.</returns>
    Task<int> RemoveForItemsAsync(IReadOnlyCollection<MediaItemId> items, CancellationToken cancellationToken);
}

/// <summary>Where a file's graph stands.</summary>
public enum BitrateState
{
    /// <summary>Never measured.</summary>
    NotMeasured = 0,

    /// <summary>Measured, and the file is still the one measured.</summary>
    Current = 1,

    /// <summary>Measured, but the file changed since — the graph belongs to the earlier file.</summary>
    Outdated = 2,

    /// <summary>The file is gone.</summary>
    Missing = 3,
}

/// <summary>A file a graph is (or can be) of.</summary>
/// <param name="FileId">The catalogue's media file, or <see langword="null"/> for a file outside the catalogue.</param>
/// <param name="ItemId">Its item, or <see langword="null"/>.</param>
/// <param name="Path">Absolute path.</param>
/// <param name="Title">The title shown (a part's number appended).</param>
/// <param name="PartNumber">Its place among its film's files (1 for one file).</param>
/// <param name="PartCount">The film's number of files.</param>
public sealed record BitrateTarget(MediaFileId? FileId, MediaItemId? ItemId, string Path, string Title, int PartNumber = 1, int PartCount = 1)
{
    /// <summary>Gets the key of the target in the measurement line.</summary>
    public string Key => FileId is { } id ? id.ToString() : Path.ToUpperInvariant();
}

/// <summary>One file of a graph view.</summary>
/// <param name="Target">The file.</param>
/// <param name="State">Where its graph stands.</param>
/// <param name="Profile">Its latest measurement (current or outdated), if any.</param>
/// <param name="Earlier">The latest measurement of an earlier file at the same place, if any.</param>
/// <param name="SizeNow">The file's size on disk now, when it exists.</param>
/// <param name="LastWriteNow">The file's last write now, when it exists.</param>
public sealed record BitrateFileView(BitrateTarget Target, BitrateState State, BitrateProfile? Profile, BitrateProfile? Earlier, long? SizeNow, DateTime? LastWriteNow);
