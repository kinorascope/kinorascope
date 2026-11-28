"""Encode page strings, third round: the progress line shows
only known values (the verification has a percent and time left too), and a finished encode can be compared with its original
over the whole film with mouse zoom and pan. Merged into Strings.resx by strings.py."""

STRINGS = {
    # Progress line of the running encode (runner card and queue row)
    "Encode_RunningTitle": "{0} — {1}",
    "Encode_ProgressPercent": "{0:0}%",
    "Encode_ProgressFps": "{0:0.0} fps",
    "Encode_ProgressLeft": "{0} left",
    # Compare a finished encode with its original
    "Encode_CompareFilm": "Compare with the original…",
    "Encode_CompareFilmHint": "The original and the encode next to each other at any place of the film: move the slider, zoom with the mouse wheel and drag — both pictures always show the same frame at the same place.",
    "Compare_FilmTitle": "Compare — {0} · original and encode",
    "Compare_FilmInfo": "Frame {0:N0} of {1:N0} · {2}",
    "Compare_FilmHdrNote": "HDR frames are tonemapped for display.",
    "Compare_NotFrameExact": "The frame rate is variable or unknown — the two pictures can be a frame apart.",
    "Compare_Back": "10 s back (Page Up)",
    "Compare_Forward": "10 s forward (Page Down)",
    "Compare_ZoomValue": "{0:0} %",
    "Compare_ZoomHint": "Mouse wheel: zoom at the pointer · double-click: fit",
    "CompareZoom_Free": "Custom",
}
