"""Encode area strings found while writing the user guide: texts that were built in code (pass counts, Quick Sync's quality,
the presets with their AV1 preset) and the bitrate compare window's offer to measure the original.
Merged into Strings.resx by strings.py."""

STRINGS = {
    # The settings line of a queue row and the test segment's tries
    "Encode_OnePass": "1-pass",
    "Encode_TwoPass": "2-pass",
    "Encode_QuickSyncQuality": "Quick Sync · ICQ {0}",
    # Settings → Encode → GoPro clips → Speed: the x265 name with the AV1 preset it stands for
    "Encode_PresetWithAv1": "{0} (AV1 preset {1})",
    # Compare bitrate… — the encode is measured, its original not yet
    "Bitrate_OriginalNotMeasured": "The original is not measured yet — measure it to see both files in one graph.",
    "Bitrate_MeasureOriginal": "Measure the original",
    "Bitrate_MeasureOriginalHint": "Reads the original once (it is only read); the encode's graph stays as it is.",
}
