using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.Persistence.ReadModels;

/// <summary>Read-only catalogue queries (no tracking) for the grid, library cards and filters.</summary>
/// <param name="db">The context.</param>
/// <param name="frameStore">Frame store (to resolve thumbnail paths).</param>
internal sealed class CatalogReadModel(KinorascopeDbContext db, IFrameStore frameStore) : ICatalogReadModel
{
    /// <summary>Items analysed with fewer sampled frames than this match <see cref="AnalysisState.FewFrames"/>.</summary>
    private const int FewFramesThreshold = 5;

    /// <inheritdoc />
    public async Task<IReadOnlyList<LibrarySummary>> GetLibrarySummariesAsync(CancellationToken cancellationToken)
    {
        var libraries = await db.Libraries.AsNoTracking().OrderBy(l => l.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
        var facts = await db.MediaItems.AsNoTracking()
            .Select(i => new
            {
                i.LibraryId,
                i.Presence,
                HasQuality = i.Quality != null,
                HasAi = i.Quality != null && i.Quality.AiScore != null,
                IsSuspect = i.Quality != null && i.Quality.IsCamSuspect &&
                            (i.UserVerdict == null || (i.UserVerdict.Kind != UserVerdictKind.ConfirmedOk && i.UserVerdict.Kind != UserVerdictKind.Ignore)),
                Final = i.Quality != null ? i.Quality.FinalScore : (Domain.Common.QualityScore?)null,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return libraries.Select(library =>
        {
            var items = facts.Where(f => f.LibraryId == library.Id).ToList();
            var present = items.Where(f => f.Presence == ItemPresence.Present).ToList();
            var scores = present.Where(f => f.Final is not null).Select(f => f.Final!.Value.Value).ToList();
            return new LibrarySummary(
                library.Id,
                library.Name,
                library.RootPath,
                library.Kind,
                library.ScoringProfile,
                library.IsEnabled,
                library.AnalysisPolicy.AiMode,
                library.AnalysisPolicy.ModelAlias,
                library.AnalysisPolicy.FramesPerItem,
                present.Count,
                items.Count - present.Count,
                present.Count(f => f.HasQuality),
                present.Count(f => f.HasAi),
                present.Count(f => f.IsSuspect),
                scores.Count > 0 ? scores.Average() : null,
                library.LastScannedAtUtc,
                library.AnalysisPolicy.Priority,
                library.AnalysisPolicy.SeriesSampling,
                library.ScoringWeights);
        }).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CatalogRow>> QueryAsync(CatalogQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var libraries = await db.Libraries.AsNoTracking().ToDictionaryAsync(l => l.Id, cancellationToken).ConfigureAwait(false);
        var items = db.MediaItems.AsNoTracking().AsQueryable();

        if (query.LibraryId is { } libraryId)
        {
            items = items.Where(i => i.LibraryId == libraryId);
        }

        if (!query.IncludeMissing)
        {
            items = items.Where(i => i.Presence == ItemPresence.Present);
        }

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            var pattern = $"%{query.Text.Trim()}%";
            items = items.Where(i =>
                EF.Functions.Like(i.Title.Title, pattern) ||
                (i.Episode != null && EF.Functions.Like(i.Episode.EpisodeTitle!, pattern)) ||
                (i.Title.CollectionName != null && EF.Functions.Like(i.Title.CollectionName, pattern)));
        }

        if (query.Tier is { } tier)
        {
            items = items.Where(i => i.Quality != null && i.Quality.Tier == tier);
        }

        if (query.SourceType is { } sourceType)
        {
            items = items.Where(i => i.Quality != null && i.Quality.SourceType == sourceType);
        }

        if (query.ResolutionClass is { } resolution)
        {
            items = items.Where(i => i.ResolutionClass == resolution);
        }

        if (query.HdrFormat is { } hdr)
        {
            items = items.Where(i => i.HdrFormat == hdr);
        }

        if (query.UserVerdict is { } verdict)
        {
            items = items.Where(i => i.UserVerdict != null && i.UserVerdict.Kind == verdict);
        }

        if (!string.IsNullOrWhiteSpace(query.CollectionName))
        {
            items = items.Where(i => i.Title.CollectionName == query.CollectionName);
        }

        if (query.CamSuspectsOnly)
        {
            // The user's verdict overrides the displayed status.
            items = items.Where(i => i.Quality != null && i.Quality.IsCamSuspect &&
                                     (i.UserVerdict == null || (i.UserVerdict.Kind != UserVerdictKind.ConfirmedOk && i.UserVerdict.Kind != UserVerdictKind.Ignore)));
        }

        if (query.WithoutUserVerdict)
        {
            items = items.Where(i => i.UserVerdict == null);
        }

        items = query.AnalysisState switch
        {
            AnalysisState.NotAnalyzed => items.Where(i => i.Quality == null),
            AnalysisState.Provisional => items.Where(i => i.Quality != null && i.Quality.AiScore == null),
            AnalysisState.Assessed => items.Where(i => i.Quality != null && i.Quality.AiScore != null),
            AnalysisState.FewFrames => items.Where(i => i.Quality != null &&
                                                        db.QualityAnalyses.Where(a => a.Id == i.Quality.AnalysisId)
                                                            .Select(a => a.Frames.Count(f => f.Kind == FrameKind.Sampled))
                                                            .FirstOrDefault() < FewFramesThreshold),
            _ => items,
        };

        var rows = await items
            .Select(i => new
            {
                i.Id,
                i.LibraryId,
                i.Kind,
                i.Title,
                i.Episode,
                i.RelativeFolder,
                i.FormatLabel,
                i.ResolutionClass,
                i.HdrFormat,
                i.VideoCodec,
                i.Width,
                i.Height,
                i.OverallBitrate,
                i.BitsPerPixel,
                i.DurationSeconds,
                i.TotalSizeBytes,
                PartCount = i.Files.Count,
                i.TechnicalScore,
                i.Quality,
                Verdict = i.UserVerdict != null ? i.UserVerdict.Kind : (UserVerdictKind?)null,
                i.Presence,
                i.HasProbeError,
                i.DiscoveredAtUtc,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var mapped = rows.Select(r =>
        {
            var library = libraries[r.LibraryId];
            var display = r.Kind == MediaItemKind.Episode && r.Episode is { } episode
                ? $"{r.Title.Title} {episode.Code}{(episode.EpisodeTitle is null ? string.Empty : " - " + episode.EpisodeTitle)}"
                : r.Title.DisplayTitle;
            return new CatalogRow
            {
                Id = r.Id,
                LibraryId = r.LibraryId,
                LibraryName = library.Name,
                Kind = r.Kind,
                DisplayTitle = display,
                Title = r.Title.Title,
                Year = r.Title.Year,
                CollectionName = r.Title.CollectionName,
                Edition = r.Title.Edition,
                FormatLabel = r.FormatLabel,
                ResolutionClass = r.ResolutionClass,
                HdrFormat = r.HdrFormat,
                VideoCodec = r.VideoCodec,
                Width = r.Width,
                Height = r.Height,
                OverallBitrate = r.OverallBitrate,
                BitsPerPixel = r.BitsPerPixel,
                DurationSeconds = r.DurationSeconds,
                TotalSizeBytes = r.TotalSizeBytes,
                PartCount = r.PartCount,
                TechnicalScore = r.TechnicalScore,
                MetricsScore = r.Quality?.MetricsScore,
                LumaMinimumLowest = r.Quality?.LumaMinimumLowest,
                DynamicRangeMean = r.Quality?.DynamicRangeMean,
                AiScore = r.Quality?.AiScore,
                FinalScore = r.Quality?.FinalScore,
                Tier = r.Quality?.Tier,
                SourceType = r.Quality?.SourceType,
                Flags = r.Quality?.Flags ?? Domain.Analysis.QualityFlags.None,
                IsCamSuspect = r.Quality?.IsCamSuspect ?? false,
                AnalysisState = r.Quality is null ? AnalysisState.NotAnalyzed : r.Quality.AiScore is null ? AnalysisState.Provisional : AnalysisState.Assessed,
                UserVerdict = r.Verdict,
                Presence = r.Presence,
                HasProbeError = r.HasProbeError,
                ThumbnailPath = r.Quality?.ThumbnailPath is { } thumb ? frameStore.ToAbsolutePath(thumb) : null,
                AbsoluteFolder = library.ToAbsolutePath(r.RelativeFolder),
            };
        });

        mapped = ApplyScoreRange(mapped, query);
        return Sort(mapped, query).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DuplicateCandidate>> GetDuplicateCandidatesAsync(CancellationToken cancellationToken)
    {
        var libraries = await db.Libraries.AsNoTracking().ToDictionaryAsync(l => l.Id, cancellationToken).ConfigureAwait(false);
        var rows = await db.MediaItems.AsNoTracking()
            .Where(i => i.Presence == ItemPresence.Present)
            .Select(i => new
            {
                i.Id,
                i.LibraryId,
                i.Kind,
                i.Title,
                i.Episode,
                i.RelativeFolder,
                Files = i.Files.OrderBy(f => f.PartNumber).Select(f => f.RelativePath).ToList(),
                i.TotalSizeBytes,
                i.Width,
                i.Height,
                i.FormatLabel,
                i.VideoCodec,
                Final = i.Quality != null ? i.Quality.FinalScore : (Domain.Common.QualityScore?)null,
                Tier = i.Quality != null ? i.Quality.Tier : (QualityTier?)null,
                Verdict = i.UserVerdict != null ? i.UserVerdict.Kind : (UserVerdictKind?)null,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. rows.Select(r => new DuplicateCandidate(
            r.Id,
            libraries[r.LibraryId].Name,
            r.Kind,
            r.Kind == MediaItemKind.Episode && r.Episode is { } show ? show.ShowTitle : r.Title.Title,
            r.Kind == MediaItemKind.Episode && r.Episode is { } shown ? shown.ShowYear : r.Title.Year,
            r.Title.Edition,
            r.Episode is { IsRecognised: true } season ? season.SeasonNumber : null,
            r.Episode is { IsRecognised: true } episode ? episode.EpisodeNumber : null,
            r.Episode is { IsRecognised: true } end ? end.EpisodeNumberEnd : null,
            libraries[r.LibraryId].ToAbsolutePath(r.RelativeFolder),
            [.. r.Files.Select(libraries[r.LibraryId].ToAbsolutePath)],
            r.TotalSizeBytes,
            r.Width,
            r.Height,
            r.FormatLabel,
            r.VideoCodec,
            r.Final,
            r.Tier,
            r.Verdict))];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetCollectionNamesAsync(CancellationToken cancellationToken) =>
        await db.MediaItems.AsNoTracking()
            .Where(i => i.Title.CollectionName != null)
            .Select(i => i.Title.CollectionName!)
            .Distinct()
            .OrderBy(n => n)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    private static IEnumerable<CatalogRow> ApplyScoreRange(IEnumerable<CatalogRow> rows, CatalogQuery query)
    {
        if (query.MinimumScore is { } minimum)
        {
            rows = rows.Where(r => r.FinalScore is { } s && s.Value >= minimum);
        }

        if (query.MaximumScore is { } maximum)
        {
            rows = rows.Where(r => r.FinalScore is { } s && s.Value <= maximum);
        }

        return rows;
    }

    private static IEnumerable<CatalogRow> Sort(IEnumerable<CatalogRow> rows, CatalogQuery query)
    {
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<CatalogRow> ordered = query.SortBy switch
        {
            CatalogSort.Title => query.Descending ? rows.OrderByDescending(r => r.DisplayTitle, comparer) : rows.OrderBy(r => r.DisplayTitle, comparer),
            CatalogSort.Year => query.Descending ? rows.OrderByDescending(r => r.Year) : rows.OrderBy(r => r.Year),
            CatalogSort.TechnicalScore => OrderNullsLast(rows, r => r.TechnicalScore?.Tenths, query.Descending),
            CatalogSort.Size => query.Descending ? rows.OrderByDescending(r => r.TotalSizeBytes) : rows.OrderBy(r => r.TotalSizeBytes),
            CatalogSort.Bitrate => OrderNullsLast(rows, r => r.OverallBitrate, query.Descending),
            CatalogSort.Discovered => query.Descending ? rows.OrderByDescending(r => r.Id.Value) : rows.OrderBy(r => r.Id.Value),
            _ => OrderNullsLast(rows, r => r.FinalScore?.Tenths ?? r.TechnicalScore?.Tenths, query.Descending),
        };

        return ordered.ThenBy(r => r.DisplayTitle, comparer);
    }

    private static IOrderedEnumerable<CatalogRow> OrderNullsLast<TKey>(IEnumerable<CatalogRow> rows, Func<CatalogRow, TKey?> key, bool descending)
        where TKey : struct
    {
        var withNullsLast = rows.OrderBy(r => key(r) is null);
        return descending ? withNullsLast.ThenByDescending(r => key(r)) : withNullsLast.ThenBy(r => key(r));
    }
}
