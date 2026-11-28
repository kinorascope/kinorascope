using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Analysis.Dataset;

/// <summary>
/// Exports everything recorded per film — technical profile, FFmpeg frame metrics, metrics evaluation, every AI call with what
/// was sent and received, verdicts, score breakdown, AI priority and the user's verdict — as an analysis dataset.
/// </summary>
/// <param name="LibraryId">The library, or <see langword="null"/> for all libraries.</param>
/// <param name="FolderName">Export folder name; default <c>dataset-yyyyMMdd-HHmmss</c>.</param>
public sealed record ExportAnalysisDatasetCommand(LibraryId? LibraryId, string? FolderName = null);

/// <summary>Result of an export.</summary>
/// <param name="Folder">Absolute export folder.</param>
/// <param name="Items">Items written.</param>
/// <param name="Frames">Frame rows written.</param>
/// <param name="AiCalls">AI call rows written.</param>
/// <param name="Rejections">Rejected capture attempts written.</param>
/// <param name="Duration">Wall-clock duration.</param>
public sealed record DatasetExportReport(string Folder, int Items, int Frames, int AiCalls, int Rejections, TimeSpan Duration);

/// <summary>Handles <see cref="ExportAnalysisDatasetCommand"/>.</summary>
public sealed class ExportAnalysisDatasetHandler(
    ILibraryRepository libraries,
    IAnalysisDatasetSource source,
    IExportWriter writer,
    IClock clock,
    ILogger<ExportAnalysisDatasetHandler> logger)
{
    /// <summary>JSON options of <c>items.jsonl</c> (camelCase, enums as names, one record per line).</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false,
    };

    /// <summary>Runs the export.</summary>
    /// <param name="command">The command.</param>
    /// <param name="progress">Receives the number of written items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report.</returns>
    public async Task<DatasetExportReport> HandleAsync(ExportAnalysisDatasetCommand command, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var stopwatch = Stopwatch.StartNew();
        var now = clock.UtcNow;
        var targets = (await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(l => command.LibraryId is null || l.Id == command.LibraryId)
            .ToList();
        if (targets.Count == 0)
        {
            throw new InvalidOperationException($"Library {command.LibraryId} does not exist.");
        }

        var folder = writer.CreateFolder(command.FolderName ?? $"dataset-{now.ToLocalTime():yyyyMMdd-HHmmss}");
        int items = 0, frames = 0, calls = 0, rejections = 0;
        await using (var jsonl = folder.CreateText("items.jsonl"))
        await using (var itemCsv = folder.CreateText("items.csv"))
        await using (var frameCsv = folder.CreateText("frames.csv"))
        await using (var rejectionCsv = folder.CreateText("rejections.csv"))
        await using (var callCsv = folder.CreateText("ai-calls.csv"))
        {
            await itemCsv.WriteLineAsync(string.Join(',', DatasetRecordBuilder.ItemColumns)).ConfigureAwait(false);
            await frameCsv.WriteLineAsync(string.Join(',', DatasetRecordBuilder.FrameColumns)).ConfigureAwait(false);
            await rejectionCsv.WriteLineAsync(string.Join(',', DatasetRecordBuilder.RejectionColumns)).ConfigureAwait(false);
            await callCsv.WriteLineAsync(string.Join(',', DatasetRecordBuilder.CallColumns)).ConfigureAwait(false);

            foreach (var library in targets)
            {
                await foreach (var sourceItem in source.ReadAsync(library.Id, cancellationToken).ConfigureAwait(false))
                {
                    var record = DatasetRecordBuilder.Build(sourceItem);
                    await jsonl.WriteLineAsync(JsonSerializer.Serialize(record, JsonOptions)).ConfigureAwait(false);
                    await itemCsv.WriteLineAsync(DatasetRecordBuilder.ItemRow(record)).ConfigureAwait(false);
                    foreach (var row in DatasetRecordBuilder.FrameRows(record))
                    {
                        await frameCsv.WriteLineAsync(row).ConfigureAwait(false);
                        frames++;
                    }

                    foreach (var row in DatasetRecordBuilder.RejectionRows(record))
                    {
                        await rejectionCsv.WriteLineAsync(row).ConfigureAwait(false);
                        rejections++;
                    }

                    foreach (var row in DatasetRecordBuilder.CallRows(record))
                    {
                        await callCsv.WriteLineAsync(row).ConfigureAwait(false);
                        calls++;
                    }

                    if (++items % 500 == 0)
                    {
                        progress?.Report(items);
                    }
                }
            }
        }

        await using (var readme = folder.CreateText("README.md"))
        {
            await readme.WriteAsync(Readme(now, targets.Select(l => l.Name), items, frames, calls, rejections)).ConfigureAwait(false);
        }

        progress?.Report(items);
        var report = new DatasetExportReport(folder.AbsolutePath, items, frames, calls, rejections, stopwatch.Elapsed);
        logger.LogInformation(
            "Analysis dataset exported to {Folder}: {Items} items, {Frames} frames, {Rejections} rejections, {Calls} AI calls in {Duration}",
            report.Folder, report.Items, report.Frames, report.Rejections, report.AiCalls, report.Duration);
        return report;
    }

    private static string Readme(DateTime nowUtc, IEnumerable<string> libraryNames, int items, int frames, int calls, int rejections) =>
        string.Create(CultureInfo.InvariantCulture, $"""
            # Kinorascope analysis dataset

            Exported {nowUtc:yyyy-MM-dd HH:mm:ss} UTC · libraries: {string.Join(", ", libraryNames)} · {items} items · {frames} frames · {rejections} rejected attempts · {calls} AI calls.
            Schema `{DatasetItemRecord.CurrentSchema}` · policies `{TechnicalScoringPolicy.Version}`, `{MetricsScoringPolicy.Version}`, `{ScoringPolicy.Version}`, `{AiPriorityPolicy.Version}`.

            | File | One row per | Content |
            |---|---|---|
            | `items.jsonl` | item | everything: technical profile per file, current analysis and history (frames, metrics evaluation, rejections, score breakdown, verdicts), every AI call with what was sent/received, AI priority, seek status, owner verdict |
            | `items.csv` | item | flat features for spreadsheets/statistics: {string.Join(", ", DatasetRecordBuilder.ItemColumns)} |
            | `frames.csv` | captured frame (all analyses) | {string.Join(", ", DatasetRecordBuilder.FrameColumns)} |
            | `rejections.csv` | rejected capture attempt | {string.Join(", ", DatasetRecordBuilder.RejectionColumns)} |
            | `ai-calls.csv` | AI call | {string.Join(", ", DatasetRecordBuilder.CallColumns)} |

            Scores are 0.0–10.0. Numbers use `.` as decimal separator; times are UTC. Image paths are relative to `<DataFolder>\frames`.
            Calls recorded before the trace existed have empty request columns. Empty cell = unknown or not applicable.

            Excel with a comma-decimal Windows locale: do not double-click a CSV. Use *Data -> From Text/CSV*, file origin
            *65001: Unicode (UTF-8)*, delimiter *Comma*, and the decimal separator `.` in the import options.
            """);
}
