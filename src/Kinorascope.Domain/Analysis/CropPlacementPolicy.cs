using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>How much detail each cell of a frame holds: the frame cut into <paramref name="Columns"/> × <paramref name="Rows"/> cells, each
/// cell its mean gradient strength (0 = flat … 255 = strong edges everywhere), row by row.</summary>
/// <param name="Columns">Cells across.</param>
/// <param name="Rows">Cells down.</param>
/// <param name="Cells">The cells' values, row by row.</param>
public sealed record DetailMap(int Columns, int Rows, IReadOnlyList<byte> Cells)
{
    /// <summary>Gets a cell's value.</summary>
    /// <param name="column">The column.</param>
    /// <param name="row">The row.</param>
    /// <returns>The value.</returns>
    public byte this[int column, int row] => Cells[(row * Columns) + column];

    /// <summary>Gets whether the map has as many cells as it says.</summary>
    public bool IsComplete => Columns > 0 && Rows > 0 && Cells.Count == Columns * Rows;
}

/// <summary>Where a native crop starts in its frame (even pixel offsets).</summary>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
public readonly record struct CropOffset(int X, int Y);

/// <summary>
/// Which frames get a native 1:1 crop and where in the frame it lies. One crop from the middle of the sharpest frame judged a whole
/// film by whatever stood there — a close-up face in one film, a wide shot of grass in its sequel of the same make — so the crops come
/// from the sharpest frames, each where its frame shows the most detail. Pure.
/// </summary>
public static class CropPlacementPolicy
{
    /// <summary>Crops per analysis by default.</summary>
    public const int DefaultCropCount = 3;

    /// <summary>The fewest crops per analysis that can be asked for.</summary>
    public const int MinimumCropCount = 1;

    /// <summary>The most crops per analysis that can be asked for.</summary>
    public const int MaximumCropCount = 5;

    /// <summary>Picks the frames of the crops still missing: the sharpest sampled frames (lowest blur) that have no crop yet.</summary>
    /// <param name="sampled">The analysis's sampled frames.</param>
    /// <param name="crops">The crops it has.</param>
    /// <param name="wanted">How many crops it should have.</param>
    /// <returns>The frames to crop, sharpest first.</returns>
    public static IReadOnlyList<FrameSample> FramesForMissingCrops(IEnumerable<FrameSample> sampled, IEnumerable<FrameSample> crops, int wanted)
    {
        ArgumentNullException.ThrowIfNull(sampled);
        ArgumentNullException.ThrowIfNull(crops);
        var existing = crops.ToList();
        var missing = wanted - existing.Count;
        if (missing <= 0)
        {
            return [];
        }

        var cropped = existing.Select(crop => (crop.PartNumber, crop.Timestamp)).ToHashSet();
        return [.. sampled
            .Where(frame => !cropped.Contains((frame.PartNumber, frame.Timestamp)))
            .OrderBy(frame => frame.Metrics.Blur)
            .ThenBy(frame => frame.Index)
            .Take(missing)];
    }

    /// <summary>
    /// Places a crop where the frame shows the most detail: the window of the crop's size whose cells add up to the most edges; a tie
    /// (a flat frame) goes to the window nearest the middle. Without a usable map the crop lies in the middle.
    /// </summary>
    /// <param name="map">The frame's detail map, or <see langword="null"/>.</param>
    /// <param name="frameWidth">The frame's width.</param>
    /// <param name="frameHeight">The frame's height.</param>
    /// <param name="cropWidth">The crop's width.</param>
    /// <param name="cropHeight">The crop's height.</param>
    /// <returns>The crop's top-left corner, on even pixels inside the frame.</returns>
    public static CropOffset Place(DetailMap? map, int frameWidth, int frameHeight, int cropWidth, int cropHeight)
    {
        Guard.InRange(frameWidth, 2, int.MaxValue, nameof(frameWidth));
        Guard.InRange(frameHeight, 2, int.MaxValue, nameof(frameHeight));
        cropWidth = Math.Clamp(cropWidth, 2, frameWidth);
        cropHeight = Math.Clamp(cropHeight, 2, frameHeight);
        var centre = Even((frameWidth - cropWidth) / 2, (frameHeight - cropHeight) / 2, frameWidth, frameHeight, cropWidth, cropHeight);
        if (map is not { IsComplete: true } || (cropWidth == frameWidth && cropHeight == frameHeight))
        {
            return centre;
        }

        var cellWidth = (double)frameWidth / map.Columns;
        var cellHeight = (double)frameHeight / map.Rows;
        var windowColumns = Math.Clamp((int)Math.Round(cropWidth / cellWidth), 1, map.Columns);
        var windowRows = Math.Clamp((int)Math.Round(cropHeight / cellHeight), 1, map.Rows);

        // Summed-area table: the sum of any window in four look-ups.
        var sums = new long[map.Rows + 1, map.Columns + 1];
        for (var row = 0; row < map.Rows; row++)
        {
            for (var column = 0; column < map.Columns; column++)
            {
                sums[row + 1, column + 1] = map[column, row] + sums[row, column + 1] + sums[row + 1, column] - sums[row, column];
            }
        }

        long Sum(int column, int row) =>
            sums[row + windowRows, column + windowColumns] - sums[row, column + windowColumns] - sums[row + windowRows, column] + sums[row, column];

        var middleColumn = (map.Columns - windowColumns) / 2.0;
        var middleRow = (map.Rows - windowRows) / 2.0;
        (int Column, int Row) best = (0, 0);
        var bestSum = -1L;
        var bestDistance = double.MaxValue;
        for (var row = 0; row + windowRows <= map.Rows; row++)
        {
            for (var column = 0; column + windowColumns <= map.Columns; column++)
            {
                var sum = Sum(column, row);
                var distance = Math.Pow(column - middleColumn, 2) + Math.Pow(row - middleRow, 2);
                if (sum > bestSum || (sum == bestSum && distance < bestDistance))
                {
                    (best, bestSum, bestDistance) = ((column, row), sum, distance);
                }
            }
        }

        // The middle is as good as any window (a flat frame): the crop lies in the exact middle, not on the cells' grid.
        return bestSum <= Sum((map.Columns - windowColumns) / 2, (map.Rows - windowRows) / 2)
            ? centre
            : Even((int)Math.Round(best.Column * cellWidth), (int)Math.Round(best.Row * cellHeight), frameWidth, frameHeight, cropWidth, cropHeight);
    }

    private static CropOffset Even(int x, int y, int frameWidth, int frameHeight, int cropWidth, int cropHeight) =>
        new(Math.Clamp(x, 0, frameWidth - cropWidth) / 2 * 2, Math.Clamp(y, 0, frameHeight - cropHeight) / 2 * 2);
}
