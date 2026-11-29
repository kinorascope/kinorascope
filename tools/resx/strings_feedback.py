"""Strings of search bounds, Health times, sync without changes, dashboard cards, review keys,
encode page views, settings tabs. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Health_FindingAudioUnreadable": "The sound cannot be decoded ({0}) — FFmpeg-based players (Plex, VLC) play the picture in silence. A remux copies the same track; only another copy of the film helps.",
    "Health_ProgressStarting": "{0:N0} of {1:N0} · {2} — {3}",
    "Health_ProgressTimed": "{0:N0} of {1:N0} · running {2} · about {3} left · {4:0.0} s per file — {5}",
    "Libraries_SyncNoChanges": "No changes since the last sync — nothing new, replaced or gone. The storage history keeps its last records; its lines go on to this sync.",
    "Libraries_SyncFollowUps": "The {0:N0} new and replaced titles are checked now in the background — {1} (each page shows its progress).",
    "Libraries_SyncFollowUpsThen": "{0}, then {1}",
    "Storage_Unchanged": "{0} — unchanged at the sync of {1:g}",
    "Settings_SectionClaude": "Claude and its models",
    "Encode_RowSuggestionShort": "✦ Suggested {0} → VMAF {1:0.0} · {2:0.00} GB ({3:+0;-0} %)",
    "Encode_RowAcceptedShort": "✔ {0} from the analysis · VMAF {1:0.0} · {2:0.00} GB ({3:+0;-0} %)",
    "Encode_CandidateCompact": "{0} · {1} {2} · saves ≈ {3:0.0} GB",
    "Encode_ViewCompact": "Compact",
    "Encode_ViewCompactHint": "One line per film; the selected film is shown in full. Off: every film in full.",
    "Encode_FinishedToggleHint": "Show or hide the finished encodes",
    "Encode_ProbeOrder": "#",
    "Encode_SplitterHint": "Drag to make the lists wider or narrower",
    "Settings_EncodeSuffixHint": "Each encode is named after its source plus its encoder — Film (2020) [x265].mkv, [AV1] for AV1, [HEVC] for Quick Sync — in a folder named like the source's or right in the encode folder.",
}
