using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Transcoding;
using Kinorascope.Infrastructure.FileSystem;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>
/// The samples <i>Analyse &amp; suggest</i> measured for a film, as <c>samples.json</c> in its analysis folder (data folder
/// <c>temp\segments\{entry}\suggest</c>): written at once after every sample, so a stopped or interrupted analysis continues with the
/// first sample not measured yet. The file goes with the folder (a clean encode, <i>Clean temporary files…</i>).
/// </summary>
/// <param name="fileSystem">Guarded file system.</param>
/// <param name="logger">Logger.</param>
public sealed class JsonSuggestSampleStore(GuardedFileSystem fileSystem, ILogger<JsonSuggestSampleStore> logger) : ISuggestSampleStore
{
    /// <summary>The file name in the analysis folder.</summary>
    public const string FileName = "samples.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, MeasuredSample>> LoadAsync(string folder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path))
        {
            return new Dictionary<string, MeasuredSample>(StringComparer.Ordinal);
        }

        try
        {
            var text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var samples = JsonSerializer.Deserialize<List<MeasuredSample>>(text, Options) ?? [];
            return samples.Where(sample => !string.IsNullOrEmpty(sample.Key)).GroupBy(sample => sample.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.OrderByDescending(sample => sample.MeasuredUtc).First(), StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // The samples are measured again; nothing else depends on the file.
            logger.LogWarning(ex, "The measured samples in {Path} could not be read — they are measured again", path);
            return new Dictionary<string, MeasuredSample>(StringComparer.Ordinal);
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(string folder, IReadOnlyCollection<MeasuredSample> samples, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(samples);
        var path = Path.Combine(folder, FileName);
        try
        {
            fileSystem.CreateDirectory(folder);
            await fileSystem.WriteAllTextAtomicAsync(path, JsonSerializer.Serialize(samples.OrderBy(sample => sample.MeasuredUtc).ToList(), Options), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only the continuation after a stop is lost: the analysis itself goes on.
            logger.LogWarning(ex, "The measured samples could not be written to {Path}", path);
        }
    }
}
