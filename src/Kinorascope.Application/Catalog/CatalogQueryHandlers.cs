using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Catalog;

/// <summary>Returns catalogue rows for the grid.</summary>
/// <param name="readModel">The read model.</param>
public sealed class QueryCatalogHandler(ICatalogReadModel readModel)
{
    /// <summary>Runs the query.</summary>
    /// <param name="query">Filters and sort.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rows.</returns>
    public Task<IReadOnlyList<CatalogRow>> HandleAsync(CatalogQuery query, CancellationToken cancellationToken) =>
        readModel.QueryAsync(query ?? new CatalogQuery(), cancellationToken);
}

/// <summary>A media file of the detail view.</summary>
/// <param name="Id">File id.</param>
/// <param name="PartNumber">Part number.</param>
/// <param name="AbsolutePath">Absolute path (read only).</param>
/// <param name="SizeBytes">Size.</param>
/// <param name="Profile">Technical profile, when probed.</param>
/// <param name="ProbeError">Probe error, when failed.</param>
public sealed record MediaFileView(MediaFileId Id, int PartNumber, string AbsolutePath, long SizeBytes, TechnicalProfile? Profile, string? ProbeError);

/// <summary>A captured image of the detail view.</summary>
/// <param name="Kind">Sampled or native crop.</param>
/// <param name="Index">1-based index.</param>
/// <param name="PartNumber">Part number.</param>
/// <param name="Timestamp">Position.</param>
/// <param name="ImagePath">Absolute native image path.</param>
/// <param name="ThumbnailPath">Absolute thumbnail path.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
/// <param name="Metrics">Metrics.</param>
/// <param name="TonemapMethod">HDR conversion.</param>
/// <param name="AiNote">The AI's note about this frame, if any.</param>
public sealed record FrameView(
    FrameKind Kind, int Index, int PartNumber, TimeSpan Timestamp, string ImagePath, string ThumbnailPath, int Width, int Height,
    FrameMetrics Metrics, TonemapMethod TonemapMethod, string? AiNote);

/// <summary>An AI verdict of the detail view.</summary>
/// <param name="Score">Score.</param>
/// <param name="SourceType">Source.</param>
/// <param name="Confidence">Confidence.</param>
/// <param name="Flags">Flags.</param>
/// <param name="Reason">Reason.</param>
/// <param name="ModelId">Model.</param>
/// <param name="PromptVersion">Prompt version.</param>
/// <param name="IsSecondOpinion">Second opinion flag.</param>
/// <param name="IsEffective">Whether this verdict is the one used for scoring.</param>
/// <param name="AssessedAtUtc">Time.</param>
/// <param name="UsageRecordId">Usage record.</param>
/// <param name="FrameNotes">Per-frame notes of the model.</param>
/// <param name="EffectiveOf">For the verdict used for scoring: how many verdicts of its model and prompt version it is the middle of; 0 otherwise.</param>
/// <param name="EffectiveAiScore">For the verdict used for scoring: the AI score that counts (the median — with two in the middle their mean); 0 otherwise.</param>
public sealed record VerdictView(
    QualityScore Score, SourceType SourceType, double Confidence, QualityFlags Flags, string Reason, string ModelId,
    string PromptVersion, bool IsSecondOpinion, bool IsEffective, DateTime AssessedAtUtc, AiUsageRecordId? UsageRecordId,
    IReadOnlyList<FrameNote> FrameNotes, int EffectiveOf = 0, double EffectiveAiScore = 0);

/// <summary>One analysis in the history tab.</summary>
/// <param name="Id">Analysis id.</param>
/// <param name="Status">Status.</param>
/// <param name="CreatedAtUtc">Created.</param>
/// <param name="FinalScore">Final score.</param>
/// <param name="Tier">Tier.</param>
/// <param name="IsProvisional">Provisional flag.</param>
/// <param name="VerdictCount">Number of AI verdicts.</param>
/// <param name="FailureReason">Failure reason.</param>
public sealed record AnalysisHistoryEntry(
    QualityAnalysisId Id, AnalysisStatus Status, DateTime CreatedAtUtc, QualityScore? FinalScore, QualityTier? Tier,
    bool IsProvisional, int VerdictCount, string? FailureReason);

/// <summary>Everything the item detail page shows.</summary>
/// <param name="Id">Item id.</param>
/// <param name="LibraryId">Library id.</param>
/// <param name="LibraryName">Library name.</param>
/// <param name="LibraryKind">Library kind.</param>
/// <param name="Kind">Item kind.</param>
/// <param name="Title">Title info.</param>
/// <param name="Episode">Episode info.</param>
/// <param name="AbsoluteFolder">Absolute folder.</param>
/// <param name="Files">Files.</param>
/// <param name="Subtitles">Subtitle files.</param>
/// <param name="PosterPath">Absolute poster path.</param>
/// <param name="TechnicalScore">Technical score.</param>
/// <param name="Quality">Current quality summary.</param>
/// <param name="UserVerdict">The user's verdict.</param>
/// <param name="CurrentAnalysisId">Current analysis.</param>
/// <param name="Frames">Frames of the current analysis.</param>
/// <param name="Verdicts">AI verdicts of the current analysis.</param>
/// <param name="History">All analyses.</param>
public sealed record MediaItemDetail(
    MediaItemId Id,
    LibraryId LibraryId,
    string LibraryName,
    LibraryKind LibraryKind,
    MediaItemKind Kind,
    TitleInfo Title,
    EpisodeInfo? Episode,
    string AbsoluteFolder,
    IReadOnlyList<MediaFileView> Files,
    IReadOnlyList<SubtitleFile> Subtitles,
    string? PosterPath,
    QualityScore? TechnicalScore,
    QualitySummary? Quality,
    UserVerdict? UserVerdict,
    QualityAnalysisId? CurrentAnalysisId,
    IReadOnlyList<FrameView> Frames,
    IReadOnlyList<VerdictView> Verdicts,
    IReadOnlyList<AnalysisHistoryEntry> History);

/// <summary>Loads the item detail.</summary>
public sealed class GetMediaItemDetailHandler(
    IMediaItemRepository items,
    ILibraryRepository libraries,
    IQualityAnalysisRepository analyses,
    IFrameStore frameStore)
{
    /// <summary>Loads the detail.</summary>
    /// <param name="id">Item id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The detail, or <see langword="null"/> when the item does not exist.</returns>
    public async Task<MediaItemDetail?> HandleAsync(MediaItemId id, CancellationToken cancellationToken)
    {
        var item = await items.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            return null;
        }

        var library = await libraries.GetAsync(item.LibraryId, cancellationToken).ConfigureAwait(false)
                      ?? throw new InvalidOperationException($"Library {item.LibraryId} of item {id} is missing.");
        var history = await analyses.GetHistoryAsync(id, cancellationToken).ConfigureAwait(false);
        var current = history.FirstOrDefault(a => a.Status != AnalysisStatus.Superseded);
        var effective = current?.EffectiveVerdict;
        var effectiveOf = current?.EffectiveVerdictGroup.Count ?? 0;
        var effectiveScore = current?.EffectiveAiScore?.Value ?? 0;
        var notes = effective?.FrameNotes.GroupBy(n => n.Index).ToDictionary(g => g.Key, g => g.First().Note) ?? [];

        var frames = current?.Frames
            .OrderBy(f => f.Kind).ThenBy(f => f.Index)
            .Select(f => new FrameView(
                f.Kind, f.Index, f.PartNumber, f.Timestamp, frameStore.ToAbsolutePath(f.ImagePath), frameStore.ToAbsolutePath(f.ThumbnailPath),
                f.Width, f.Height, f.Metrics, f.TonemapMethod, f.Kind == FrameKind.Sampled ? notes.GetValueOrDefault(f.Index) : null))
            .ToList() ?? [];

        var verdicts = current?.AiVerdicts
            .OrderByDescending(v => v.AssessedAtUtc)
            .Select(v => new VerdictView(v.Score, v.SourceType, v.Confidence, v.Flags, v.Reason, v.ModelId, v.PromptVersion,
                v.IsSecondOpinion, ReferenceEquals(v, effective), v.AssessedAtUtc, v.UsageRecordId, v.FrameNotes,
                ReferenceEquals(v, effective) ? effectiveOf : 0, ReferenceEquals(v, effective) ? effectiveScore : 0))
            .ToList() ?? [];

        return new MediaItemDetail(
            item.Id,
            library.Id,
            library.Name,
            library.Kind,
            item.Kind,
            item.Title,
            item.Episode,
            library.ToAbsolutePath(item.RelativeFolder),
            item.Files.Select(f => new MediaFileView(f.Id, f.PartNumber, library.ToAbsolutePath(f.RelativePath), f.SizeBytes, f.TechnicalProfile, f.ProbeError)).ToList(),
            item.Subtitles,
            item.PosterRelativePath is null ? null : library.ToAbsolutePath(item.PosterRelativePath),
            item.TechnicalScore,
            item.Quality,
            item.UserVerdict,
            current?.Id,
            frames,
            verdicts,
            history.Select(a => new AnalysisHistoryEntry(a.Id, a.Status, a.CreatedAtUtc, a.FinalScore, a.Tier, a.IsProvisional, a.AiVerdicts.Count, a.FailureReason)).ToList());
    }
}

/// <summary>Sets or clears the user's verdict.</summary>
/// <param name="ItemId">Item.</param>
/// <param name="Kind">Verdict, or <see langword="null"/> to clear.</param>
/// <param name="Note">Optional note.</param>
public sealed record SetUserVerdictCommand(MediaItemId ItemId, UserVerdictKind? Kind, string? Note);

/// <summary>Handles <see cref="SetUserVerdictCommand"/>.</summary>
public sealed class SetUserVerdictHandler(IMediaItemRepository items, IUnitOfWork unitOfWork, IClock clock)
{
    /// <summary>Stores the verdict.</summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success or not found.</returns>
    public async Task<Result> HandleAsync(SetUserVerdictCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var item = await items.GetAsync(command.ItemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            return Result.Failure(new Error("Item.NotFound", $"Item {command.ItemId} does not exist."));
        }

        if (command.Kind is { } kind)
        {
            item.SetUserVerdict(kind, command.Note, clock.UtcNow);
        }
        else
        {
            item.ClearUserVerdict(clock.UtcNow);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }
}
