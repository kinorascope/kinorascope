using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Catalog;

/// <summary>A part of a file's details: the file itself, one stream, the chapters or the encoder.</summary>
public enum FileSectionKind
{
    /// <summary>The file and its container.</summary>
    General = 0,

    /// <summary>A video stream.</summary>
    Video = 1,

    /// <summary>An audio stream.</summary>
    Audio = 2,

    /// <summary>A subtitle stream.</summary>
    Subtitle = 3,

    /// <summary>An attachment (a font, a cover picture).</summary>
    Attachment = 4,

    /// <summary>Another stream (data, timecode).</summary>
    Data = 5,

    /// <summary>The chapters.</summary>
    Chapters = 6,

    /// <summary>The video encoder and its settings, as written into the video.</summary>
    Encoder = 7,
}

/// <summary>What one line of a file's details says (its label comes from the texts of the app; <see cref="Tag"/> names itself).</summary>
public enum FileFact
{
    /// <summary>A tag of the file or a stream, named by <see cref="FileDetailLine.Name"/>.</summary>
    Tag = 0,

    /// <summary>The container format.</summary>
    Format,

    /// <summary>The file size.</summary>
    Size,

    /// <summary>The duration.</summary>
    Duration,

    /// <summary>The bitrate (of the file or a stream).</summary>
    Bitrate,

    /// <summary>The codec.</summary>
    Codec,

    /// <summary>The codec's profile.</summary>
    Profile,

    /// <summary>The codec's level.</summary>
    Level,

    /// <summary>Width × height.</summary>
    Resolution,

    /// <summary>Display and sample aspect ratio.</summary>
    AspectRatio,

    /// <summary>Frame rate.</summary>
    FrameRate,

    /// <summary>Number of frames.</summary>
    FrameCount,

    /// <summary>Bit depth.</summary>
    BitDepth,

    /// <summary>Pixel format.</summary>
    PixelFormat,

    /// <summary>Colour range, matrix, primaries and transfer.</summary>
    Colour,

    /// <summary>Chroma location.</summary>
    ChromaLocation,

    /// <summary>Field order (progressive or interlaced).</summary>
    FieldOrder,

    /// <summary>HDR mastering display (primaries, luminance).</summary>
    MasteringDisplay,

    /// <summary>HDR content light level (MaxCLL / MaxFALL).</summary>
    ContentLightLevel,

    /// <summary>Dolby Vision configuration.</summary>
    DolbyVision,

    /// <summary>HDR10+ dynamic metadata.</summary>
    Hdr10Plus,

    /// <summary>Channels and their layout.</summary>
    Channels,

    /// <summary>Sample rate.</summary>
    SampleRate,

    /// <summary>Delay against the start of the file.</summary>
    Delay,

    /// <summary>Language.</summary>
    Language,

    /// <summary>Track title.</summary>
    Title,

    /// <summary>Default / forced / hearing impaired / … flags.</summary>
    Flags,

    /// <summary>Stream size (from the container's statistics).</summary>
    StreamSize,

    /// <summary>A file name (an attachment).</summary>
    FileName,

    /// <summary>A MIME type (an attachment).</summary>
    MimeType,

    /// <summary>A chapter: its start and title.</summary>
    Chapter,

    /// <summary>The encoder's name and version.</summary>
    Encoder,

    /// <summary>The library that wrote the video (FFmpeg's Lavc, …).</summary>
    WritingLibrary,

    /// <summary>Rate control (CRF and its value, a bitrate, passes).</summary>
    RateControl,

    /// <summary>The maximum bitrate the encoder kept to (VBV).</summary>
    MaximumBitrate,

    /// <summary>The settings that shape the picture most (deblock, psy, AQ, SAO, B-frames, references …).</summary>
    KeySettings,

    /// <summary>Every setting as written.</summary>
    AllSettings,
}

/// <summary>One line of a file's details.</summary>
/// <param name="Fact">What it says.</param>
/// <param name="Value">The value as read (numbers already formatted).</param>
/// <param name="Name">For <see cref="FileFact.Tag"/>: the tag's own name.</param>
public sealed record FileDetailLine(FileFact Fact, string Value, string? Name = null);

/// <summary>A part of a file's details.</summary>
/// <param name="Kind">What part.</param>
/// <param name="Number">The stream's number within its kind (1, 2 …; 0 for the file, the chapters and the encoder).</param>
/// <param name="Lines">Its lines.</param>
public sealed record FileDetailSection(FileSectionKind Kind, int Number, IReadOnlyList<FileDetailLine> Lines);

/// <summary>Everything read from one file.</summary>
/// <param name="Path">The file.</param>
/// <param name="Sections">The file, its streams, chapters and encoder.</param>
public sealed record FileInspection(string Path, IReadOnlyList<FileDetailSection> Sections);

/// <summary>Reads everything a media file says about itself — container, every stream, HDR metadata, chapters, tags and the encoder's settings
/// written into the video. Reads only; nothing is stored.</summary>
public interface IMediaFileInspector
{
    /// <summary>Inspects one file.</summary>
    /// <param name="path">The file (read only).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The details, or why they could not be read.</returns>
    Task<Result<FileInspection>> InspectAsync(string path, CancellationToken cancellationToken);
}

/// <summary>Reads the details of every file of an item (its parts in order) for the film page — read on demand, nothing stored.</summary>
/// <param name="items">Items.</param>
/// <param name="libraries">Libraries.</param>
/// <param name="inspector">The file inspector.</param>
public sealed class InspectMediaItemHandler(IMediaItemRepository items, ILibraryRepository libraries, IMediaFileInspector inspector)
{
    /// <summary>Inspects the item's files.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One result per file (a part that cannot be read says why).</returns>
    public async Task<IReadOnlyList<Result<FileInspection>>> HandleAsync(MediaItemId itemId, CancellationToken cancellationToken)
    {
        var item = await items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            return [];
        }

        var library = await libraries.GetAsync(item.LibraryId, cancellationToken).ConfigureAwait(false);
        if (library is null)
        {
            return [];
        }

        var results = new List<Result<FileInspection>>();
        foreach (var file in item.Files)
        {
            results.Add(await inspector.InspectAsync(library.ToAbsolutePath(file.RelativePath), cancellationToken).ConfigureAwait(false));
        }

        return results;
    }
}
