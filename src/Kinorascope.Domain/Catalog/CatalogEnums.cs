namespace Kinorascope.Domain.Catalog;

/// <summary>What a library contains; decides how its folder layout is interpreted.</summary>
public enum LibraryKind
{
    /// <summary>Movie folders (<c>Title (Year)\Title (Year).ext</c>), collections, multi-part movies.</summary>
    Movies = 0,

    /// <summary>Series folders (<c>Show (Year)\Season NN\SxEyy - Title.ext</c>).</summary>
    Series = 1,
}

/// <summary>Which items of a library receive an AI verdict. Every item is always scored technically.</summary>
public enum AiMode
{
    /// <summary>Every item is assessed by the AI.</summary>
    AllItems = 0,

    /// <summary>Only items whose technical/metrics profile looks suspicious are assessed.</summary>
    SuspectsOnly = 1,

    /// <summary>No AI assessment for this library.</summary>
    Off = 2,
}

/// <summary>How episodes are sampled for AI assessment in a series library.</summary>
public enum SeriesSamplingMode
{
    /// <summary>One random episode per group of technically identical episodes in a season (default).</summary>
    OnePerEncodeGroup = 0,

    /// <summary>One random episode per season.</summary>
    OnePerSeason = 1,

    /// <summary>Every episode.</summary>
    EveryEpisode = 2,
}

/// <summary>Relative priority of a library when work is queued.</summary>
public enum LibraryPriority
{
    /// <summary>Processed last.</summary>
    Low = 0,

    /// <summary>Default priority.</summary>
    Normal = 1,

    /// <summary>Processed first (e.g. the DivX library).</summary>
    High = 2,
}

/// <summary>Kind of a media item.</summary>
public enum MediaItemKind
{
    /// <summary>A movie (possibly multi-part).</summary>
    Movie = 0,

    /// <summary>One episode of a series.</summary>
    Episode = 1,
}

/// <summary>Whether the files of an item were found by the last scan.</summary>
public enum ItemPresence
{
    /// <summary>All files were found.</summary>
    Present = 0,

    /// <summary>The item was not found by the last scan; it is kept until the user purges it.</summary>
    Missing = 1,
}

/// <summary>The user's manual decision about an item.</summary>
public enum UserVerdictKind
{
    /// <summary>The user confirmed the item is bad (e.g. a CAM).</summary>
    ConfirmedBad = 0,

    /// <summary>The user confirmed the item is fine.</summary>
    ConfirmedOk = 1,

    /// <summary>The user wants to replace the item with a better copy.</summary>
    ToReplace = 2,

    /// <summary>The user wants the item ignored in reviews.</summary>
    Ignore = 3,
}

/// <summary>Resolution class derived from the video stream dimensions.</summary>
public enum ResolutionClass
{
    /// <summary>Below standard definition (narrower than 576 px).</summary>
    SubSd = 0,

    /// <summary>Standard definition (DVD-class).</summary>
    Sd = 1,

    /// <summary>720p.</summary>
    Hd720 = 2,

    /// <summary>1080p.</summary>
    Fhd1080 = 3,

    /// <summary>2160p / 4K.</summary>
    Uhd2160 = 4,
}

/// <summary>Dynamic-range format of the video stream.</summary>
public enum HdrFormat
{
    /// <summary>Standard dynamic range.</summary>
    Sdr = 0,

    /// <summary>HDR10 (PQ transfer, static metadata).</summary>
    Hdr10 = 1,

    /// <summary>HDR10+ (PQ transfer, SMPTE 2094-40 dynamic metadata).</summary>
    Hdr10Plus = 2,

    /// <summary>Dolby Vision (profile stored separately).</summary>
    DolbyVision = 3,

    /// <summary>Hybrid log-gamma.</summary>
    Hlg = 4,
}
