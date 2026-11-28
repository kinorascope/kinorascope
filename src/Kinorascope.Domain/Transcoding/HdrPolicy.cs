using Kinorascope.Domain.Catalog;

namespace Kinorascope.Domain.Transcoding;

/// <summary>How the dynamic range is written.</summary>
public enum HdrMode
{
    /// <summary>Standard dynamic range.</summary>
    Sdr = 0,

    /// <summary>HDR10: BT.2020 / PQ tags, mastering display and content light level.</summary>
    Hdr10 = 1,

    /// <summary>Hybrid log-gamma tags.</summary>
    Hlg = 2,

    /// <summary>HDR10 base plus Dolby Vision profile 8.1 re-created from the source RPUs.</summary>
    KeepDolbyVision = 3,

    /// <summary>HDR10 base plus Dolby Vision profile 8.1 from profile 7 RPUs converted with dovi_tool.</summary>
    ConvertDolbyVisionProfile7 = 4,

    /// <summary>HDR10 plus the HDR10+ dynamic metadata (hdr10plus_tool).</summary>
    KeepHdr10Plus = 5,

    /// <summary>The dynamic metadata is not kept; the output is HDR10 (or the base layer's format).</summary>
    FallBack = 6,

    /// <summary>The source cannot be re-encoded correctly (Dolby Vision profile 5).</summary>
    Refused = 7,
}

/// <summary>What the helper tools and the FFmpeg build can do (found at run time).</summary>
/// <param name="DoviTool">dovi_tool is available.</param>
/// <param name="Hdr10PlusTool">hdr10plus_tool is available.</param>
/// <param name="X265Hdr10Plus">The libx265 build accepts <c>dhdr10-info</c> (built with HDR10+).</param>
public sealed record HdrCapabilities(bool DoviTool, bool Hdr10PlusTool, bool X265Hdr10Plus);

/// <summary>The HDR plan of one encode.</summary>
/// <param name="Mode">How the dynamic range is written.</param>
/// <param name="BaseFormat">Format of the output's base layer (<see cref="HdrFormat.Hdr10"/>, <see cref="HdrFormat.Sdr"/> or <see cref="HdrFormat.Hlg"/>).</param>
/// <param name="Note">Explanation for the user (fallback reason, tool to download), or <see langword="null"/>.</param>
/// <param name="MissingTool">Name of the helper tool whose download would allow keeping the metadata, if any.</param>
public sealed record HdrPlan(HdrMode Mode, HdrFormat BaseFormat, string? Note, string? MissingTool)
{
    /// <summary>Gets a value indicating whether the output is HDR (needs BT.2020 / PQ or HLG signalling and the HDR x265 parameters).</summary>
    public bool IsHdr => BaseFormat != HdrFormat.Sdr;

    /// <summary>Gets a value indicating whether Dolby Vision RPUs are written (needs VBV limits).</summary>
    public bool WritesDolbyVision => Mode is HdrMode.KeepDolbyVision or HdrMode.ConvertDolbyVisionProfile7;
}

/// <summary>
/// HDR rules: HDR10 is always kept; HDR10+ and Dolby Vision are kept or fall back to HDR10 by the user's choice;
/// Dolby Vision profile 5 (no HDR10 base) is refused.
/// </summary>
public static class HdrPolicy
{
    /// <summary>Dolby Vision VBV for level ≤ 6 content in kbit/s (maximum rate, buffer) — research: 40 Mbit/s at 2160p24.</summary>
    public static (int Maxrate, int Bufsize) DolbyVisionVbv(ResolutionClass resolution) =>
        resolution == ResolutionClass.Uhd2160 ? (40_000, 40_000) : (20_000, 20_000);

    /// <summary>Plans the dynamic range of the output.</summary>
    /// <param name="video">The source video stream.</param>
    /// <param name="handling">The user's choice for HDR10+ / Dolby Vision.</param>
    /// <param name="capabilities">What the tools and build can do.</param>
    /// <returns>The plan.</returns>
    public static HdrPlan Plan(VideoStreamInfo video, DynamicHdrHandling handling, HdrCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(capabilities);
        return video.HdrFormat switch
        {
            HdrFormat.Sdr => new HdrPlan(HdrMode.Sdr, HdrFormat.Sdr, null, null),
            HdrFormat.Hdr10 => new HdrPlan(HdrMode.Hdr10, HdrFormat.Hdr10, null, null),
            HdrFormat.Hlg => new HdrPlan(HdrMode.Hlg, HdrFormat.Hlg, null, null),
            HdrFormat.Hdr10Plus => Hdr10Plus(handling, capabilities),
            HdrFormat.DolbyVision => DolbyVision(video, handling, capabilities),
            _ => new HdrPlan(HdrMode.Sdr, HdrFormat.Sdr, null, null),
        };
    }

    private static HdrPlan Hdr10Plus(DynamicHdrHandling handling, HdrCapabilities capabilities)
    {
        if (handling == DynamicHdrHandling.FallBackToHdr10)
        {
            return new HdrPlan(HdrMode.FallBack, HdrFormat.Hdr10, "HDR10+ is not kept (your choice) — the output is HDR10.", null);
        }

        if (!capabilities.X265Hdr10Plus)
        {
            return new HdrPlan(HdrMode.FallBack, HdrFormat.Hdr10, "This FFmpeg's x265 cannot write HDR10+ — the output is HDR10.", null);
        }

        return capabilities.Hdr10PlusTool
            ? new HdrPlan(HdrMode.KeepHdr10Plus, HdrFormat.Hdr10, null, null)
            : new HdrPlan(HdrMode.FallBack, HdrFormat.Hdr10, "HDR10+ needs hdr10plus_tool — download it in Settings → Media tools; until then the output is HDR10.", "hdr10plus_tool");
    }

    private static HdrPlan DolbyVision(VideoStreamInfo video, DynamicHdrHandling handling, HdrCapabilities capabilities)
    {
        var compatibility = video.DolbyVisionBaseLayerCompatibilityId;
        if (video.DolbyVisionProfile == 5 || compatibility == 0)
        {
            return new HdrPlan(HdrMode.Refused, HdrFormat.Sdr, "Dolby Vision profile 5 has no HDR10 base — it cannot be re-encoded without wrong colours.", null);
        }

        var baseFormat = compatibility switch
        {
            2 => HdrFormat.Sdr,
            4 => HdrFormat.Hlg,
            _ => HdrFormat.Hdr10,
        };
        if (handling == DynamicHdrHandling.FallBackToHdr10)
        {
            return new HdrPlan(HdrMode.FallBack, baseFormat, "Dolby Vision is not kept (your choice) — the output keeps the base layer.", null);
        }

        if (video.DolbyVisionProfile == 7)
        {
            return capabilities.DoviTool
                ? new HdrPlan(HdrMode.ConvertDolbyVisionProfile7, HdrFormat.Hdr10, "Dolby Vision profile 7 is converted to profile 8.1 (an enhancement layer with full data is refused).", null)
                : new HdrPlan(HdrMode.FallBack, HdrFormat.Hdr10, "Dolby Vision profile 7 needs dovi_tool — download it in Settings → Media tools; until then the output is HDR10.", "dovi_tool");
        }

        return new HdrPlan(HdrMode.KeepDolbyVision, baseFormat, null, null);
    }
}
