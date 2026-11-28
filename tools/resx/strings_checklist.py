"""Encode details: the checklist of a film's steps (2026-11-24 — "Encoding 4.4 %" after 27 parts were thrown away read like the end of
the encode; every step named on its own, what is done, what runs, what is left, what is skipped and why). Merged into
Strings.resx by strings.py."""

STRINGS = {
    "Monitor_StepsTitle": "Steps of this film",
    "Monitor_StepsLast": "Steps of the last film — {0}",
    "Monitor_StepsNone": "The steps of a film show here while it is encoded.",
    "Monitor_X265NoneOnePiece": "shown when the video is finished (x265 writes its statistics at the end of a run; AV1 has none)",

    # The steps, in the order they run
    "Step_Prepare": "Reading the film and planning the encode",
    "Step_ReadHdr10Plus": "Reading the HDR10+ metadata",
    "Step_ReadDolbyVision": "Reading the Dolby Vision metadata",
    "Step_ReadSource": "Reading the source (every frame's time)",
    "Step_Audio": "Audio tracks",
    "Step_AudioCount": "Audio tracks: {0}",
    "Step_Subtitles": "Subtitle tracks",
    "Step_SubtitlesCount": "Subtitle tracks: {0}",
    "Step_GoProTelemetry": "GoPro telemetry and timecode",
    "Step_VideoInParts": "Video in parts",
    "Step_VideoInPartsCount": "Video in parts ({0} × 5 min)",
    "Step_VideoInOnePiece": "Video in one piece",
    "Step_VideoPass1": "Video, pass 1 of 2 (analysis)",
    "Step_VideoPass2": "Video, pass 2 of 2 (encode)",
    "Step_VideoCopy": "Video copied unchanged",
    "Step_JoinParts": "Joining the parts, checking every frame's time",
    "Step_VideoAgainInOnePiece": "Video again in one piece",
    "Step_AddDolbyVision": "Adding Dolby Vision",
    "Step_PutTogether": "Putting the file together (mkvmerge)",
    "Step_Verify": "Verification",
    "Step_VerifyStreams": "Tracks, languages, frame count",
    "Step_VerifyAudio": "Where the audio sits, lip sync",
    "Step_VerifyDecode": "Decoding the whole file",
    "Step_VerifyPictures": "Every picture against the original",
    "Step_VerifyVmaf": "Picture quality (VMAF)",
    "Step_VerifyCopiedPicture": "Every frame against the source",

    # Where a step is
    "StepState_RunningShare": "{0:0.0} %",
    "StepState_RunningShareLeft": "{0:0.0} % · {1} left",
    "StepState_RunningFor": "running {0}",
    "StepState_Kept": "kept from an earlier attempt",
    "StepState_Discarded": "discarded after {0}",
    "StepState_Failed": "failed",
    "StepState_FailedAfter": "failed after {0}",
    "StepState_Stopped": "stopped after {0}",

    # Why a step is skipped
    "StepSkip_None": "skipped",
    "StepSkip_NotNeeded": "skipped — not needed for this film",
    "StepSkip_NoHdr10Plus": "skipped — no HDR10+ metadata to keep",
    "StepSkip_NoDolbyVision": "skipped — no Dolby Vision profile 7 to convert",
    "StepSkip_NoAudio": "skipped — no audio track kept",
    "StepSkip_NoSubtitles": "skipped — no subtitle track kept",
    "StepSkip_OnePiece": "skipped — the video is in one piece",
    "StepSkip_NotForHdr": "skipped — VMAF is not defined for HDR video",
    "StepSkip_TurnedOff": "skipped — turned off in the film's settings",
    "StepSkip_PicturesDiffer": "skipped — the pictures differ from the original",
    "StepSkip_CopiedVideo": "skipped — the copied video is compared frame by frame",
    "StepSkip_GoProClip": "skipped — the clip's VMAF covers every picture",
}
