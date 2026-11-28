namespace Kinorascope.Infrastructure.Imaging;

/// <summary>Reads the pixel dimensions from a JPEG header (SOF marker) without decoding the image.</summary>
public static class JpegDimensions
{
    /// <summary>Reads width and height.</summary>
    /// <param name="path">Absolute JPEG path.</param>
    /// <returns>The dimensions, or <see langword="null"/> when the header cannot be read (not a JPEG, truncated file).</returns>
    public static (int Width, int Height)? Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        try
        {
            if (stream.Length < 4 || reader.ReadByte() != 0xFF || reader.ReadByte() != 0xD8)
            {
                return null;
            }

            while (stream.Position < stream.Length)
            {
                if (reader.ReadByte() != 0xFF)
                {
                    continue;
                }

                var marker = reader.ReadByte();
                if (marker is 0xD8 or 0x01 or 0xFF || marker is >= 0xD0 and <= 0xD7)
                {
                    continue;
                }

                var length = (reader.ReadByte() << 8) | reader.ReadByte();
                if (marker is 0xC0 or 0xC1 or 0xC2)
                {
                    reader.ReadByte(); // precision
                    var height = (reader.ReadByte() << 8) | reader.ReadByte();
                    var width = (reader.ReadByte() << 8) | reader.ReadByte();
                    return width > 0 && height > 0 ? (width, height) : null;
                }

                if (length < 2)
                {
                    return null;
                }

                stream.Seek(length - 2, SeekOrigin.Current);
            }
        }
        catch (EndOfStreamException)
        {
            // Truncated file: no SOF marker before the end.
        }

        return null;
    }
}
