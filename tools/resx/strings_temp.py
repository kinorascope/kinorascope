"""Strings of the temporary-files clean-up: the option in Settings → Encode and the
confirmed clean-up in Settings → Storage. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Settings_EncodeRemoveTemp": "Remove a film's temporary files when it is encoded without warnings",
    "Settings_EncodeRemoveTempHint": "Its test segments of Analyse & suggest and the editor (often 100–600 MB per film) and the compare frames. A film with warnings keeps them for a look; the parts of an encode are always removed when it finishes.",
    "Settings_TempFiles": "Temporary files: {0} · {1} can be removed",
    "Settings_TempClean": "Clean temporary files…",
    "Settings_TempCleanTitle": "Clean temporary files",
    "Settings_TempCleanQuestion": "These temporary files of the app will be removed: {0:N0} item(s), {1}. Nothing still in use is listed — the kept parts of an encode that continues, the test segments of a waiting film, anything written to in the last hour. This cannot be undone.",
    "Settings_TempCleanNone": "Nothing in the temporary folder can be removed now.",
    "Settings_TempCleanDone": "Temporary items removed: {0:N0}; {1} freed.",
    "Settings_TempCleanDetails": "{0} · {1} · {2}",
    "TempItemKind_EncodeParts": "Encode parts",
    "TempItemKind_Verification": "Verification logs",
    "TempItemKind_TestSegments": "Test segments",
    "TempItemKind_CompareFrames": "Compare frames",
    "TempItemKind_Other": "Other",
    "TempRemovalReason_EntryGone": "its queue entry was removed",
    "TempRemovalReason_FilmEncoded": "the film is encoded",
    "TempRemovalReason_EncodeFailed": "the encode failed",
    "TempRemovalReason_EncodeCancelled": "the encode was cancelled",
    "TempRemovalReason_CompareFrames": "made again when the compare opens",
    "TempRemovalReason_Leftover": "no longer used by the app",
}
