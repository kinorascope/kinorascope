"""Strings of GoPro clips (their own settings, analysis and learning; the encode keeps the telemetry, the
recording date and the camera). Merged into Strings.resx by strings.py."""

STRINGS = {
    # Encode page.
    "Encode_AddGoProFolder": "Add GoPro folder…",
    "Encode_AddGoProFolderHint": "Adds every GoPro clip in a folder and its sub-folders (one trip, or the folder of all trips) with the GoPro settings. Other files are left out and a clip already in the queue or already encoded is skipped, so the same folder can be added again after a new trip. The folder is only read.",
    "Encode_ChooseGoProFolder": "Choose a folder of GoPro clips",
    "Encode_AddedGoPro": "GoPro clips added",
    "Encode_AddedGoProText": "{0} GoPro clip(s) added · {1} other file(s) left out · {2} already queued or encoded · {3} not added",
    # Settings → Encode → GoPro clips.
    "Settings_GoProHeader": "GoPro clips",
    "Settings_GoProIntro": "GoPro clips are recognised by their telemetry and have their own settings, analysis and learning — the films' settings stay as they are. Each encode keeps the clip's telemetry and timecode (attached to the file, about 0.4 MB a minute), the recording date (the GPS time; otherwise the camera's clock when it fits the date at the start of the folder's name; otherwise that day) and the camera's model and settings as tags. Analyse & suggest measures a clip of up to a minute whole, and the next clip of the same trip starts at the middle of the trip's answers that reached the target. A 4K clip's quality is measured twice — with the 4K model and as watched on a 1080p screen — and the weaker counts (foliage and water look worse on a smaller screen than the 4K model says). A clip whose re-encode does not pay off gets its video copied into the MKV unchanged.",
    "Settings_GoProEncoders": "Encoders to try",
    "Settings_GoProEncodersHint": "AV1 by default — on GoPro clips it reached the same VMAF at about half of x265's size. A new GoPro entry gets the first encoder tried.",
    "Settings_GoProSpeed": "Speed",
    "Settings_GoProSpeedHint": "The x265 preset, with the AV1 preset it stands for. slow (AV1 preset 4) is the default; medium (AV1 preset 6) is about 1.6 times faster for a slightly bigger file.",
    "Settings_GoProSaving": "Required saving (%)",
    "Settings_GoProSavingHint": "A GoPro clip is only re-encoded when it gets at least this much smaller at the target quality; otherwise Analyse & suggest suggests copying its video into the MKV unchanged.",
    # A clip whose re-encode does not pay off: its video copied into the MKV.
    "Encode_CopyVideo": "Copy the video unchanged (no re-encode)",
    "Encode_CopyVideoHint": "For a clip whose re-encode does not pay off (water, a waterfall): the picture stays the original's, and the MKV keeps the telemetry, the recording date and the camera like the clip's re-encoded neighbours. The file stays about as big as the original.",
    "Encode_VideoCopiedShort": "video copied unchanged",
    "Encode_QualityVideoCopied": "Video: the original's picture — copied unchanged, every packet as in the source (checked after the copy).",
    "Encode_RowSuggestionCopy": "✦ Suggested: copy the video unchanged — re-encoding does not reach VMAF {0:0.#} with at least {1:0} % saved (measured {2} → VMAF {3:0.0}, {4:+0;-0} %); the MKV keeps the telemetry, the date and the camera",
    "Encode_RowAcceptedCopy": "✔ The video is copied unchanged — re-encoding does not reach VMAF {0:0.#} with at least {1:0} % saved (measured {2} → VMAF {3:0.0}, {4:+0;-0} %)",
    "Encode_RowSuggestionCopyShort": "✦ Suggested: copy the video unchanged (a re-encode does not pay off)",
    "Encode_RowAcceptedCopyShort": "✔ Video copied unchanged (a re-encode does not pay off)",
    "Encode_SuggestionCopy": "Copy the video unchanged: re-encoding does not reach VMAF {0:0.#} with at least {1:0} % saved — measured at best {2} → VMAF {3:0.0}, {4:+0;-0} %. The MKV keeps the clip's picture as it is, with its telemetry, recording date and camera, like its re-encoded neighbours. · measured in {5}",
}
