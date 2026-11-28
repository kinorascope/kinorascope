"""The encode editor's Expected quality for sound — every kept track as the original and the new file (format, channels, bitrate,
lossless / lossy, bit depth, sample rate) and what changes in words — and the two saves told apart (this film / the defaults of new
films) with the question about unsaved changes. Merged into Strings.resx by strings.py."""

STRINGS = {
    # A kept sound track: heading, the two sides, the format in words
    "Audio_TrackHeader": "Audio track {0} · {1}",
    "Audio_TrackHeaderTitled": "Audio track {0} · {1} · “{2}”",
    "Audio_Original": "Original:",
    "Audio_NewFile": "New file:",
    "Audio_Copied": "copied unchanged — identical to the original",
    "Audio_FormatWithObjects": "{0} with {1}",
    "Audio_FormatShort": "{0} ({1})",
    # Channels, bitrate, lossless / lossy, bit depth and sample rate
    "Audio_Mono": "1.0 mono",
    "Audio_Stereo": "2.0 stereo",
    "Audio_Surround": "{0} surround – {1} channels",
    "Audio_ChannelCount": "{0} channels",
    "Audio_Kbps": "{0} kbit/s",
    "Audio_Lossy": "lossy",
    "Audio_Lossless": "lossless",
    "Audio_BitDepthRate": "{0}-bit / {1} kHz",
    "Audio_BitDepth": "{0}-bit",
    "Audio_Rate": "{0} kHz",
    # What changes
    "Audio_ObjectsLost": "{0} is lost: the height and the exact place of sounds around and above you. Every sound stays, mixed into {1}.",
    "Audio_Downmix71": "7.1 becomes 5.1: the two rear channels are mixed into the side ones (8 speakers → 6). No sound is lost, only the direction it comes from.",
    "Audio_Downmix": "{0} becomes {1}: the extra channels are mixed into the others ({2} speakers → {3}). No sound is lost, only the direction it comes from.",
    "Audio_QualityConverted": "Sound quality: {0}.",
    "Audio_QualityLossless": "Lossless becomes lossy: {0}.",
    # What is saved when
    "Encode_ApplyHint": "Saves this film's settings (goal, speed, encoder, quality, sound, advanced settings) — for this film only.",
    "Encode_SaveScopeNote": (
        "Save keeps this film's settings — only this film. Ticked tracks and languages are saved at once; Accept and Use save at once too. "
        "Films added later start with the defaults in Settings → Encode."
    ),
    "Encode_TracksSavedAtOnce": "Ticked tracks and languages are saved for this film at once.",
    "Encode_UnsavedNote": "Changes not saved yet — Save keeps them; opening another film or starting the queue asks first.",
    # Settings → Encode: what the editor's "Save as defaults" kept before
    "Settings_EncodeSound": "Sound and languages of new films",
    "Settings_EncodeAudioLanguagesOut": "Audio languages left out",
    "Settings_EncodeSubtitleLanguagesOut": "Subtitle languages left out",
    "Settings_EncodeLanguagesHint": "Language codes separated by commas, for example ger, fre. A film's own tracks and languages are ticked in its editor.",
    # The question about unsaved changes
    "Encode_UnsavedTitle": "Unsaved changes",
    "Encode_UnsavedText": "You have unsaved changes for {0}. Save them for this film {1}?",
    "Encode_UnsavedSwitch": "before you open another film",
    "Encode_UnsavedStart": "before the queue starts (the queue encodes what is saved)",
    "Encode_UnsavedAccept": "before its suggestion is accepted (the suggestion goes over the saved settings)",
    "Encode_UnsavedSave": "Save",
    "Encode_UnsavedDiscard": "Don't save",
}
