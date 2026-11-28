namespace Kinorascope.Domain.Transcoding;

/// <summary>A stretch of an encode whose pictures are not the original's.</summary>
/// <param name="Start">Where it starts in the film.</param>
/// <param name="End">Where it ends in the film.</param>
public sealed record PictureMismatch(TimeSpan Start, TimeSpan End);

/// <summary>What the comparison of an encode with its original found.</summary>
/// <param name="TypicalPsnr">The median of the seconds' PSNR in dB.</param>
/// <param name="LowestPsnr">The lowest second's PSNR in dB.</param>
/// <param name="Mismatches">The stretches whose pictures are not the original's.</param>
public sealed record PictureCheck(double TypicalPsnr, double LowestPsnr, IReadOnlyList<PictureMismatch> Mismatches)
{
    /// <summary>Gets a value indicating whether every stretch of the film shows the original's pictures.</summary>
    public bool Passed => Mismatches.Count == 0;
}

/// <summary>
/// Whether an encode shows the original's pictures at the right places (four parts of one film once held later pictures): every frame of the encode is compared with
/// the same frame of the original at 160×90 in grey. At that size an encode's loss nearly vanishes, while another picture — even one a few
/// frames off — is far away. Timestamps and frame counts cannot see this: a part that starts late still has the right count and times.
/// </summary>
public static class PictureCheckPolicy
{
    /// <summary>A second of the film below this PSNR (its median frame) does not show the original's picture.</summary>
    public const double MismatchPsnr = 30;

    /// <summary>The wrong seconds a stretch needs before it counts: a single odd second is no misplaced part.</summary>
    public const int MinimumWrongSeconds = 5;

    /// <summary>Wrong seconds this close belong to one stretch (a still shot inside a misplaced part matches by chance).</summary>
    public const int JoinWithinSeconds = 30;

    /// <summary>Checks the PSNR of every frame.</summary>
    /// <param name="psnr">PSNR of every frame in dB, in film order.</param>
    /// <param name="framesPerSecond">The frame rate.</param>
    /// <returns>The result.</returns>
    public static PictureCheck Check(IReadOnlyList<double> psnr, double framesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(psnr);
        var perSecond = Math.Max(1, (int)Math.Round(framesPerSecond));
        var seconds = new List<double>((psnr.Count / perSecond) + 1);
        for (var start = 0; start < psnr.Count; start += perSecond)
        {
            seconds.Add(Median(psnr.Skip(start).Take(perSecond).ToArray()));
        }

        if (seconds.Count == 0)
        {
            return new PictureCheck(0, 0, []);
        }

        var length = perSecond / (framesPerSecond > 0 ? framesPerSecond : perSecond);
        var mismatches = new List<PictureMismatch>();
        int? first = null;
        var last = 0;
        var wrong = 0;
        void Close()
        {
            if (first is { } from && wrong >= MinimumWrongSeconds)
            {
                mismatches.Add(new PictureMismatch(TimeSpan.FromSeconds(from * length), TimeSpan.FromSeconds((last + 1) * length)));
            }
        }

        for (var second = 0; second < seconds.Count; second++)
        {
            if (seconds[second] >= MismatchPsnr)
            {
                continue;
            }

            if (first is not null && second - last > JoinWithinSeconds)
            {
                Close();
                first = null;
                wrong = 0;
            }

            first ??= second;
            last = second;
            wrong++;
        }

        Close();
        return new PictureCheck(Median([.. seconds]), seconds.Min(), mismatches);
    }

    private static double Median(double[] values)
    {
        Array.Sort(values);
        var middle = values.Length / 2;
        return values.Length % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }
}
