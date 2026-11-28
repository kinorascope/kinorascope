"""Strings of the tools and release work (2026-11-22): FFmpeg's tested major version, MKVToolNix from its download page, removing the
downloaded tools, and what an uninstall keeps."""

STRINGS = {
    # Settings → Media tools: FFmpeg's tested major version
    "Settings_ToolNewerUntested": "FFmpeg {0} is available — not tested with this version of the app.",
    "Settings_ToolDownloadUntested": "Download {0} anyway…",
    "Settings_ToolDownloadUntestedTitle": "Download a version that was not tested",
    "Settings_ToolUntestedWarning": "{0} {1} was not tested with this version of the app: scans, checks, measurements and encodes may "
                                    "behave differently. The tested version is {0} {2}.\n\n",
    "Settings_ToolNoTestedRelease": "No release of {0} {1} was found at the official source.",
    "Settings_ToolDownloadedUntested": "{0} {1} is ready: {2} — not tested with this version of the app.",

    # Settings → Media tools: MKVToolNix from its download page
    "Settings_ToolManualTitle": "Install MKVToolNix yourself",
    "Settings_ToolManualQuestion": "MKVToolNix cannot be downloaded and checked here: the archive Kinorascope takes is no longer "
                                   "offered (or its checksum is not published).\n\nOpen the official download page, install MKVToolNix "
                                   "from there, then come back to Settings → Media tools: an installation in Program Files is found "
                                   "by itself (click Refresh); for another folder, enter it as MKVToolNix folder and click Save.",
    "Settings_ToolManualOpen": "Open the download page",
    "Settings_ToolManualStatus": "Install MKVToolNix from its download page, then click Refresh — or enter its folder as MKVToolNix "
                                 "folder and click Save.",

    # Settings → Media tools: remove the downloaded tools
    "Settings_ToolsRemove": "Remove downloaded tools…",
    "Settings_ToolsRemoveHint": "Shows the tools downloaded into the tools folder with their sizes and removes only the ones you confirm. "
                                "Tools you installed yourself are not touched.",
    "Settings_ToolsRemoveTitle": "Remove downloaded tools",
    "Settings_ToolsRemoveQuestion": "Remove these folders of the tools folder ({0} in all)? Tools you installed yourself — on the PATH, "
                                    "in Program Files or at a path you entered — are not touched. A removed tool can be downloaded "
                                    "again on this tab.",
    "Settings_ToolsRemoveDetails": "{0} · {1}",
    "Settings_ToolsRemoveOther": "Other folder",
    "Settings_ToolsRemoveNone": "The tools folder holds no downloaded tools.",
    "Settings_ToolsRemoveBusy": "The downloaded tools cannot be removed while they may be in use — running now: {0}. Try again when it "
                                "has ended.",
    "Settings_ToolsRemoveDone": "Removed: {0} · {1} freed",
    "Settings_ToolsRemoveFailed": "Not removed (a file is in use or locked): {0}",

    # The work that runs the tools (number-neutral, joined with commas)
    "ToolUse_Encode": "the encode queue",
    "ToolUse_EncodeAnalysis": "Analyse & suggest",
    "ToolUse_AnalysisJob": "an analysis job",
    "ToolUse_HealthCheck": "a health check",
    "ToolUse_BitrateMeasure": "a bitrate measurement",

    # Settings → Storage: what an uninstall keeps
    "Settings_StorageUninstallNote": "Uninstalling Kinorascope keeps the data folder: the catalogue, the frames, the logs and the "
                                     "downloaded tools stay where they are. Remove the folder yourself when you no longer need it "
                                     "(Open data folder shows it).",
}
