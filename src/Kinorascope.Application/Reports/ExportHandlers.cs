using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Reports;

/// <summary>Result of an export.</summary>
/// <param name="Folder">Absolute export folder.</param>
/// <param name="MainFile">Absolute path of the main file (CSV or HTML).</param>
/// <param name="Rows">Exported rows / items.</param>
/// <param name="Duration">Duration.</param>
public sealed record ExportResult(string Folder, string MainFile, int Rows, TimeSpan Duration);

/// <summary>Exports any filtered catalogue grid to CSV.</summary>
/// <param name="catalog">Catalogue read model.</param>
/// <param name="writer">Export writer (data folder only — Rule #1).</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExportCatalogCsvHandler(ICatalogReadModel catalog, IExportWriter writer, IClock clock, ILogger<ExportCatalogCsvHandler> logger)
{
    /// <summary>File name of the CSV.</summary>
    public const string FileName = "catalog.csv";

    /// <summary>Writes the rows of a query.</summary>
    /// <param name="query">The grid's query (filters and sort).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="format">CSV format; the user's culture (Excel) by default in the app, invariant otherwise.</param>
    /// <returns>The export result.</returns>
    public async Task<ExportResult> HandleAsync(CatalogQuery query, CancellationToken cancellationToken, CsvFormat? format = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        format ??= CsvFormat.Invariant;
        var stopwatch = Stopwatch.StartNew();
        var rows = await catalog.QueryAsync(query, cancellationToken).ConfigureAwait(false);
        var folder = writer.CreateFolder($"catalog-{clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}");
        using (var csv = folder.CreateText(FileName, byteOrderMark: true))
        {
            await csv.WriteLineAsync(Csv.Line(format,
                "library", "title", "year", "episode_or_display_title", "edition", "collection", "format", "resolution_class", "hdr", "codec",
                "width", "height", "bitrate_bps", "bits_per_pixel", "duration_s", "size_bytes", "parts", "technical", "metrics", "ai",
                "final", "tier", "source_type", "cam_suspect", "flags", "analysis_state", "user_verdict", "presence", "folder")).ConfigureAwait(false);
            foreach (var r in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await csv.WriteLineAsync(Csv.Line(format,
                    r.LibraryName, r.Title, r.Year, r.DisplayTitle, r.Edition, r.CollectionName, r.FormatLabel, r.ResolutionClass, r.HdrFormat, r.VideoCodec,
                    r.Width, r.Height, r.OverallBitrate, r.BitsPerPixel, r.DurationSeconds, r.TotalSizeBytes, r.PartCount, r.TechnicalScore?.Value,
                    r.MetricsScore?.Value, r.AiScore?.Value, r.FinalScore?.Value, r.Tier, r.SourceType, r.IsCamSuspect, r.Flags, r.AnalysisState,
                    r.UserVerdict, r.Presence, r.AbsoluteFolder)).ConfigureAwait(false);
            }
        }

        logger.LogInformation("Exported {Rows} catalogue rows to {Folder}", rows.Count, folder.AbsolutePath);
        return new ExportResult(folder.AbsolutePath, Path.Combine(folder.AbsolutePath, FileName), rows.Count, stopwatch.Elapsed);
    }
}

/// <summary>
/// Writes the static HTML report "Titles to replace": items marked <em>to replace</em> or <em>confirmed bad</em>
/// by the user and the CAM suspects nobody has reviewed yet, each with its thumbnail (copied next to the report, so the
/// folder can be opened anywhere), scores, source type and folder.
/// </summary>
/// <param name="catalog">Catalogue read model.</param>
/// <param name="writer">Export writer (data folder only — Rule #1).</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExportReplaceReportHandler(ICatalogReadModel catalog, IExportWriter writer, IClock clock, ILogger<ExportReplaceReportHandler> logger)
{
    /// <summary>File name of the report.</summary>
    public const string FileName = "titles-to-replace.html";

    /// <summary>Writes the report.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The export result.</returns>
    public async Task<ExportResult> HandleAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var toReplace = await catalog.QueryAsync(new CatalogQuery { UserVerdict = UserVerdictKind.ToReplace }, cancellationToken).ConfigureAwait(false);
        var confirmedBad = await catalog.QueryAsync(new CatalogQuery { UserVerdict = UserVerdictKind.ConfirmedBad }, cancellationToken).ConfigureAwait(false);
        var suspects = await catalog.QueryAsync(new CatalogQuery { CamSuspectsOnly = true, WithoutUserVerdict = true }, cancellationToken).ConfigureAwait(false);

        var now = clock.UtcNow.ToLocalTime();
        var folder = writer.CreateFolder($"report-{now:yyyyMMdd-HHmmss}");
        var sections = new (string Title, string Note, IReadOnlyList<CatalogRow> Rows)[]
        {
            ("To replace", "Marked “to replace” in the review.", toReplace),
            ("Confirmed bad", "Confirmed as bad (a screen recording or unwatchable) in the review.", confirmedBad),
            ("Screen-recording suspects not reviewed yet", "Flagged by the analysis; not reviewed yet.", suspects),
        };

        var html = new StringBuilder();
        html.Append("<!doctype html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><title>Kinorascope — titles to replace</title>\n<style>")
            .Append(Css)
            .Append("</style></head><body>\n")
            .Append(CultureInfo.InvariantCulture, $"<h1>Titles to replace</h1><p class=\"meta\">Kinorascope report · {now:yyyy-MM-dd HH:mm} · ")
            .Append(CultureInfo.InvariantCulture, $"{toReplace.Count} to replace · {confirmedBad.Count} confirmed bad · {suspects.Count} unreviewed suspects</p>\n");

        foreach (var (title, note, rows) in sections)
        {
            html.Append(CultureInfo.InvariantCulture, $"<h2>{Encode(title)} <span class=\"count\">{rows.Count}</span></h2><p class=\"meta\">{Encode(note)}</p>\n");
            if (rows.Count == 0)
            {
                html.Append("<p class=\"empty\">None.</p>\n");
                continue;
            }

            html.Append("<table><thead><tr><th></th><th>Title</th><th>Library</th><th>Format</th><th>Final</th><th>AI</th><th>Source</th><th>Folder</th></tr></thead><tbody>\n");
            foreach (var row in rows.OrderBy(r => r.LibraryName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.FinalScore?.Tenths ?? int.MaxValue))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var thumbnail = CopyThumbnail(folder, row);
                html.Append("<tr><td class=\"thumb\">")
                    .Append(thumbnail is null ? string.Empty : $"<img src=\"{Encode(thumbnail)}\" alt=\"\">")
                    .Append(CultureInfo.InvariantCulture, $"</td><td><b>{Encode(row.DisplayTitle)}</b></td><td>{Encode(row.LibraryName)}</td>")
                    .Append(CultureInfo.InvariantCulture, $"<td>{Encode(Format(row))}</td>")
                    .Append(CultureInfo.InvariantCulture, $"<td class=\"score {TierClass(row.Tier)}\">{Encode(row.FinalScore?.ToString() ?? "—")}</td>")
                    .Append(CultureInfo.InvariantCulture, $"<td>{Encode(row.AiScore?.ToString() ?? "—")}</td>")
                    .Append(CultureInfo.InvariantCulture, $"<td>{Encode(SourceName(row.SourceType))}{(row.IsCamSuspect ? " <span class=\"flag\">Screen-recording suspect</span>" : string.Empty)}</td>")
                    .Append(CultureInfo.InvariantCulture, $"<td class=\"path\">{Encode(row.AbsoluteFolder)}</td></tr>\n");
            }

            html.Append("</tbody></table>\n");
        }

        html.Append("<p class=\"meta\">Scores 0.0–10.0 (one decimal). The media folders were only read — nothing was changed.</p></body></html>\n");
        using (var file = folder.CreateText(FileName))
        {
            await file.WriteAsync(html.ToString()).ConfigureAwait(false);
        }

        var total = toReplace.Count + confirmedBad.Count + suspects.Count;
        logger.LogInformation("Wrote the 'titles to replace' report with {Count} items to {Folder}", total, folder.AbsolutePath);
        return new ExportResult(folder.AbsolutePath, Path.Combine(folder.AbsolutePath, FileName), total, stopwatch.Elapsed);
    }

    private const string Css =
        "body{font-family:'Segoe UI',sans-serif;margin:32px;color:#1b1b1b;background:#fafafa}h1{margin:0 0 4px}h2{margin:28px 0 4px}" +
        ".meta{color:#666;margin:0 0 12px}.count{background:#e8e8e8;border-radius:10px;padding:1px 9px;font-size:.7em;vertical-align:middle}" +
        "table{border-collapse:collapse;width:100%;background:#fff;box-shadow:0 1px 2px rgba(0,0,0,.08)}th,td{padding:6px 10px;border-bottom:1px solid #eee;text-align:left;vertical-align:middle}" +
        "th{background:#f3f3f3;font-weight:600}.thumb img{width:160px;border-radius:4px;display:block}.path{font-family:Consolas,monospace;font-size:.85em;color:#555}" +
        ".score{font-weight:700}.unwatchable{color:#c42b1c}.bad{color:#c53b3b}.poor{color:#e08b00}.standard{color:#8a929b}.good{color:#0fa958}.excellent{color:#0067c0}" +
        ".flag{background:#c53b3b;color:#fff;border-radius:4px;padding:0 6px;font-size:.8em}.empty{color:#888}";

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private static string TierClass(QualityTier? tier) => tier?.ToString().ToLowerInvariant() ?? string.Empty;

    /// <summary>A source type in the words the app shows (the report is English, like the app's texts).</summary>
    /// <param name="source">The source type.</param>
    /// <returns>Its name.</returns>
    private static string SourceName(SourceType? source) => source switch
    {
        null => "—",
        SourceType.Cam => "Screen recording",
        SourceType.Telesync => "Screen recording, direct sound",
        SourceType.Screener => "Preview copy",
        SourceType.Vhs => "VHS",
        SourceType.TvRip => "TV recording",
        SourceType.DvdRip => "From DVD",
        SourceType.WebRip => "Web (re-encoded)",
        SourceType.WebDl => "Web (original)",
        SourceType.BluRay => "Blu-ray",
        SourceType.Remux => "Remux",
        SourceType.Upscale => "Upscale",
        _ => "Unknown",
    };

    private static string Format(CatalogRow row)
    {
        var parts = new List<string>();
        if (row.FormatLabel is { } label)
        {
            parts.Add(label);
        }

        if (row.Width is { } w && row.Height is { } h)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{w}×{h}"));
        }

        if (row.VideoCodec is { } codec)
        {
            parts.Add(codec);
        }

        return string.Join(" · ", parts);
    }

    private string? CopyThumbnail(IExportFolder folder, CatalogRow row)
    {
        if (row.ThumbnailPath is not { } source)
        {
            return null;
        }

        try
        {
            return folder.CopyInto(source, "thumbs", $"{row.Id}{Path.GetExtension(source)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Thumbnail of {Title} could not be copied into the report", row.DisplayTitle);
            return null;
        }
    }
}

/// <summary>Exports the series roll-up as CSV: one line per season with the series average and the worst season.</summary>
/// <param name="reports">Report read model.</param>
/// <param name="writer">Export writer.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExportSeriesRollupHandler(IReportReadModel reports, IExportWriter writer, IClock clock, ILogger<ExportSeriesRollupHandler> logger)
{
    /// <summary>File name of the CSV.</summary>
    public const string FileName = "series-rollup.csv";

    /// <summary>Writes the roll-up.</summary>
    /// <param name="libraryId">Library filter, or <see langword="null"/> for all series libraries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="format">CSV format; the user's culture (Excel) in the app, invariant otherwise.</param>
    /// <returns>The export result.</returns>
    public async Task<ExportResult> HandleAsync(LibraryId? libraryId, CancellationToken cancellationToken, CsvFormat? format = null)
    {
        format ??= CsvFormat.Invariant;
        var stopwatch = Stopwatch.StartNew();
        var rollups = SeriesRollupPolicy.Compute(await reports.GetEpisodeScoresAsync(libraryId, cancellationToken).ConfigureAwait(false));
        var folder = writer.CreateFolder($"series-{clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}");
        var lines = 0;
        using (var csv = folder.CreateText(FileName, byteOrderMark: true))
        {
            await csv.WriteLineAsync(Csv.Line(format, "show", "show_year", "season", "episodes", "analysed", "season_min", "season_avg", "series_avg", "is_worst_season"))
                .ConfigureAwait(false);
            foreach (var series in rollups)
            {
                foreach (var season in series.Seasons)
                {
                    lines++;
                    await csv.WriteLineAsync(Csv.Line(format, series.Show, series.ShowYear, season.Season, season.Episodes, season.Analysed, season.Minimum?.Value,
                        season.Average?.Value, series.Average?.Value, ReferenceEquals(season, series.WorstSeason))).ConfigureAwait(false);
                }
            }
        }

        logger.LogInformation("Exported the series roll-up ({Shows} shows, {Seasons} seasons) to {Folder}", rollups.Count, lines, folder.AbsolutePath);
        return new ExportResult(folder.AbsolutePath, Path.Combine(folder.AbsolutePath, FileName), lines, stopwatch.Elapsed);
    }
}
