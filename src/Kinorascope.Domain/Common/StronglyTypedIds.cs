namespace Kinorascope.Domain.Common;

/// <summary>Implemented by every strongly-typed identifier (a thin wrapper around a <see cref="Guid"/>).</summary>
public interface IStronglyTypedId
{
    /// <summary>Gets the underlying GUID.</summary>
    Guid Value { get; }
}

/// <summary>Identity of a <c>Library</c> aggregate.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct LibraryId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static LibraryId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>MediaItem</c> aggregate.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct MediaItemId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static MediaItemId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>MediaFile</c> entity.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct MediaFileId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static MediaFileId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>QualityAnalysis</c> aggregate.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct QualityAnalysisId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static QualityAnalysisId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>FrameSample</c> entity.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct FrameSampleId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static FrameSampleId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of an <c>AiVerdict</c> entity.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct AiVerdictId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static AiVerdictId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of an <c>AnalysisJob</c> aggregate.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct AnalysisJobId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static AnalysisJobId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>QueueEntry</c> entity.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct QueueEntryId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static QueueEntryId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of an <c>AiUsageRecord</c> entity.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct AiUsageRecordId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static AiUsageRecordId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>QuotaSnapshot</c> entity.</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct QuotaSnapshotId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static QuotaSnapshotId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>TrackedShow</c> aggregate (series completeness).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct TrackedShowId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static TrackedShowId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>TranscodeEntry</c> aggregate (re-encoding queue and history).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct TranscodeEntryId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static TranscodeEntryId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of an <c>EncodeExclusion</c> (a film left out of the encode candidates).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct EncodeExclusionId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static EncodeExclusionId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>LibrarySizeSnapshot</c> (size history of a library).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct LibrarySizeSnapshotId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static LibrarySizeSnapshotId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>LibraryFileChange</c> (a replaced film or episode).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct LibraryFileChangeId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static LibraryFileChangeId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>DuplicateIgnore</c> (a duplicate group the user keeps as it is).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct DuplicateIgnoreId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static DuplicateIgnoreId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>TrackedFilm</c> (a film's TMDB match).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct TrackedFilmId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static TrackedFilmId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>FilmCollection</c> (a TMDB film series).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct FilmCollectionId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static FilmCollectionId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>FileHealthRecord</c> (one media file's health check).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct FileHealthRecordId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static FileHealthRecordId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>Identity of a <c>BitrateProfile</c> (one media file's bitrate and loudness over time).</summary>
/// <param name="Value">The underlying GUID.</param>
public readonly record struct BitrateProfileId(Guid Value) : IStronglyTypedId
{
    /// <summary>Creates a new time-ordered identifier.</summary>
    /// <returns>A new identifier.</returns>
    public static BitrateProfileId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}
