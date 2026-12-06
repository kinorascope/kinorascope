"""Strings of the FFmpeg version encodes need (2026-12-06): FFmpeg 8 played the AAC sound of an MP4 film about 43 ms late in the
encode, so encodes need FFmpeg 9 or newer — asked at Start queue with a one-click download, and named on Settings → Media tools."""

STRINGS = {
    # Encode → Start queue with an FFmpeg older than 9
    "Encode_FfmpegOldTitle": "FFmpeg is too old to encode with",
    "Encode_FfmpegOldQuestion": "Kinorascope found FFmpeg {0} ({1}). Encodes need FFmpeg {2} or newer: FFmpeg 8 plays the AAC sound of an "
                                "MP4 film about 43 ms late in the encode.\n\nDownload FFmpeg {3} now and start the queue? It goes into the "
                                "app's tools folder and is used from then on; your own FFmpeg stays as it is. Scans, checks and graphs work "
                                "with either.\n\n{4}",
    "Encode_FfmpegOldDownload": "Download FFmpeg {0} and start",
    "Encode_FfmpegOldInSettings": "FFmpeg {0}, entered as the FFmpeg path in Settings → Media tools, is too old to encode with: encodes "
                                  "need FFmpeg {1} or newer. Enter a newer FFmpeg there, or clear the path to use one the app downloads.",
    "Encode_FfmpegOldNoRelease": "FFmpeg {0} is too old to encode with: encodes need FFmpeg {1} or newer. The download could not be "
                                 "found ({2}) — try again later in Settings → Media tools, or install FFmpeg {1} yourself.",
    "Encode_FfmpegDownloading": "Downloading FFmpeg {0} — the queue starts when it is ready.",
    "Encode_FfmpegStillOld": "FFmpeg {0} is still the one found — encodes need FFmpeg {1} or newer. See Settings → Media tools.",

    # Settings → Media tools: the FFmpeg row
    "Settings_ToolTooOld": "Too old to encode with: encodes need FFmpeg {0} or newer (FFmpeg 8 plays the AAC sound of an MP4 film about "
                           "43 ms late in the encode). Scans, checks and graphs work with it. Download… puts a newer one into the app's "
                           "tools folder, used unless an FFmpeg path is entered here.",
}
