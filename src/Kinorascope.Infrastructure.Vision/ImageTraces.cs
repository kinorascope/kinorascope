using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.Imaging;

namespace Kinorascope.Infrastructure.Vision;

/// <summary>What was sent of each image, for the call's trace: kind, index, position, pixel size and bytes.</summary>
public static class ImageTraces
{
    /// <summary>Describes the images as sent.</summary>
    /// <param name="images">The images of the request.</param>
    /// <returns>The image traces.</returns>
    public static IReadOnlyList<AiImageTrace> Describe(IReadOnlyList<VisionImage> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        return images.Select(image =>
            {
                // The trace is informational: an unreadable header must never block the AI call itself.
                (int Width, int Height)? size;
                try
                {
                    size = JpegDimensions.Read(image.AbsolutePath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    size = null;
                }

                var file = new FileInfo(image.AbsolutePath);
                return new AiImageTrace(image.Kind, image.Index, image.Timestamp.TotalSeconds, size?.Width, size?.Height, file.Exists ? file.Length : 0);
            })
            .ToList();
    }
}
