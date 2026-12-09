using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// How the items of a library are analysed: AI mode, frames per item, model, priority, series sampling.
/// </summary>
public sealed record AnalysisPolicy
{
    /// <summary>Lowest number of frames captured per item.</summary>
    public const int MinimumFramesPerItem = 1;

    /// <summary>Highest number of frames captured per item.</summary>
    public const int MaximumFramesPerItem = 5;

    private AnalysisPolicy(
        AiMode aiMode, int framesPerItem, string? modelAlias, LibraryPriority priority, SeriesSamplingMode seriesSampling)
    {
        AiMode = aiMode;
        FramesPerItem = framesPerItem;
        ModelAlias = modelAlias;
        Priority = priority;
        SeriesSampling = seriesSampling;
    }

    /// <summary>Gets which items receive an AI verdict.</summary>
    public AiMode AiMode { get; }

    /// <summary>Gets the number of frames captured per item (1–5).</summary>
    public int FramesPerItem { get; }

    /// <summary>
    /// Gets the model alias or id chosen for this library (e.g. <c>sonnet</c>, <c>opus</c>), or <see langword="null"/> when the library
    /// follows the default model of the settings.
    /// </summary>
    public string? ModelAlias { get; }

    /// <summary>Gets the queue priority of the library.</summary>
    public LibraryPriority Priority { get; }

    /// <summary>Gets the episode sampling rule (series libraries only).</summary>
    public SeriesSamplingMode SeriesSampling { get; }

    /// <summary>Creates a validated policy.</summary>
    /// <param name="aiMode">Which items receive an AI verdict.</param>
    /// <param name="framesPerItem">Frames per item (1–5).</param>
    /// <param name="modelAlias">Model alias or id, or <see langword="null"/> to follow the default model of the settings.</param>
    /// <param name="priority">Queue priority.</param>
    /// <param name="seriesSampling">Episode sampling rule.</param>
    /// <returns>The policy.</returns>
    public static AnalysisPolicy Create(
        AiMode aiMode, int framesPerItem, string? modelAlias, LibraryPriority priority, SeriesSamplingMode seriesSampling) =>
        new(
            aiMode,
            Guard.InRange(framesPerItem, MinimumFramesPerItem, MaximumFramesPerItem, nameof(framesPerItem)),
            modelAlias is null ? null : Guard.NotBlank(modelAlias, nameof(modelAlias)),
            priority,
            seriesSampling);

    /// <summary>The model the library's assessments use: its own choice, otherwise the default model of the settings.</summary>
    /// <param name="defaultModel">The default model of the settings.</param>
    /// <returns>The model alias or id.</returns>
    public string ModelOr(string defaultModel) => ModelAlias ?? defaultModel;

    /// <summary>Default policy for a standard-definition movie library (e.g. DivX): every item gets an AI verdict.</summary>
    /// <returns>The policy.</returns>
    public static AnalysisPolicy DefaultForStandardDefinition() =>
        Create(AiMode.AllItems, MaximumFramesPerItem, null, LibraryPriority.High, SeriesSamplingMode.OnePerEncodeGroup);

    /// <summary>Default policy for a high-definition movie library: AI only for suspects.</summary>
    /// <returns>The policy.</returns>
    public static AnalysisPolicy DefaultForHighDefinition() =>
        Create(AiMode.SuspectsOnly, MaximumFramesPerItem, null, LibraryPriority.Normal, SeriesSamplingMode.OnePerEncodeGroup);

    /// <summary>Default policy for a series library: AI for the sampled episodes.</summary>
    /// <returns>The policy.</returns>
    public static AnalysisPolicy DefaultForSeries() =>
        Create(AiMode.AllItems, MaximumFramesPerItem, null, LibraryPriority.Normal, SeriesSamplingMode.OnePerEncodeGroup);
}
