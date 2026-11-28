using System.Globalization;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Controls;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>One row of the "what matters most" table: how strongly a setting moves quality, size and time (0–5).</summary>
/// <param name="Setting">The setting.</param>
/// <param name="Quality">Effect on quality.</param>
/// <param name="Size">Effect on the file size.</param>
/// <param name="Time">Effect on the encode time.</param>
/// <param name="Rule">The measured rule of thumb.</param>
public sealed record GuideRow(string Setting, int Quality, int Size, int Time, string Rule)
{
    /// <summary>Gets the quality effect as dots.</summary>
    public string QualityDots => Dots(Quality);

    /// <summary>Gets the size effect as dots.</summary>
    public string SizeDots => Dots(Size);

    /// <summary>Gets the time effect as dots.</summary>
    public string TimeDots => Dots(Time);

    private static string Dots(int value) => Strings.ResourceManager.GetString("Guide_Effect" + Math.Clamp(value, 0, 5), CultureInfo.CurrentCulture) ?? string.Empty;
}

/// <summary>
/// The settings guide: two charts of what
/// was measured on this film — quality vs. size (choosing the CRF) and quality vs. encode time with the size as the bubble (choosing
/// the speed) instead of one hard-to-read 3-D chart — the ranked table of the settings with the rules of thumb measured on the
/// user's PC, and how the quality is measured (VMAF scale, audio).
/// </summary>
public sealed class EncodeGuideViewModel
{
    /// <summary>Initializes a new instance of the <see cref="EncodeGuideViewModel"/> class.</summary>
    /// <param name="title">Film title.</param>
    /// <param name="sizePoints">Quality vs. size points.</param>
    /// <param name="timePoints">Quality vs. time points.</param>
    /// <param name="target">VMAF target.</param>
    /// <param name="probes">The probes of the last analysis (for the per-step facts).</param>
    /// <param name="chartLegend">The charts' legend (the encoders' names), or <see langword="null"/> for the x265 one.</param>
    public EncodeGuideViewModel(string title, IReadOnlyList<ChartPoint> sizePoints, IReadOnlyList<ChartPoint> timePoints, double target, IReadOnlyList<SuggestProbe> probes,
        string? chartLegend = null)
    {
        Title = string.Format(CultureInfo.CurrentCulture, "{0} — {1}", Strings.Guide_Title, title);
        SizePoints = [.. sizePoints];
        TimePoints = [.. timePoints];
        Target = target;
        FilmFacts = Facts(probes) ?? string.Empty;
        ChartLegend = chartLegend ?? SuggestionTexts.ChartLegend([]);
    }

    /// <summary>Gets the charts' legend.</summary>
    public string ChartLegend { get; }

    /// <summary>Gets the window title.</summary>
    public string Title { get; }

    /// <summary>Gets the quality vs. size points.</summary>
    public IReadOnlyList<ChartPoint> SizePoints { get; }

    /// <summary>Gets the quality vs. time points.</summary>
    public IReadOnlyList<ChartPoint> TimePoints { get; }

    /// <summary>Gets the VMAF target line.</summary>
    public double Target { get; }

    /// <summary>Gets a value indicating whether anything was measured on this film.</summary>
    public bool HasMeasurements => SizePoints.Count > 0;

    /// <summary>Gets what one CRF step does on this film (from the search probes), or an empty text.</summary>
    public string FilmFacts { get; }

    /// <summary>Gets the settings, most important first.</summary>
    public IReadOnlyList<GuideRow> Rows { get; } =
    [
        new(Strings.Guide_RowCrf, 4, 5, 1, Strings.Guide_RowCrfRule),
        new(Strings.Guide_RowContent, 2, 5, 2, Strings.Guide_RowContentRule),
        new(Strings.Guide_RowPreset, 2, 1, 5, Strings.Guide_RowPresetRule),
        new(Strings.Guide_RowEncoder, 2, 3, 5, Strings.Guide_RowEncoderRule),
        new(Strings.Guide_RowResolution, 0, 3, 4, Strings.Guide_RowResolutionRule),
        new(Strings.Guide_RowAudio, 1, 3, 0, Strings.Guide_RowAudioRule),
        new(Strings.Guide_RowTarget, 3, 5, 2, Strings.Guide_RowTargetRule),
        new(Strings.Guide_RowExtras, 1, 2, 1, Strings.Guide_RowExtrasRule),
    ];

    /// <summary>Returns the per-CRF-step change of size and VMAF from the search probes (same preset), or <see langword="null"/>.</summary>
    /// <param name="probes">The probes.</param>
    /// <returns>The text.</returns>
    internal static string? Facts(IReadOnlyList<SuggestProbe> probes)
    {
        // Each encoder on its own CRF scale (x265 21 ≈ AV1 18 — one span across both would be nonsense).
        var facts = probes.Where(probe => !probe.IsSpeedComparison && probe.Probe.BytesPerSecond > 0)
            .GroupBy(probe => probe.Encoder)
            .Select(group => (Encoder: group.Key, Search: group.OrderBy(probe => probe.Probe.Crf).ToList()))
            .Where(group => group.Search.Count >= 2 && group.Search[^1].Probe.Crf - group.Search[0].Probe.Crf >= 1)
            .ToList();
        if (facts.Count == 0)
        {
            return null;
        }

        return string.Join(" ", facts.Select(group =>
        {
            var search = group.Search;
            var steps = search[^1].Probe.Crf - search[0].Probe.Crf;
            var sizeRatio = search[^1].Probe.BytesPerSecond / search[0].Probe.BytesPerSecond;
            var perStepSize = 100 * (1 - Math.Pow(sizeRatio, 1 / steps));
            var perStepVmaf = (search[0].Probe.Vmaf - search[^1].Probe.Vmaf) / steps;
            return facts.Count > 1 || group.Encoder == VideoEncoder.SvtAv1
                ? string.Format(CultureInfo.CurrentCulture, Strings.Guide_FilmFactsEncoder, QualityPolicy.EncoderName(group.Encoder), perStepSize, perStepVmaf)
                : string.Format(CultureInfo.CurrentCulture, Strings.Guide_FilmFacts, perStepSize, perStepVmaf);
        }));
    }
}
