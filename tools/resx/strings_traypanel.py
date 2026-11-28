"""The notification-area panel: every piece of work running now, shown while the pointer rests on the icon (instead of Windows' tooltip
of 127 characters), and Claude's quota only while Claude is being asked. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Tray_PanelIdle": "Nothing is running.",
    "Tray_Place": "{0} · {1} of {2}",
    # The runners
    "Tray_EncodeTitle": "Encoding",
    "Tray_QueueLeftLine": "Whole queue: about {0} left",
    "Tray_SuggestTitle": "Analyse & suggest",
    "Tray_SuggestWaitsForEncode": "Waits until the film being encoded is finished",
    "Tray_AllLeftLine": "All films: about {0} left",
    "Tray_JobTitle": "Analysis job · {0} of {1}",
    "Tray_JobQuota": "Paused — waits for Claude's quota",
    "Tray_JobQuotaUntil": "Paused — waits for Claude's quota (until about {0})",
    "Tray_LeftLine": "About {0} left",
    "Tray_BitrateTitle": "Bitrate & sound graph",
    # The work the pages run
    "Tray_Activity_LibrarySync": "Syncing libraries",
    "Tray_Activity_LibraryScan": "Scanning a library",
    "Tray_Activity_HealthCheck": "Checking file health",
    "Tray_Activity_FilmSeriesCheck": "Checking film series",
    "Tray_Activity_CompletenessCheck": "Checking series completeness",
    "Tray_Activity_CatalogAnalysis": "Analysing films",
    "Tray_Activity_ToolDownload": "Downloading a helper tool",
    "Tray_Activity_TmdbRefresh": "Refreshing TMDB data",
}
