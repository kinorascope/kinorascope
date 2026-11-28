"""The track a player starts with (2026-11-23): one default audio and at most one default subtitle per film —
chosen in the editor, or by default languages in Settings → Encode. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Encode_DefaultAudio": "Default audio",
    "Encode_DefaultSubtitles": "Default subtitles",
    "Encode_DefaultAutomatic": "Automatic — {0}",
    "Encode_DefaultNone": "none (subtitles off)",
    "Encode_DefaultHint": (
        "The track a player starts with. Automatic follows the default languages in Settings → Encode, otherwise the file's own "
        "marks. Saved at once, like the ticks."
    ),
    "Encode_TrackDefault": "default",
    "Encode_TrackForced": "forced",
    "Settings_EncodeDefaultAudio": "Default audio languages",
    "Settings_EncodeDefaultSubtitles": "Default subtitle languages",
    "Settings_EncodeNoDefaultSubtitle": "No subtitles shown by default",
    "Settings_EncodeDefaultTracksHint": (
        "The track a player starts with, for films added from now on: the first language in the list that has a kept track, for "
        "example eng, or srp, hrv, eng. Empty = as the file marks it. With no subtitles shown by default the player starts with "
        "subtitles off (this wins over the subtitle languages). A film's own choice is made in its editor."
    ),
}
