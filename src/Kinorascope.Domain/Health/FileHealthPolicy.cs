using System.Globalization;
using System.Text.RegularExpressions;
using Kinorascope.Domain.Catalog.Naming;

namespace Kinorascope.Domain.Health;

/// <summary>
/// Turns what a check measured into findings with a severity (a film may be ± 10 % from TMDB's length). Pure. The thresholds come
/// from real files: zeros in 0 of 40 good files, a missing index tail on files that play fine, a film whose audio is 26 s shorter
/// than its video by design. A film split into
/// several files (CD1, CD2 …) is one film: its length is all parts together (<see cref="EvaluateFilm"/>).
/// </summary>
public static partial class FileHealthPolicy
{
    /// <summary>A zero-filled share from which the file is damaged (smaller: only the last blocks).</summary>
    public const double ZeroProblemShare = 0.01;

    /// <summary>Picture bytes missing past the end from which the file is cut off.</summary>
    public const long CutOffBytes = 1_000_000;

    /// <summary>The video must reach this share of the container's duration.</summary>
    public const double VideoEndShare = 0.97;

    /// <summary>The first audio may end this many seconds before the video (and <see cref="AudioEndShare"/> of it).</summary>
    public const double AudioEndSeconds = 60;

    /// <summary>The first audio may end this share of the video earlier.</summary>
    public const double AudioEndShare = 0.05;

    /// <summary>A film's length may differ this much from TMDB's runtime.</summary>
    public const double FilmLengthTolerance = 0.10;

    /// <summary>An episode must reach this share of TMDB's runtime (TMDB's episode runtimes are rough).</summary>
    public const double EpisodeLengthShare = 0.70;

    /// <summary>A window this quiet is silence (LUFS).</summary>
    public const double SilenceLufs = -60;

    /// <summary>A left − right peak this low means the same signal on both channels (dB).</summary>
    public const double DualMonoDb = -60;

    /// <summary>A track whose median window is quieter than this is very quiet (LUFS).</summary>
    public const double VeryQuietLufs = -40;

    /// <summary>Unknown data after the end worth a note.</summary>
    public const long TrailingBytes = 1_000_000;

    /// <summary>Evaluates a measurement.</summary>
    /// <param name="measurement">What the check measured.</param>
    /// <returns>The findings, the most serious first.</returns>
    public static IReadOnlyList<HealthFinding> Evaluate(HealthMeasurement measurement)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        var findings = new List<HealthFinding>();
        var container = measurement.Container;
        var zeros = measurement.Zeros;
        var duration = measurement.Ends?.DurationSeconds;

        // Data that never arrived (an unfinished, preallocated download).
        if (zeros.StartsWithZeros || container.Kind == ContainerKind.Zeros)
        {
            findings.Add(new HealthFinding(HealthFindingKind.ZeroFilled, HealthSeverity.Problem, Share: zeros.Share, Value: 0, Detail: "start"));
        }
        else if (zeros.ZeroSamples > 0 || zeros.EndsWithZeros)
        {
            findings.Add(new HealthFinding(HealthFindingKind.ZeroFilled, zeros.Share >= ZeroProblemShare ? HealthSeverity.Problem : HealthSeverity.Warning,
                AtSeconds: zeros.FirstZeroAt is { } first && duration is { } d ? first * d : null, Share: zeros.Share, Value: zeros.FirstZeroAt));
        }

        // Zeros only at the very end (the index never written) leave the picture whole — a remux makes a good file of it.
        var damaged = findings.Any(finding => finding.Severity == HealthSeverity.Problem);
        if (container.MissingPictureBytes > CutOffBytes)
        {
            findings.Add(new HealthFinding(HealthFindingKind.CutOff, HealthSeverity.Problem, Value: container.MissingPictureBytes));
            damaged = true;
        }

        if (measurement.Ends is { } ends && ends.DurationSeconds > 0)
        {
            if (ends.VideoEndSeconds is { } videoEnd && videoEnd < ends.DurationSeconds * VideoEndShare)
            {
                findings.Add(new HealthFinding(HealthFindingKind.VideoEndsEarly, HealthSeverity.Problem, AtSeconds: videoEnd, Expected: ends.DurationSeconds));
                damaged = true;
            }

            var reference = ends.VideoEndSeconds ?? ends.DurationSeconds;
            if (ends.AudioEndSeconds is { } audioEnd && reference - audioEnd > Math.Max(AudioEndSeconds, reference * AudioEndShare))
            {
                findings.Add(new HealthFinding(HealthFindingKind.AudioEndsEarly, HealthSeverity.Warning, AtSeconds: audioEnd, Expected: reference));
            }
        }

        if (!measurement.HasVideo && container.Kind != ContainerKind.Zeros)
        {
            findings.Add(new HealthFinding(HealthFindingKind.NoVideo, HealthSeverity.Problem));
            damaged = true;
        }

        AddDecodeErrors(measurement, findings);
        AddLength(measurement, findings);
        AddAudio(measurement, findings);

        // A seek index is only worth rebuilding in a complete file.
        if (container.HasSeekIndex == false && !damaged)
        {
            findings.Add(new HealthFinding(HealthFindingKind.NoSeekIndex, HealthSeverity.Warning));
        }

        if (container.MissingIndexBytes > 0 && container.MissingPictureBytes <= CutOffBytes && !damaged)
        {
            findings.Add(new HealthFinding(HealthFindingKind.IndexTailMissing, HealthSeverity.Note, Value: container.MissingIndexBytes));
        }

        if (container.TrailingBytes > TrailingBytes)
        {
            findings.Add(new HealthFinding(HealthFindingKind.TrailingData, HealthSeverity.Note, Value: container.TrailingBytes));
        }

        if (SuggestedExtension(container.Kind) is { } extension && !Matches(container.Kind, measurement.Extension))
        {
            findings.Add(new HealthFinding(HealthFindingKind.WrongExtension, HealthSeverity.Note, Detail: extension));
        }

        return [.. findings.OrderByDescending(finding => finding.Severity)];
    }

    /// <summary>
    /// Evaluates what belongs to a whole film, not to one of its files: the length of all parts
    /// together against TMDB's runtime (± <see cref="FilmLengthTolerance"/>; a single file's length is <see cref="Evaluate"/>'s) and a
    /// part missing by the names — a gap in the parts' numbers (CD1 + CD3), or one file named as a disc (<c>CD2</c> alone). The caller
    /// adds the findings to the film's last part.
    /// </summary>
    /// <param name="parts">The film's files in part order.</param>
    /// <param name="expectedMinutes">TMDB's runtime, when known.</param>
    /// <returns>The findings of the film.</returns>
    public static IReadOnlyList<HealthFinding> EvaluateFilm(IReadOnlyList<FilmPartFile> parts, double? expectedMinutes)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var findings = new List<HealthFinding>();
        if (MissingParts(parts) is { } missing)
        {
            findings.Add(missing);
        }

        if (parts.Count > 1 && expectedMinutes is > 0 && parts.All(part => part.DurationSeconds is > 0))
        {
            var minutes = parts.Sum(part => part.DurationSeconds!.Value) / 60;
            if (Math.Abs(minutes - expectedMinutes.Value) > expectedMinutes.Value * FilmLengthTolerance)
            {
                findings.Add(new HealthFinding(HealthFindingKind.LengthDiffers, HealthSeverity.Warning, Value: Math.Round(minutes, 1), Expected: expectedMinutes,
                    Detail: parts.Count.ToString(CultureInfo.InvariantCulture)));
            }
        }

        return findings;
    }

    /// <summary>
    /// Judges a stored <see cref="HealthFindingKind.LengthDiffers"/> finding again with TMDB's runtime of now (the finding keeps a
    /// copy of TMDB's runtime, which must follow TMDB's data — refreshed after six months, removed when it cannot be): the measured
    /// minutes against the new runtime by the same rule as the check (a film ± <see cref="FilmLengthTolerance"/>, an episode under
    /// <see cref="EpisodeLengthShare"/>). Any other finding is returned unchanged.
    /// </summary>
    /// <param name="finding">The stored finding.</param>
    /// <param name="expectedMinutes">TMDB's runtime now, or <see langword="null"/> when TMDB's data is gone (the finding goes with it).</param>
    /// <param name="isEpisode">Whether the file is an episode.</param>
    /// <returns>The finding with the new runtime, or <see langword="null"/> when the length no longer differs or the runtime is gone.</returns>
    public static HealthFinding? ReviseLength(HealthFinding finding, double? expectedMinutes, bool isEpisode)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.Kind != HealthFindingKind.LengthDiffers)
        {
            return finding;
        }

        if (expectedMinutes is not > 0 || finding.Value is not { } minutes)
        {
            return null;
        }

        var expected = expectedMinutes.Value;
        var differs = isEpisode
            ? minutes < expected * EpisodeLengthShare
            : Math.Abs(minutes - expected) > expected * FilmLengthTolerance;
        return differs ? finding with { Expected = expected } : null;
    }

    /// <summary>Returns the extension a container should have (without the dot), or <see langword="null"/> when none is offered.</summary>
    /// <param name="kind">The container.</param>
    /// <returns>The extension.</returns>
    public static string? SuggestedExtension(ContainerKind kind) => kind switch
    {
        ContainerKind.Avi => "avi",
        ContainerKind.Matroska => "mkv",
        ContainerKind.Mp4 => "mp4",
        ContainerKind.Ogg => "ogm",
        ContainerKind.MpegPs => "mpg",
        ContainerKind.MpegTs => "ts",
        ContainerKind.Asf => "wmv",
        ContainerKind.Flv => "flv",
        _ => null,
    };

    /// <summary>Returns whether an extension fits a container (every usual name of it).</summary>
    /// <param name="kind">The container.</param>
    /// <param name="extension">The extension (without the dot).</param>
    /// <returns><see langword="true"/> when it fits, or the container is not recognised.</returns>
    public static bool Matches(ContainerKind kind, string? extension)
    {
        var ext = (extension ?? string.Empty).TrimStart('.').ToLowerInvariant();
        return kind switch
        {
            ContainerKind.Avi => ext is "avi" or "divx",
            ContainerKind.Matroska => ext is "mkv" or "mk3d" or "webm",
            ContainerKind.Mp4 => ext is "mp4" or "m4v" or "mov",
            ContainerKind.Ogg => ext is "ogm" or "ogg" or "ogv",
            ContainerKind.MpegPs => ext is "mpg" or "mpeg" or "vob",
            ContainerKind.MpegTs => ext is "ts" or "m2ts" or "mts",
            ContainerKind.Asf => ext is "wmv" or "asf",
            ContainerKind.Flv => ext is "flv",
            _ => true,
        };
    }

    /// <summary>Returns the worst severity of findings, or <see langword="null"/> when there is none.</summary>
    /// <param name="findings">The findings.</param>
    /// <returns>The verdict.</returns>
    public static HealthSeverity? Verdict(IEnumerable<HealthFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        return findings.Select(finding => (HealthSeverity?)finding.Severity).Max();
    }

    private static void AddDecodeErrors(HealthMeasurement measurement, List<HealthFinding> findings)
    {
        if (measurement.FullErrors is > 0)
        {
            findings.Add(new HealthFinding(HealthFindingKind.DecodeErrors, HealthSeverity.Problem, AtSeconds: measurement.FullFirstErrorAt,
                Value: measurement.FullErrors, Detail: measurement.FullFirstError));
            return;
        }

        var bad = measurement.Windows.Where(window => window.Errors > 0).ToList();
        if (bad.Count > 0)
        {
            findings.Add(new HealthFinding(HealthFindingKind.DecodeErrors, bad.Count >= 2 ? HealthSeverity.Problem : HealthSeverity.Warning,
                AtSeconds: bad[0].AtSeconds, Value: bad.Count, Expected: measurement.Windows.Count, Detail: bad[0].FirstError));
        }
    }

    private static void AddLength(HealthMeasurement measurement, List<HealthFinding> findings)
    {
        if (measurement.ExpectedMinutes is not > 0 || measurement.Ends?.DurationSeconds is not > 0)
        {
            return;
        }

        var minutes = measurement.Ends.DurationSeconds / 60;
        var expected = measurement.ExpectedMinutes.Value;
        var differs = measurement.IsEpisode
            ? minutes < expected * EpisodeLengthShare
            : Math.Abs(minutes - expected) > expected * FilmLengthTolerance;
        if (differs)
        {
            findings.Add(new HealthFinding(HealthFindingKind.LengthDiffers, HealthSeverity.Warning, Value: Math.Round(minutes, 1), Expected: expected));
        }
    }

    private static HealthFinding? MissingParts(IReadOnlyList<FilmPartFile> parts)
    {
        // Several files: every one numbered (CD, Disc, DVD, Part …) and a number missing below the highest.
        if (parts.Count > 1)
        {
            var numbers = parts.Select(part => PartNumberParser.Split(part.BaseName).PartNumber).ToList();
            if (numbers.Any(number => number is null) || numbers.Distinct().Count() != numbers.Count)
            {
                return null;
            }

            var highest = numbers.Max()!.Value;
            var gaps = Enumerable.Range(1, highest).Except(numbers.Select(number => number!.Value)).ToList();
            return gaps.Count == 0 ? null : PartMissing(highest, gaps);
        }

        // One file named as a disc: "Part 2" and "Vol. 2" are titles (Mockingjay - Part 2), DVD5 / DVD9 a disc format.
        if (parts.Count == 1 && LoneDisc().Match(parts[0].BaseName.Trim()) is { Success: true } match)
        {
            var number = int.Parse(match.Groups["part"].Value, CultureInfo.InvariantCulture);
            return number >= 1 ? PartMissing(number, [.. Enumerable.Range(1, number - 1)]) : null;
        }

        return null;
    }

    private static HealthFinding PartMissing(int highest, IReadOnlyList<int> gaps) =>
        new(HealthFindingKind.PartMissing, HealthSeverity.Warning, Value: highest, Detail: string.Join(",", gaps.Select(gap => gap.ToString(CultureInfo.InvariantCulture))));

    [GeneratedRegex(@"(?:^|[\s._-])(?:cd|disc|disk)[\s._-]*(?<part>\d{1,2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LoneDisc();

    private static void AddAudio(HealthMeasurement measurement, List<HealthFinding> findings)
    {
        // A track the decoder cannot open plays as silence in FFmpeg-based players (a sitcom episode: Vorbis in Ogg without its headers).
        if (measurement.AudioError is { } audioError)
        {
            findings.Add(new HealthFinding(HealthFindingKind.AudioUnreadable, HealthSeverity.Problem, Detail: audioError));
            return;
        }

        if (measurement.AudioChannels == 1)
        {
            findings.Add(new HealthFinding(HealthFindingKind.MonoOnly, HealthSeverity.Note));
        }

        var measured = measurement.Windows.Where(window => window.LoudnessLufs is not null).ToList();
        if (measurement.AudioChannels == 0 || measured.Count < 3)
        {
            return;
        }

        var loud = measured.Where(window => window.LoudnessLufs > SilenceLufs).ToList();
        if (loud.Count == 0)
        {
            findings.Add(new HealthFinding(HealthFindingKind.AudioSilent, HealthSeverity.Warning, Value: measured.Count));
            return;
        }

        var differences = loud.Where(window => window.LeftRightPeakDb is not null).ToList();
        if (measurement.AudioChannels >= 2 && differences.Count >= 3 && differences.All(window => window.LeftRightPeakDb <= DualMonoDb))
        {
            findings.Add(new HealthFinding(HealthFindingKind.DualMono, HealthSeverity.Note));
        }

        var levels = loud.Select(window => window.LoudnessLufs!.Value).Order().ToList();
        var median = levels[levels.Count / 2];
        if (loud.Count >= 3 && median < VeryQuietLufs)
        {
            findings.Add(new HealthFinding(HealthFindingKind.VeryQuiet, HealthSeverity.Note, Value: Math.Round(median, 1)));
        }
    }
}
