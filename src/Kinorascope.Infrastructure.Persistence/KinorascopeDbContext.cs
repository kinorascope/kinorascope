using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Abstractions;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.Persistence.Conversions;

namespace Kinorascope.Infrastructure.Persistence;

/// <summary>
/// EF Core context of <c>catalog.db3</c>. One instance per DI scope; doubles as the unit of work.
/// </summary>
public sealed class KinorascopeDbContext : DbContext, IUnitOfWork
{
    /// <summary>Initializes a new instance of the <see cref="KinorascopeDbContext"/> class.</summary>
    /// <param name="options">Context options.</param>
    public KinorascopeDbContext(DbContextOptions<KinorascopeDbContext> options)
        : base(options)
    {
    }

    /// <summary>Gets the libraries.</summary>
    public DbSet<Library> Libraries => Set<Library>();

    /// <summary>Gets the media items.</summary>
    public DbSet<MediaItem> MediaItems => Set<MediaItem>();

    /// <summary>Gets the quality analyses.</summary>
    public DbSet<QualityAnalysis> QualityAnalyses => Set<QualityAnalysis>();

    /// <summary>Gets the analysis jobs.</summary>
    public DbSet<AnalysisJob> AnalysisJobs => Set<AnalysisJob>();

    /// <summary>Gets the AI usage records.</summary>
    public DbSet<AiUsageRecord> AiUsageRecords => Set<AiUsageRecord>();

    /// <summary>Gets the quota snapshots.</summary>
    public DbSet<QuotaSnapshot> QuotaSnapshots => Set<QuotaSnapshot>();

    /// <summary>Gets the shows tracked for series completeness.</summary>
    public DbSet<TrackedShow> TrackedShows => Set<TrackedShow>();

    /// <summary>Gets the re-encoding queue and history.</summary>
    public DbSet<TranscodeEntry> TranscodeEntries => Set<TranscodeEntry>();

    /// <summary>Gets the size records of the libraries.</summary>
    public DbSet<LibrarySizeSnapshot> LibrarySizeSnapshots => Set<LibrarySizeSnapshot>();

    /// <summary>Gets the replaced films and episodes.</summary>
    public DbSet<LibraryFileChange> LibraryFileChanges => Set<LibraryFileChange>();

    /// <summary>Gets the duplicate groups the user keeps as they are.</summary>
    public DbSet<DuplicateIgnore> DuplicateIgnores => Set<DuplicateIgnore>();

    /// <summary>Gets the films left out of the encode candidates.</summary>
    public DbSet<EncodeExclusion> EncodeExclusions => Set<EncodeExclusion>();

    /// <summary>Gets the films' TMDB matches.</summary>
    public DbSet<TrackedFilm> TrackedFilms => Set<TrackedFilm>();

    /// <summary>Gets the film series (TMDB collections).</summary>
    public DbSet<FilmCollection> FilmCollections => Set<FilmCollection>();

    /// <summary>Gets the media files' health records.</summary>
    public DbSet<Domain.Health.FileHealthRecord> FileHealthRecords => Set<Domain.Health.FileHealthRecord>();

    /// <summary>Gets the files' bitrate &amp; sound graphs.</summary>
    public DbSet<Domain.Bitrate.BitrateProfile> BitrateProfiles => Set<Domain.Bitrate.BitrateProfile>();

    /// <inheritdoc />
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var written = await base.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Domain events are not dispatched yet (no subscribers before Phase 5); clear them so they do not accumulate.
        foreach (var entry in ChangeTracker.Entries<IHasDomainEvents>())
        {
            entry.Entity.ClearDomainEvents();
        }

        return written;
    }

    /// <inheritdoc />
    public void ClearTracking() => ChangeTracker.Clear();

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        configurationBuilder.Properties<LibraryId>().HaveConversion<StronglyTypedIdConverter<LibraryId>>();
        configurationBuilder.Properties<MediaItemId>().HaveConversion<StronglyTypedIdConverter<MediaItemId>>();
        configurationBuilder.Properties<MediaFileId>().HaveConversion<StronglyTypedIdConverter<MediaFileId>>();
        configurationBuilder.Properties<QualityAnalysisId>().HaveConversion<StronglyTypedIdConverter<QualityAnalysisId>>();
        configurationBuilder.Properties<FrameSampleId>().HaveConversion<StronglyTypedIdConverter<FrameSampleId>>();
        configurationBuilder.Properties<AiVerdictId>().HaveConversion<StronglyTypedIdConverter<AiVerdictId>>();
        configurationBuilder.Properties<AnalysisJobId>().HaveConversion<StronglyTypedIdConverter<AnalysisJobId>>();
        configurationBuilder.Properties<QueueEntryId>().HaveConversion<StronglyTypedIdConverter<QueueEntryId>>();
        configurationBuilder.Properties<AiUsageRecordId>().HaveConversion<StronglyTypedIdConverter<AiUsageRecordId>>();
        configurationBuilder.Properties<QuotaSnapshotId>().HaveConversion<StronglyTypedIdConverter<QuotaSnapshotId>>();
        configurationBuilder.Properties<TrackedShowId>().HaveConversion<StronglyTypedIdConverter<TrackedShowId>>();
        configurationBuilder.Properties<TranscodeEntryId>().HaveConversion<StronglyTypedIdConverter<TranscodeEntryId>>();
        configurationBuilder.Properties<LibrarySizeSnapshotId>().HaveConversion<StronglyTypedIdConverter<LibrarySizeSnapshotId>>();
        configurationBuilder.Properties<LibraryFileChangeId>().HaveConversion<StronglyTypedIdConverter<LibraryFileChangeId>>();
        configurationBuilder.Properties<DuplicateIgnoreId>().HaveConversion<StronglyTypedIdConverter<DuplicateIgnoreId>>();
        configurationBuilder.Properties<EncodeExclusionId>().HaveConversion<StronglyTypedIdConverter<EncodeExclusionId>>();
        configurationBuilder.Properties<TrackedFilmId>().HaveConversion<StronglyTypedIdConverter<TrackedFilmId>>();
        configurationBuilder.Properties<FileHealthRecordId>().HaveConversion<StronglyTypedIdConverter<FileHealthRecordId>>();
        configurationBuilder.Properties<Domain.Health.HealthCheckLevel>().HaveConversion<string>();
        configurationBuilder.Properties<FilmCollectionId>().HaveConversion<StronglyTypedIdConverter<FilmCollectionId>>();
        configurationBuilder.Properties<BitrateProfileId>().HaveConversion<StronglyTypedIdConverter<BitrateProfileId>>();
        configurationBuilder.Properties<Domain.Bitrate.BitrateDetail>().HaveConversion<string>();
        configurationBuilder.Properties<Domain.Bitrate.BitrateProfileRole>().HaveConversion<string>();

        configurationBuilder.Properties<QualityScore>().HaveConversion<QualityScoreConverter>();
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<TimeSpan>().HaveConversion<long>();

        // Enums as readable strings (flag sets stay integers).
        configurationBuilder.Properties<LibraryKind>().HaveConversion<string>();
        configurationBuilder.Properties<AiMode>().HaveConversion<string>();
        configurationBuilder.Properties<SeriesSamplingMode>().HaveConversion<string>();
        configurationBuilder.Properties<LibraryPriority>().HaveConversion<string>();
        configurationBuilder.Properties<MediaItemKind>().HaveConversion<string>();
        configurationBuilder.Properties<ItemPresence>().HaveConversion<string>();
        configurationBuilder.Properties<UserVerdictKind>().HaveConversion<string>();
        configurationBuilder.Properties<ResolutionClass>().HaveConversion<string>();
        configurationBuilder.Properties<HdrFormat>().HaveConversion<string>();
        configurationBuilder.Properties<SourceType>().HaveConversion<string>();
        configurationBuilder.Properties<QualityTier>().HaveConversion<string>();
        configurationBuilder.Properties<ScoringProfile>().HaveConversion<string>();
        configurationBuilder.Properties<AnalysisStatus>().HaveConversion<string>();
        configurationBuilder.Properties<FrameKind>().HaveConversion<string>();
        configurationBuilder.Properties<TonemapMethod>().HaveConversion<string>();
        configurationBuilder.Properties<FrameSeekMode>().HaveConversion<string>();
        configurationBuilder.Properties<JobStatus>().HaveConversion<string>();
        configurationBuilder.Properties<QueueEntryState>().HaveConversion<string>();
        configurationBuilder.Properties<QuotaSnapshotSource>().HaveConversion<string>();
        configurationBuilder.Properties<AiCallPurpose>().HaveConversion<string>();
        configurationBuilder.Properties<ShowMatchState>().HaveConversion<string>();
        configurationBuilder.Properties<LinkSource>().HaveConversion<string>();
        configurationBuilder.Properties<ServiceId>().HaveConversion<ServiceIdConverter>();
        configurationBuilder.Properties<ShowStatus>().HaveConversion<string>();
        configurationBuilder.Properties<EpisodeNumberingMode>().HaveConversion<string>();
        configurationBuilder.Properties<TranscodeState>().HaveConversion<string>();
        configurationBuilder.Properties<EncodeSourceKind>().HaveConversion<string>();
        configurationBuilder.Properties<ExclusionReason>().HaveConversion<string>();
        configurationBuilder.Properties<SizeRecordSource>().HaveConversion<string>();
        configurationBuilder.Properties<FileChangeKind>().HaveConversion<string>();
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(KinorascopeDbContext).Assembly);
    }
}
