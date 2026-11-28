"""Strings of the tick *Not analysed* and the question at *Start queue* about the waiting
entries without an accepted suggestion. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Encode_TickNotAnalysed": "Not analysed ({0})",
    "Encode_TickNotAnalysedHint": "Ticks the waiting entries that have no suggestion yet and are not in the analysis line (also those whose analysis failed or was stopped).",
    "Encode_StartTitle": "Start the encode queue",
    "Encode_StartSummary": "Waiting: {0} · accepted: {1}",
    "Encode_StartInLine": " · being analysed or waiting for it: {0}",
    "Encode_StartReady": " · suggestion ready, not accepted: {0}",
    "Encode_StartMissed": " · suggestion misses the target or does not pay off: {0}",
    "Encode_StartNotAnalysed": " · never analysed: {0}",
    "Encode_StartUnacceptedHeader": "Entries without an accepted suggestion",
    "Encode_StartAcceptWhenReady": "Accept each suggestion when it is ready, then encode",
    "Encode_StartAcceptWhenReadyHint": "The suggestion Accept all would take — the target within the required saving, or a clip's video copied. The queue waits for the entries still being analysed; a suggestion that misses the target and entries never analysed stay waiting for you.",
    "Encode_StartOnlyAccepted": "Encode only the accepted ones",
    "Encode_StartOnlyAcceptedHint": "The others stay waiting. Accept them meanwhile and the running queue takes them too.",
    "Encode_StartAll": "Encode all with their current settings",
    "Encode_StartAllHint": "Entries without an accepted suggestion are encoded with the settings they have now.",
    "Encode_StartNote": "Entries whose video settings you changed after their analysis are encoded with your settings. An entry is never encoded while it is being analysed.",
    "Encode_StartAnalysisHeader": "Analyse & suggest is running: {0} ({1} more waiting{2})",
    "Encode_StartAfterAnalysis": "After the analysis — the queue starts by itself when the last suggestion is ready",
    "Encode_StartTogether": "Now — both at the same time (each slower; the analysis's encode times come out too long)",
    "Encode_StartYes": "Start",
    "Encode_NothingToTake": "No waiting entry would be encoded with this choice — accept the suggestions first, or choose another way.",
    "Encode_RunnerLeft": " · {0} without an accepted suggestion stay waiting",
}
