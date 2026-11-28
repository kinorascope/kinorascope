"""Strings of AV1 as a second encoder. Merged into Strings.resx by strings.py."""

STRINGS = {
    "VideoEncoder_SvtAv1": "AV1 — CPU, often smaller, faster",
    "SuggestEncoders_Both": "x265 and AV1 — the better one wins",
    "SuggestEncoders_X265": "x265 only",
    "SuggestEncoders_Av1": "AV1 only",
    "Settings_EncodeEncoders": "Encoders to try",
    "Settings_EncodeEncodersHint": "Analyse & suggest measures each of these on the same samples. Balanced: each is balanced and the one whose film gets the most quality for its size wins; the smallest file: the smaller file at the VMAF target. AV1 was 17–25 % smaller on grainy and 720p films and 2–3× faster to encode; on clean films x265 often wins. AV1 keeps HDR10 but not Dolby Vision or HDR10+.",
    "Encode_PresetAv1": "SVT-AV1 preset {0}",
    "Encode_Av1Note": "AV1: CRF 1–63 (the same quality as x265 CRF 21 is about 18, x265 23 about 23); tune and x265 parameters are not used.",
    "Encode_Crf": "CRF {0:0.#}",
    "Encode_EncoderCrf": "{0} CRF {1:0.#}",
    "Encode_SuggestOtherBigger": "{0} would need {1} for the target: VMAF {2:0.0}, {3:0.00} GB ({4:+0;-0} %) — {5:0.00} GB more",
    "Encode_SuggestOtherMissed": "{0} does not reach the target in a smaller file: at best {1} → VMAF {2:0.0}, {3:0.00} GB ({4:+0;-0} %)",
    "Encode_RowOtherBigger": "{0} would need {1}: {3:0.00} GB, {5:0.00} GB more",
    "Encode_RowOtherMissed": "{0} misses the target in a smaller file (at best {1} → VMAF {2:0.0})",
    "Guide_FilmFactsEncoder": "With {0} one CRF step changes the file by about {1:0} % and VMAF by about {2:0.0} points on this film.",
}
