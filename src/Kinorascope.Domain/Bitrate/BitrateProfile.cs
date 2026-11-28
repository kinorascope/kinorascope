using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Bitrate;

/// <summary>
/// One measurement of a file's video bitrate and sound over time: the file it measured (a catalogue media file,
/// or a path outside the catalogue — an encode's output or a source outside the libraries), its size and last write then, how fine the
/// video is kept, the audio tracks with the measured ones' loudness, and the two compressed blocks (<see cref="BitrateBlocks"/>).
/// A profile is the file's only while the file has the measured size and last write (<see cref="IsCurrentFor"/>); measuring a changed
/// file again keeps the old one as <see cref="BitrateProfileRole.Earlier"/>. The app never removes a profile on its own — only the user,
/// from a list shown first.
/// </summary>
public sealed class BitrateProfile : AggregateRoot<BitrateProfileId>
{
    private List<AudioTrackInfo> _tracks = [];

    private BitrateProfile(BitrateProfileId id, MediaFileId? fileId, MediaItemId? itemId, string path, string title)
        : base(id)
    {
        FileId = fileId;
        ItemId = itemId;
        Path = path;
        Title = title;
    }

    private BitrateProfile()
    {
        Path = string.Empty;
        Title = string.Empty;
        Video = [];
        Audio = [];
    }

    /// <summary>Gets the catalogue's media file, or <see langword="null"/> for a file outside the catalogue.</summary>
    public MediaFileId? FileId { get; private set; }

    /// <summary>Gets the catalogue item of the file, or <see langword="null"/>.</summary>
    public MediaItemId? ItemId { get; private set; }

    /// <summary>Gets the absolute path the file had when it was measured.</summary>
    public string Path { get; private set; }

    /// <summary>Gets the title shown for the file (the film or episode, a part's number, an encode's name).</summary>
    public string Title { get; private set; }

    /// <summary>Gets whether this is the file's latest measurement or an earlier file's.</summary>
    public BitrateProfileRole Role { get; private set; }

    /// <summary>Gets the file's size when it was measured.</summary>
    public long MeasuredSizeBytes { get; private set; }

    /// <summary>Gets the file's last write (UTC) when it was measured.</summary>
    public DateTime MeasuredLastWriteUtc { get; private set; }

    /// <summary>Gets when it was measured (UTC).</summary>
    public DateTime MeasuredAtUtc { get; private set; }

    /// <summary>Gets how long the measurement took.</summary>
    public TimeSpan Took { get; private set; }

    /// <summary>Gets how fine the video is kept.</summary>
    public BitrateDetail Detail { get; private set; }

    /// <summary>Gets the video stream measured.</summary>
    public int VideoStreamIndex { get; private set; }

    /// <summary>Gets the first frame's time in the file (a range read later is placed by it).</summary>
    public double StartSeconds { get; private set; }

    /// <summary>Gets the video codec.</summary>
    public string? VideoCodec { get; private set; }

    /// <summary>Gets the picture's width.</summary>
    public int Width { get; private set; }

    /// <summary>Gets the picture's height.</summary>
    public int Height { get; private set; }

    /// <summary>Gets whether the picture is HDR.</summary>
    public bool IsHdr { get; private set; }

    /// <summary>Gets the nominal frame rate.</summary>
    public double FrameRate { get; private set; }

    /// <summary>Gets the number of video frames.</summary>
    public long FrameCount { get; private set; }

    /// <summary>Gets the number of key frames.</summary>
    public long KeyFrames { get; private set; }

    /// <summary>Gets the file's length in seconds.</summary>
    public double DurationSeconds { get; private set; }

    /// <summary>Gets every byte of the video stream.</summary>
    public long VideoBytes { get; private set; }

    /// <summary>Gets the stored video block.</summary>
    public byte[] Video { get; private set; } = [];

    /// <summary>Gets the stored loudness block (empty: no track measured).</summary>
    public byte[] Audio { get; private set; } = [];

    /// <summary>Gets the stored size of both blocks.</summary>
    public long StoredBytes { get; private set; }

    /// <summary>Gets the highest whole second in kbit/s (the page's <i>Max</i>); <see langword="null"/> until <see cref="KeepPeaks"/> ran.</summary>
    public double? HighestKbps { get; private set; }

    /// <summary>Gets the weakest minute's average in kbit/s (the page's <i>Min</i>); <see langword="null"/> for a file shorter than a minute or until
    /// <see cref="KeepPeaks"/> ran.</summary>
    public double? WeakestMinuteKbps { get; private set; }

    /// <summary>Gets a value indicating whether the peaks were computed (a profile stored by an earlier version has none until the list loads).</summary>
    public bool HasPeaks => HighestKbps is not null;

    /// <summary>Gets the file's audio tracks (the measured ones with their loudness figures).</summary>
    public IReadOnlyList<AudioTrackInfo> Tracks => _tracks;

    /// <summary>Gets the average video bitrate in kbit/s.</summary>
    public double AverageKbps => DurationSeconds > 0 ? VideoBytes * 8 / 1000.0 / DurationSeconds : 0;

    /// <summary>Records a measurement.</summary>
    /// <param name="subject">The file measured.</param>
    /// <param name="facts">What the file is.</param>
    /// <param name="frames">Its video frames.</param>
    /// <param name="loudness">The measured tracks' loudness.</param>
    /// <param name="detail">How fine the video is kept.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <param name="took">How long it took.</param>
    /// <returns>The profile (current).</returns>
    public static BitrateProfile Record(
        BitrateSubject subject, BitrateFileFacts facts, MeasuredFrames frames, IReadOnlyList<MeasuredLoudness> loudness, BitrateDetail detail,
        DateTime nowUtc, TimeSpan took)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(loudness);
        var profile = new BitrateProfile(BitrateProfileId.New(), subject.FileId, subject.ItemId, Guard.NotBlank(subject.Path, nameof(subject)), subject.Title.Trim())
        {
            Role = BitrateProfileRole.Current,
            MeasuredSizeBytes = Guard.NotNegative(subject.SizeBytes, nameof(subject)),
            MeasuredLastWriteUtc = subject.LastWriteUtc,
            MeasuredAtUtc = Guard.Utc(nowUtc, nameof(nowUtc)),
            Took = took,
            Detail = detail,
            VideoStreamIndex = facts.VideoStreamIndex,
            StartSeconds = frames.StartSeconds,
            VideoCodec = facts.VideoCodec,
            Width = facts.Width,
            Height = facts.Height,
            IsHdr = facts.IsHdr,
            FrameRate = facts.FrameRate > 0 ? facts.FrameRate : frames.FrameRate,
            FrameCount = frames.Count,
            KeyFrames = frames.Keys.Count(key => key),
            DurationSeconds = Math.Max(facts.DurationSeconds, frames.Count == 0 ? 0 : frames.Times[^1]),
            VideoBytes = frames.Sizes.Sum(size => (long)size),
        };
        profile.Video = BitrateBlocks.EncodeVideo(frames, profile.DurationSeconds, detail);
        profile.KeepPeaks();
        profile._tracks = [.. facts.AudioTracks];
        profile.SetLoudness(loudness);
        return profile;
    }

    /// <summary>Returns whether the profile belongs to the file as it is now.</summary>
    /// <param name="sizeBytes">The file's size now.</param>
    /// <param name="lastWriteUtc">The file's last write now.</param>
    /// <returns><see langword="true"/> when nothing changed since the measurement.</returns>
    public bool IsCurrentFor(long sizeBytes, DateTime lastWriteUtc) => sizeBytes == MeasuredSizeBytes && lastWriteUtc == MeasuredLastWriteUtc;

    /// <summary>The file was measured again after it changed: this measurement is kept as the earlier file's.</summary>
    public void MarkEarlier() => Role = BitrateProfileRole.Earlier;

    /// <summary>
    /// The film was replaced under another name (a new catalogue item took the old one's place) and the old item is removed: the graph
    /// moves to the new item as its earlier file's, so the original and its replacement can still be compared.
    /// </summary>
    /// <param name="itemId">The new item.</param>
    /// <param name="fileId">The new item's file, when it has one; otherwise the old file's id stays.</param>
    public void ReassignTo(MediaItemId itemId, MediaFileId? fileId)
    {
        ItemId = itemId;
        FileId = fileId ?? FileId;
        Role = BitrateProfileRole.Earlier;
    }

    /// <summary>
    /// The file this graph measured outside the catalogue (an encode in the encode folder) is now a catalogue file — the user put it into a
    /// library unchanged, the same size and last write: the graph becomes that file's current one instead of a second measurement.
    /// </summary>
    /// <param name="subject">The catalogue file as it is now.</param>
    /// <exception cref="DomainException">The graph is already a catalogue file's, the subject is no catalogue file, or it is another file.</exception>
    public void AttachTo(BitrateSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (FileId is not null)
        {
            throw new DomainException("Only the graph of a file outside the catalogue can become a catalogue file's.");
        }

        if (subject.FileId is null)
        {
            throw new DomainException("The graph becomes a catalogue file's — the subject needs its file.");
        }

        if (!IsCurrentFor(subject.SizeBytes, subject.LastWriteUtc))
        {
            throw new DomainException("Only the same file — the measured size and last write — takes over a graph.");
        }

        FileId = subject.FileId;
        ItemId = subject.ItemId;
        Path = Guard.NotBlank(subject.Path, nameof(subject));
        Title = subject.Title.Trim();
        Role = BitrateProfileRole.Current;
    }

    /// <summary>Adds the loudness of more tracks (another track measured on request); a track measured before is replaced.</summary>
    /// <param name="loudness">The new tracks.</param>
    /// <param name="took">How long that measurement took.</param>
    public void AddLoudness(IReadOnlyList<MeasuredLoudness> loudness, TimeSpan took)
    {
        ArgumentNullException.ThrowIfNull(loudness);
        var merged = Loudness().Where(track => loudness.All(added => added.AudioIndex != track.AudioIndex)).Concat(loudness).OrderBy(track => track.AudioIndex).ToList();
        SetLoudness(merged);
        Took += took;
    }

    /// <summary>
    /// Computes the highest second and the weakest minute from the stored video and keeps them, so the page lists and sorts by them without
    /// reading the blocks — at every measurement, and once for a profile stored before they were kept.
    /// </summary>
    public void KeepPeaks()
    {
        var (highest, weakest) = BitrateSeriesPolicy.Peaks(Series());
        HighestKbps = highest ?? 0;
        WeakestMinuteKbps = weakest;
    }

    /// <summary>Decodes the video.</summary>
    /// <returns>The series.</returns>
    public BitrateSeries Series() => BitrateBlocks.DecodeVideo(Video, DurationSeconds, FrameRate);

    /// <summary>Decodes the loudness of the measured tracks.</summary>
    /// <returns>The tracks.</returns>
    public IReadOnlyList<MeasuredLoudness> Loudness() => BitrateBlocks.DecodeAudio(Audio);

    private void SetLoudness(IReadOnlyList<MeasuredLoudness> loudness)
    {
        Audio = loudness.Count == 0 ? [] : BitrateBlocks.EncodeAudio(loudness);
        _tracks = [.. _tracks.Select(track => loudness.FirstOrDefault(measured => measured.AudioIndex == track.AudioIndex) is { } measured
            ? track with
            {
                IsMeasured = true,
                IntegratedLufs = BitrateSeriesPolicy.Gated(measured.Momentary, 0, BitrateSeriesPolicy.SoundEnd(measured.Momentary)),
                RangeLu = BitrateSeriesPolicy.Range(measured.Momentary),
                EndSeconds = BitrateSeriesPolicy.SoundEnd(measured.Momentary),
            }
            : track)];
        StoredBytes = Video.LongLength + Audio.LongLength;
    }
}

/// <summary>The file a measurement is of.</summary>
/// <param name="FileId">The catalogue's media file, or <see langword="null"/> for a file outside the catalogue.</param>
/// <param name="ItemId">Its item, or <see langword="null"/>.</param>
/// <param name="Path">Absolute path (only read).</param>
/// <param name="Title">The title shown.</param>
/// <param name="SizeBytes">Its size now.</param>
/// <param name="LastWriteUtc">Its last write now.</param>
public sealed record BitrateSubject(MediaFileId? FileId, MediaItemId? ItemId, string Path, string Title, long SizeBytes, DateTime LastWriteUtc);
