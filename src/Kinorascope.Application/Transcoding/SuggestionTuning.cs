using Kinorascope.Application.Settings;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>What <i>Analyse &amp; suggest</i> learned from the finished encodes.</summary>
/// <param name="Aims">The aim offset of each encoder from the verified encodes (C1).</param>
/// <param name="VerifiedEncodes">Verified encodes whose analysis measured their CRF (the basis of C1; failed measurements left out).</param>
/// <param name="LearnedPerDoubling">The balanced threshold learned from the user's choices (C2), or <see langword="null"/>.</param>
/// <param name="Choices">The user's choices counted (C2).</param>
public sealed record SuggestionTuning(IReadOnlyList<EncoderAim> Aims, int VerifiedEncodes, double? LearnedPerDoubling, int Choices)
{
    /// <summary>Gets nothing learned.</summary>
    public static SuggestionTuning None { get; } = new([], 0, null, 0);

    /// <summary>Returns the rules of an analysis from the user's settings and what was learned (the ceiling holds for the film).</summary>
    /// <param name="target">The VMAF target.</param>
    /// <param name="encode">Settings → Encode.</param>
    /// <param name="wholeSource">Whether the only sample is the whole source (a short GoPro clip): what is measured is the film, no aim.</param>
    /// <returns>The rules.</returns>
    public SuggestRules RulesFor(double target, EncodeSettings? encode, bool wholeSource = false)
    {
        var perDoubling = encode?.BalancePerDoubling ?? SuggestRules.DefaultPerDoubling;
        var learned = perDoubling > 0 && encode?.LearnFromChoices != false && LearnedPerDoubling is { } value ? value : (double?)null;
        return new SuggestRules(
            target,
            encode?.WeakestSampleMargin ?? SuggestRules.DefaultWeakestMargin,
            learned ?? perDoubling,
            encode?.BalanceCeilingAbove ?? SuggestRules.DefaultCeilingAbove,
            encode?.SuggestChoice ?? SuggestChoice.Balanced,
            encode?.CalibrateFromVerifications != false && !wholeSource ? Aims : [],
            learned is null ? 0 : Choices,
            FilmCeiling: true);
    }
}

/// <summary>
/// Reads what the finished encodes teach <i>Analyse &amp; suggest</i>: the verified VMAF of each film against
/// what its analysis promised (C1) and the CRF the user encoded among the measured ones (C2 — only suggestions made by the current rules,
/// since <see cref="EncodeSettings.LearnSinceUtc"/>).
/// </summary>
/// <param name="entries">Queue repository.</param>
/// <param name="settings">Settings.</param>
public sealed class GetSuggestionTuningHandler(ITranscodeEntryRepository entries, ISettingsStore settings)
{
    /// <summary>How many finished encodes are read.</summary>
    private const int Recent = 200;

    /// <summary>Reads what the films' encodes taught.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was learned.</returns>
    public Task<SuggestionTuning> HandleAsync(CancellationToken cancellationToken) => HandleAsync(EncodeSourceKind.Film, cancellationToken);

    /// <summary>
    /// Reads what the encodes of one kind taught — films and GoPro clips learn apart: a clip measured whole promises exactly
    /// what it gets, so it never calibrates the aim.
    /// </summary>
    /// <param name="kind">The kind of source.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was learned.</returns>
    public async Task<SuggestionTuning> HandleAsync(EncodeSourceKind kind, CancellationToken cancellationToken)
    {
        var finished = await entries.GetFinishedAsync(null, Recent, cancellationToken).ConfigureAwait(false);
        var since = settings.Current.Encode?.LearnSinceUtc;
        var verified = new List<VerifiedEncode>();
        var choices = new List<OwnerChoice>();
        foreach (var entry in finished)
        {
            // An output that did not pass the check says nothing about the encoder: its VMAF measured misplaced pictures.
            if (entry.Kind != kind || entry.State is not (TranscodeState.Completed or TranscodeState.CompletedWithWarnings) || entry.IsNotVerified ||
                entry.Suggestion is not { } suggestion || entry.FinishedAtUtc is not { } finishedAt)
            {
                continue;
            }

            if (!suggestion.WholeSource && entry.Result?.VmafMean is { } measured && SuggestionLearning.Promised(suggestion, entry.Settings) is { } promised)
            {
                verified.Add(new VerifiedEncode(entry.Settings.Encoder, promised, measured, finishedAt));
            }

            if ((since is null || finishedAt >= since) && SuggestionLearning.ChoiceThreshold(suggestion, entry.Settings) is { } threshold)
            {
                choices.Add(new OwnerChoice(threshold, finishedAt));
            }
        }

        var (learned, count) = SuggestionLearning.Learn(choices);
        return new SuggestionTuning(SuggestionLearning.Calibrate(verified), verified.Count(encode => Math.Abs(encode.Difference) <= SuggestionLearning.OutlierDifference),
            learned, count);
    }
}
