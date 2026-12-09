using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Catalog;

/// <summary>Analysis state of an item as shown in the catalogue.</summary>
public enum AnalysisState
{
    /// <summary>No frames captured yet.</summary>
    NotAnalyzed = 0,

    /// <summary>Scored without an AI verdict.</summary>
    Provisional = 1,

    /// <summary>Scored with an AI verdict.</summary>
    Assessed = 2,

    /// <summary>Analysed with fewer than five sampled frames — e.g. dark frames rejected as black by an early version (re-capture).</summary>
    FewFrames = 3,
}

/// <summary>Sort keys of the catalogue grid.</summary>
public enum CatalogSort
{
    /// <summary>Final score (provisional included), unscored last.</summary>
    FinalScore = 0,

    /// <summary>Title.</summary>
    Title = 1,

    /// <summary>Year.</summary>
    Year = 2,

    /// <summary>Technical score.</summary>
    TechnicalScore = 3,

    /// <summary>Total size.</summary>
    Size = 4,

    /// <summary>Overall bitrate.</summary>
    Bitrate = 5,

    /// <summary>Discovery date.</summary>
    Discovered = 6,
}

/// <summary>Filters of the catalogue grid. <see langword="null"/> means "any".</summary>
public sealed record CatalogQuery
{
    /// <summary>Gets the library filter.</summary>
    public LibraryId? LibraryId { get; init; }

    /// <summary>Gets the free-text title filter.</summary>
    public string? Text { get; init; }

    /// <summary>Gets the tier filter.</summary>
    public QualityTier? Tier { get; init; }

    /// <summary>Gets the source type filter.</summary>
    public SourceType? SourceType { get; init; }

    /// <summary>Gets the resolution class filter.</summary>
    public ResolutionClass? ResolutionClass { get; init; }

    /// <summary>Gets the HDR format filter.</summary>
    public HdrFormat? HdrFormat { get; init; }

    /// <summary>Gets the analysis state filter.</summary>
    public AnalysisState? AnalysisState { get; init; }

    /// <summary>Gets the user verdict filter.</summary>
    public UserVerdictKind? UserVerdict { get; init; }

    /// <summary>Gets the collection filter.</summary>
    public string? CollectionName { get; init; }

    /// <summary>Gets the minimum final score (0–10).</summary>
    public double? MinimumScore { get; init; }

    /// <summary>Gets the maximum final score (0–10).</summary>
    public double? MaximumScore { get; init; }

    /// <summary>Gets a value indicating whether only CAM suspects are returned (items the user confirmed OK or ignored are excluded).</summary>
    public bool CamSuspectsOnly { get; init; }

    /// <summary>Gets a value indicating whether only items without a user verdict are returned (review queue).</summary>
    public bool WithoutUserVerdict { get; init; }

    /// <summary>Gets a value indicating whether missing items are included.</summary>
    public bool IncludeMissing { get; init; }

    /// <summary>Gets the sort key.</summary>
    public CatalogSort SortBy { get; init; } = CatalogSort.FinalScore;

    /// <summary>Gets a value indicating whether the sort is descending.</summary>
    public bool Descending { get; init; }
}

/// <summary>One row of the catalogue grid.</summary>
public sealed record CatalogRow
{
    /// <summary>Gets the item id.</summary>
    public required MediaItemId Id { get; init; }

    /// <summary>Gets the library id.</summary>
    public required LibraryId LibraryId { get; init; }

    /// <summary>Gets the library name.</summary>
    public required string LibraryName { get; init; }

    /// <summary>Gets the item kind.</summary>
    public required MediaItemKind Kind { get; init; }

    /// <summary>Gets the display title (with episode code for episodes).</summary>
    public required string DisplayTitle { get; init; }

    /// <summary>Gets the title.</summary>
    public required string Title { get; init; }

    /// <summary>Gets the year.</summary>
    public int? Year { get; init; }

    /// <summary>Gets the collection name.</summary>
    public string? CollectionName { get; init; }

    /// <summary>Gets the edition.</summary>
    public string? Edition { get; init; }

    /// <summary>Gets the format badge, e.g. <c>2160p HDR10</c>.</summary>
    public string? FormatLabel { get; init; }

    /// <summary>Gets the resolution class.</summary>
    public ResolutionClass? ResolutionClass { get; init; }

    /// <summary>Gets the HDR format.</summary>
    public HdrFormat? HdrFormat { get; init; }

    /// <summary>Gets the video codec.</summary>
    public string? VideoCodec { get; init; }

    /// <summary>Gets the width.</summary>
    public int? Width { get; init; }

    /// <summary>Gets the height.</summary>
    public int? Height { get; init; }

    /// <summary>Gets the overall bitrate in bits per second.</summary>
    public long? OverallBitrate { get; init; }

    /// <summary>Gets the bits per pixel per frame.</summary>
    public double? BitsPerPixel { get; init; }

    /// <summary>Gets the duration in seconds.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>Gets the total size in bytes.</summary>
    public long TotalSizeBytes { get; init; }

    /// <summary>Gets the number of parts.</summary>
    public int PartCount { get; init; }

    /// <summary>Gets the technical score.</summary>
    public QualityScore? TechnicalScore { get; init; }

    /// <summary>Gets the metrics score.</summary>
    public QualityScore? MetricsScore { get; init; }

    /// <summary>Gets the lowest per-frame minimum luma (lifted blacks in every frame when high) — AI queue signal.</summary>
    public double? LumaMinimumLowest { get; init; }

    /// <summary>Gets the mean dynamic range of the sampled frames (flat picture when low) — AI queue signal.</summary>
    public double? DynamicRangeMean { get; init; }

    /// <summary>Gets the AI score.</summary>
    public QualityScore? AiScore { get; init; }

    /// <summary>Gets the final score.</summary>
    public QualityScore? FinalScore { get; init; }

    /// <summary>Gets the tier.</summary>
    public QualityTier? Tier { get; init; }

    /// <summary>Gets the AI source type.</summary>
    public SourceType? SourceType { get; init; }

    /// <summary>Gets the AI flags.</summary>
    public QualityFlags Flags { get; init; }

    /// <summary>Gets a value indicating whether the item is a CAM suspect.</summary>
    public bool IsCamSuspect { get; init; }

    /// <summary>Gets a value indicating whether the row is shown as a CAM/TS suspect (the user's verdict overrides).</summary>
    public bool IsShownAsSuspect => SuspectStatus.IsShown(IsCamSuspect, UserVerdict);

    /// <summary>Gets the analysis state.</summary>
    public AnalysisState AnalysisState { get; init; }

    /// <summary>Gets the user's verdict.</summary>
    public UserVerdictKind? UserVerdict { get; init; }

    /// <summary>Gets the presence.</summary>
    public ItemPresence Presence { get; init; }

    /// <summary>Gets a value indicating whether probing failed.</summary>
    public bool HasProbeError { get; init; }

    /// <summary>Gets the absolute thumbnail path, when frames exist.</summary>
    public string? ThumbnailPath { get; init; }

    /// <summary>Gets the absolute folder of the item.</summary>
    public required string AbsoluteFolder { get; init; }
}

/// <summary>Per-library statistics.</summary>
/// <param name="Id">Library id.</param>
/// <param name="Name">Name.</param>
/// <param name="RootPath">Root path.</param>
/// <param name="Kind">Kind.</param>
/// <param name="ScoringProfile">Scoring profile.</param>
/// <param name="IsEnabled">Enabled flag.</param>
/// <param name="AiMode">AI mode.</param>
/// <param name="ModelAlias">Model alias chosen for the library, or <see langword="null"/> when it follows the default model of the settings.</param>
/// <param name="FramesPerItem">Frames per item.</param>
/// <param name="ItemCount">Number of present items.</param>
/// <param name="MissingCount">Number of missing items.</param>
/// <param name="AnalyzedCount">Items with frames.</param>
/// <param name="AssessedCount">Items with an AI verdict.</param>
/// <param name="CamSuspectCount">CAM suspects.</param>
/// <param name="AverageFinalScore">Average final score.</param>
/// <param name="LastScannedAtUtc">Last scan time.</param>
/// <param name="Priority">Queue priority of the library.</param>
/// <param name="SeriesSampling">Series sampling mode.</param>
/// <param name="Weights">Final-score weights.</param>
public sealed record LibrarySummary(
    LibraryId Id,
    string Name,
    string RootPath,
    LibraryKind Kind,
    ScoringProfile ScoringProfile,
    bool IsEnabled,
    AiMode AiMode,
    string? ModelAlias,
    int FramesPerItem,
    int ItemCount,
    int MissingCount,
    int AnalyzedCount,
    int AssessedCount,
    int CamSuspectCount,
    double? AverageFinalScore,
    DateTime? LastScannedAtUtc,
    LibraryPriority Priority = LibraryPriority.Normal,
    SeriesSamplingMode SeriesSampling = SeriesSamplingMode.OnePerEncodeGroup,
    ScoringWeights? Weights = null);

/// <summary>Fast, read-only queries for the catalogue UI.</summary>
public interface ICatalogReadModel
{
    /// <summary>Returns statistics for every library.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summaries ordered by name.</returns>
    Task<IReadOnlyList<LibrarySummary>> GetLibrarySummariesAsync(CancellationToken cancellationToken);

    /// <summary>Returns the catalogue rows that match a query.</summary>
    /// <param name="query">Filters and sort.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rows.</returns>
    Task<IReadOnlyList<CatalogRow>> QueryAsync(CatalogQuery query, CancellationToken cancellationToken);

    /// <summary>Returns the distinct collection names (for the filter).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The names.</returns>
    Task<IReadOnlyList<string>> GetCollectionNamesAsync(CancellationToken cancellationToken);

    /// <summary>Loads every present film and episode as the duplicate search sees it.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The candidates.</returns>
    Task<IReadOnlyList<DuplicateCandidate>> GetDuplicateCandidatesAsync(CancellationToken cancellationToken);
}
