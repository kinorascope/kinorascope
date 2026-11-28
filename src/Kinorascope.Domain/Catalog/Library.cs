using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// A registered root folder (e.g. <c>D:\Movies\</c>) with its kind, scan options and analysis policy.
/// The folder itself is never modified.
/// </summary>
public sealed class Library : AggregateRoot<LibraryId>
{
    private Library(
        LibraryId id, string name, string rootPath, LibraryKind kind, ScoringProfile scoringProfile, DateTime createdAtUtc)
        : base(id)
    {
        Name = name;
        RootPath = rootPath;
        Kind = kind;
        ScoringProfile = scoringProfile;
        IsEnabled = true;
        // Owned value objects are copied: EF Core cannot save one instance for two libraries.
        ScanOptions = ScanOptions.Default with { };
        ScoringWeights = ScoringWeights.ForProfile(scoringProfile) with { };
        AnalysisPolicy = kind == LibraryKind.Series
            ? AnalysisPolicy.DefaultForSeries()
            : scoringProfile == ScoringProfile.HighDefinition
                ? AnalysisPolicy.DefaultForHighDefinition()
                : AnalysisPolicy.DefaultForStandardDefinition();
        CreatedAtUtc = createdAtUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private Library()
    {
        Name = string.Empty;
        RootPath = string.Empty;
        ScanOptions = ScanOptions.Default;
        AnalysisPolicy = AnalysisPolicy.DefaultForStandardDefinition();
        ScoringWeights = ScoringWeights.StandardDefinition;
    }

    /// <summary>Gets the display name.</summary>
    public string Name { get; private set; }

    /// <summary>Gets the normalised absolute root folder (with trailing separator).</summary>
    public string RootPath { get; private set; }

    /// <summary>Gets what the library contains.</summary>
    public LibraryKind Kind { get; private set; }

    /// <summary>Gets the scoring profile chosen when the library was added (SD- or HD-oriented).</summary>
    public ScoringProfile ScoringProfile { get; private set; }

    /// <summary>Gets a value indicating whether the library takes part in scans and jobs.</summary>
    public bool IsEnabled { get; private set; }

    /// <summary>Gets the scan options.</summary>
    public ScanOptions ScanOptions { get; private set; }

    /// <summary>Gets the analysis policy.</summary>
    public AnalysisPolicy AnalysisPolicy { get; private set; }

    /// <summary>Gets the final-score weights used for this library.</summary>
    public ScoringWeights ScoringWeights { get; private set; }

    /// <summary>Gets the creation timestamp (UTC).</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Gets the completion timestamp of the last successful scan (UTC).</summary>
    public DateTime? LastScannedAtUtc { get; private set; }

    /// <summary>Registers a new library.</summary>
    /// <param name="name">Display name.</param>
    /// <param name="rootPath">Absolute root folder.</param>
    /// <param name="kind">Movies or series.</param>
    /// <param name="scoringProfile">SD- or HD-oriented defaults for weights and AI mode.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The new library.</returns>
    public static Library Create(string name, string rootPath, LibraryKind kind, ScoringProfile scoringProfile, DateTime nowUtc) =>
        new(
            LibraryId.New(),
            Guard.NotBlank(name, nameof(name)),
            LibraryPathRules.NormalizeRoot(rootPath),
            kind,
            scoringProfile,
            Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Changes the display name.</summary>
    /// <param name="name">The new name.</param>
    public void Rename(string name) => Name = Guard.NotBlank(name, nameof(name));

    /// <summary>Includes the library in scans and jobs.</summary>
    public void Enable() => IsEnabled = true;

    /// <summary>Excludes the library from scans and jobs (its catalogue is kept).</summary>
    public void Disable() => IsEnabled = false;

    /// <summary>Replaces the scan options.</summary>
    /// <param name="options">The new options.</param>
    public void ChangeScanOptions(ScanOptions options) => ScanOptions = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>Replaces the analysis policy.</summary>
    /// <param name="policy">The new policy.</param>
    public void ChangeAnalysisPolicy(AnalysisPolicy policy) =>
        AnalysisPolicy = policy ?? throw new ArgumentNullException(nameof(policy));

    /// <summary>Replaces the final-score weights.</summary>
    /// <param name="weights">The new weights.</param>
    public void ChangeScoringWeights(ScoringWeights weights) =>
        ScoringWeights = weights ?? throw new ArgumentNullException(nameof(weights));

    /// <summary>Records the completion of a successful scan.</summary>
    /// <param name="nowUtc">Completion time (UTC).</param>
    public void MarkScanned(DateTime nowUtc) => LastScannedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));

    /// <summary>Returns whether an absolute path lies inside this library.</summary>
    /// <param name="path">Any absolute path.</param>
    /// <returns><see langword="true"/> when the path is inside the library root.</returns>
    public bool Contains(string path) => LibraryPathRules.IsSameOrInside(path, RootPath);

    /// <summary>Builds the absolute path of a library-relative path.</summary>
    /// <param name="relativePath">Path relative to the root.</param>
    /// <returns>The absolute path.</returns>
    public string ToAbsolutePath(string relativePath) => Path.Combine(RootPath, relativePath);
}
