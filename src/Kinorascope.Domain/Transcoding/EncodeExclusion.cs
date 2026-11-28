using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Transcoding;

/// <summary>Why a film is left out of the encode candidates.</summary>
public enum ExclusionReason
{
    /// <summary><i>Analyse &amp; suggest</i> found that re-encoding does not make it small enough at the quality asked for.</summary>
    DoesNotPayOff = 0,

    /// <summary>The user left it out.</summary>
    ChosenByUser = 1,
}

/// <summary>What the analysis measured when a film was left out: its suggestion in a few figures.</summary>
/// <param name="Encoder">The encoder of the suggestion.</param>
/// <param name="Crf">Its CRF.</param>
/// <param name="Vmaf">The samples' VMAF there.</param>
/// <param name="VmafTarget">The VMAF asked for.</param>
/// <param name="ExpectedBytes">The whole file expected there.</param>
/// <param name="SourceBytes">The original's file.</param>
/// <param name="MinimumSavingPercent">How much smaller than the original the film had to get (the required saving).</param>
/// <param name="TwoEncoders">Whether more than one encoder was searched (the text then names the encoder).</param>
/// <param name="AnalysedAtUtc">When the analysis ran.</param>
public sealed record ExclusionFinding(
    VideoEncoder Encoder,
    double Crf,
    double Vmaf,
    double VmafTarget,
    long ExpectedBytes,
    long SourceBytes,
    double MinimumSavingPercent,
    bool TwoEncoders,
    DateTime AnalysedAtUtc)
{
    /// <summary>Gets the file's change against the original in percent (−5 = 5 % smaller).</summary>
    public double ChangePercent => FileSizePolicy.ChangePercent(ExpectedBytes, SourceBytes);

    /// <summary>Returns the figures of a stored suggestion.</summary>
    /// <param name="suggestion">The suggestion.</param>
    /// <returns>The finding.</returns>
    public static ExclusionFinding Of(TranscodeSuggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        return new ExclusionFinding(suggestion.Settings.Encoder, suggestion.Best.Crf, suggestion.Best.Vmaf, suggestion.VmafTarget, suggestion.Estimate.ExpectedBytes,
            suggestion.SourceBytes, suggestion.MinimumSavingPercent, suggestion.TriedEncoders.Count > 1, suggestion.AnalysedAtUtc);
    }
}

/// <summary>
/// A film left out of the encode candidates — because <i>Analyse &amp; suggest</i> found it does not pay off, or because the user chose so. It
/// holds only for exactly the file it was made for (path and size): another release of the film in its place is a candidate again. Kept with
/// the analysis's figures, so the list of excluded films says why; the user takes a film back with <i>Return to candidates</i>.
/// </summary>
public sealed class EncodeExclusion : Entity<EncodeExclusionId>
{
    private EncodeExclusion(EncodeExclusionId id, MediaItemId? mediaItemId, string title, string path, long sizeBytes, ExclusionReason reason, ExclusionFinding? finding,
        DateTime excludedAtUtc)
        : base(id)
    {
        MediaItemId = mediaItemId;
        Title = title;
        Path = path;
        SizeBytes = sizeBytes;
        Reason = reason;
        Finding = finding;
        ExcludedAtUtc = excludedAtUtc;
    }

    private EncodeExclusion()
    {
        Title = string.Empty;
        Path = string.Empty;
    }

    /// <summary>Gets the catalogue item the file belongs to, if any.</summary>
    public MediaItemId? MediaItemId { get; private set; }

    /// <summary>Gets the title shown.</summary>
    public string Title { get; private set; }

    /// <summary>Gets the file's path.</summary>
    public string Path { get; private set; }

    /// <summary>Gets the file's size when it was left out.</summary>
    public long SizeBytes { get; private set; }

    /// <summary>Gets why the film is left out.</summary>
    public ExclusionReason Reason { get; private set; }

    /// <summary>Gets what the analysis measured, or <see langword="null"/> for a film left out without one.</summary>
    public ExclusionFinding? Finding { get; private set; }

    /// <summary>Gets when the film was left out (UTC).</summary>
    public DateTime ExcludedAtUtc { get; private set; }

    /// <summary>
    /// Leaves out a waiting film of the encode queue: <see cref="ExclusionReason.DoesNotPayOff"/> when its analysis found no file small enough
    /// (a GoPro clip's copied video is no such finding), otherwise <see cref="ExclusionReason.ChosenByUser"/> — with the analysis's figures when
    /// there is one.
    /// </summary>
    /// <param name="entry">The queue entry.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The exclusion.</returns>
    public static EncodeExclusion Of(TranscodeEntry entry, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var suggestion = entry.Suggestion;
        var reason = suggestion is { CopyVideo: false, FitsSizeLimit: false } ? ExclusionReason.DoesNotPayOff : ExclusionReason.ChosenByUser;
        return new EncodeExclusion(EncodeExclusionId.New(), entry.MediaItemId, entry.Title, entry.SourcePath, entry.SourceSizeBytes, reason,
            suggestion is null ? null : ExclusionFinding.Of(suggestion), Guard.Utc(nowUtc, nameof(nowUtc)));
    }

    /// <summary>Leaves out a catalogue file the user chose (from the candidates, without an analysis).</summary>
    /// <param name="mediaItemId">The catalogue item.</param>
    /// <param name="title">The title shown.</param>
    /// <param name="path">The file's path.</param>
    /// <param name="sizeBytes">The file's size.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    /// <returns>The exclusion.</returns>
    public static EncodeExclusion ByUser(MediaItemId? mediaItemId, string title, string path, long sizeBytes, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new EncodeExclusion(EncodeExclusionId.New(), mediaItemId, string.IsNullOrWhiteSpace(title) ? System.IO.Path.GetFileName(path) : title.Trim(), path,
            sizeBytes, ExclusionReason.ChosenByUser, null, Guard.Utc(nowUtc, nameof(nowUtc)));
    }

    /// <summary>Returns whether this exclusion holds for a file: the same path (any case) and the same size.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="sizeBytes">The file's size now.</param>
    /// <returns><see langword="true"/> when the file is left out.</returns>
    public bool AppliesTo(string path, long sizeBytes) => string.Equals(Path, path, StringComparison.OrdinalIgnoreCase) && SizeBytes == sizeBytes;
}
