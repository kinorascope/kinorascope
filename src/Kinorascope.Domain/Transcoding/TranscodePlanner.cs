using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Transcoding;

/// <summary>Everything decided before an encode starts: tracks, dynamic range, video rate and the notes for the user.</summary>
/// <param name="Source">The probed source.</param>
/// <param name="Settings">The settings.</param>
/// <param name="Tracks">Audio and subtitle plan.</param>
/// <param name="Hdr">Dynamic-range plan.</param>
/// <param name="VideoKbps">Video bitrate of the two-pass modes (target size or bitrate), otherwise <see langword="null"/>.</param>
/// <param name="OtherStreamsBytes">Expected bytes of every non-video stream in the output.</param>
/// <param name="Notes">Notes for the user (HDR fallback, lost Atmos, a kept audio track).</param>
/// <param name="GoPro">What the encode of a GoPro clip keeps (telemetry attachment, recording date, camera tags), otherwise <see langword="null"/>.</param>
public sealed record TranscodePlan(
    TranscodeSource Source,
    TranscodeSettings Settings,
    TrackPlanResult Tracks,
    HdrPlan Hdr,
    int? VideoKbps,
    long OtherStreamsBytes,
    IReadOnlyList<string> Notes,
    GoProOutput? GoPro = null)
{
    /// <summary>Gets a value indicating whether the video is encoded in two passes (x265 only; SVT-AV1 runs a bitrate in one pass).</summary>
    public bool IsTwoPass => !Settings.CopyVideo && Settings.Encoder == VideoEncoder.X265 && Settings.RateControl is RateControlMode.TargetSize or RateControlMode.Bitrate;

    /// <summary>Gets the VBV limits in kbit/s (capped CRF, or the Dolby Vision requirement), or <see langword="null"/>.</summary>
    public (int Maxrate, int Bufsize)? Vbv =>
        Settings.VbvMaxrateKbps is { } maxrate && Settings.VbvBufsizeKbps is { } bufsize
            ? (maxrate, bufsize)
            : Hdr.WritesDolbyVision ? HdrPolicy.DolbyVisionVbv(Source.Resolution) : null;
}

/// <summary>Builds the <see cref="TranscodePlan"/> of an encode (pure).</summary>
public static class TranscodePlanner
{
    /// <summary>Plans an encode.</summary>
    /// <param name="source">The probed source.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="capabilities">What the helper tools and the FFmpeg build can do.</param>
    /// <returns>The plan, or why the encode cannot run (invalid settings, refused HDR, impossible target).</returns>
    public static Result<TranscodePlan> Plan(TranscodeSource source, TranscodeSettings settings, HdrCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        var validation = settings.Validate();
        if (validation.IsFailure)
        {
            return Result.Failure<TranscodePlan>(validation.Error!);
        }

        if (settings.CopyVideo && source.GoPro is null)
        {
            return Result.Failure<TranscodePlan>(new Error("Transcode.CopyOnlyGoPro",
                "Copying the video unchanged is for GoPro clips; a film is remuxed into MKV on the Health page."));
        }

        var hdr = HdrPolicy.Plan(source.Video, settings.DynamicHdr, capabilities);
        if (hdr.Mode == HdrMode.Refused)
        {
            return Result.Failure<TranscodePlan>(new Error("Transcode.HdrRefused", hdr.Note ?? "The source's HDR format cannot be re-encoded."));
        }

        if (settings.Encoder == VideoEncoder.QuickSync && hdr.Mode is HdrMode.KeepDolbyVision or HdrMode.ConvertDolbyVisionProfile7 or HdrMode.KeepHdr10Plus)
        {
            hdr = hdr with { Mode = HdrMode.FallBack, Note = "Quick Sync cannot keep HDR10+ / Dolby Vision — the output keeps the HDR10 base. Use x265 to keep them." };
        }

        if (settings.Encoder == VideoEncoder.SvtAv1 && hdr.Mode is HdrMode.KeepDolbyVision or HdrMode.ConvertDolbyVisionProfile7 or HdrMode.KeepHdr10Plus)
        {
            hdr = hdr with { Mode = HdrMode.FallBack, Note = "AV1 cannot keep HDR10+ / Dolby Vision — the output keeps the HDR10 base. Use x265 to keep them." };
        }

        var tracks = TrackPlanPolicy.Plan(source, settings);
        var otherBytes = tracks.Kept.Sum(plan => ExpectedBytes(plan, source.Duration));

        // A copied video has no rate to plan.
        int? videoKbps = null;
        if (!settings.CopyVideo && settings.RateControl == RateControlMode.TargetSize)
        {
            var kbps = TargetSizePolicy.VideoKbps(settings.TargetSizeBytes!.Value, source.Duration, otherBytes, source.Resolution);
            if (kbps.IsFailure)
            {
                return Result.Failure<TranscodePlan>(kbps.Error!);
            }

            videoKbps = kbps.Value;
        }
        else if (!settings.CopyVideo && settings.RateControl == RateControlMode.Bitrate)
        {
            videoKbps = settings.VideoBitrateKbps;
        }

        var notes = new List<string>();
        if (hdr.Note is not null)
        {
            notes.Add(hdr.Note);
        }

        notes.AddRange(tracks.Warnings);
        var goPro = source.GoPro is { } recording ? GoProPolicy.Output(recording, source.Path) : null;
        if (goPro is { Date: { Source: ShootDateSource.Folder } date })
        {
            notes.Add($"The camera's clock does not match the folder's date — the recording date is the folder's day ({date.TagValue}).");
        }

        return Result.Success(new TranscodePlan(source, settings, tracks, hdr, videoKbps, otherBytes, notes, goPro));
    }

    /// <summary>Expected bytes of one kept track in the output.</summary>
    /// <param name="plan">The track plan.</param>
    /// <param name="duration">Film duration.</param>
    /// <returns>Bytes.</returns>
    public static long ExpectedBytes(TrackPlan plan, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Action == TrackAction.Convert && plan.Kbps is { } kbps)
        {
            return TargetSizePolicy.BytesFor(kbps, duration);
        }

        if (plan.Track.SizeBytes is { } size)
        {
            return size;
        }

        if (plan.Track.Bitrate is { } bitrate)
        {
            return TargetSizePolicy.BytesFor(bitrate / 1000.0, duration);
        }

        // Unknown size: typical values (lossless audio ≈ 3.5 Mbit/s, lossy 640k; text subtitles ≈ 100 kB, bitmap ≈ 30 MB).
        return plan.Track.Kind switch
        {
            TrackKind.Audio => TargetSizePolicy.BytesFor(plan.Track.IsLossless ? 3500 : 640, duration),
            TrackKind.Subtitle => plan.Track.IsBitmapSubtitle ? 30_000_000 : 100_000,
            _ => 0,
        };
    }
}
