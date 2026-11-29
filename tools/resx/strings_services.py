"""Online services as plug-ins: Settings → Online services — each service on / off, what it is used for and what it sends,
the order in which services answer, and which features work. Merged into Strings.resx by strings.py."""

STRINGS = {
    # Service names
    "Service_Tmdb": "TMDB",
    "Service_TvMaze": "TVmaze",
    "Service_Wikidata": "Wikidata",
    "Service_Plex": "Plex Media Server",
    "Service_AnthropicApi": "Anthropic API",
    "Service_ClaudeCode": "Claude Code",
    # What each service sends
    "Service_Sends_Tmdb": "Sends film and show titles with their years, and TMDB or IMDb ids, to TMDB, with your own TMDB key.",
    "Service_Sends_TvMaze": "Sends show titles with their years, and IMDb ids, to TVmaze. No account or key.",
    "Service_Sends_Wikidata": "Sends film ids (TMDB or IMDb) to Wikidata. No account or key.",
    "Service_Sends_Plex": "Sends nothing: reads the database of Plex Media Server on this PC, without changing it.",
    "Service_Sends_AnthropicApi": "Sends up to five frames of a film, its technical facts and its title and year to Anthropic, with your own API key.",
    "Service_Sends_ClaudeCode": "Sends up to five frames of a film, its technical facts and its title and year to Anthropic, through your own Claude Code and plan.",
    # The tab
    "Services_Title": "Services",
    "Services_Intro": (
        "Turn a service off and the app stops using it; what it found is kept and comes back when you turn it on again. "
        "The features further down work with the services that are on."
    ),
    "Services_UsedFor": "Used for: {0}",
    "Services_UsedForNothing": "Used for nothing yet",
    "Services_OrderTitle": "Which service answers first",
    "Services_OrderHint": (
        "When several services know the same thing, the first one in the list that has the film or show answers; "
        "the next one is asked only when the first has nothing for it."
    ),
    "Services_MoveUp": "Move up",
    "Services_MoveDown": "Move down",
    "Services_FeaturesTitle": "What works with these services",
    "Services_FeatureWorks": "Works",
    "Services_FeatureOff": "Off — turn on {0}",
    "Services_FeatureServices": "Uses: {0}",
    # Capabilities (the order list)
    "Capability_FilmIdentityFromFiles": "Film ids from your files",
    "Capability_FilmIdCrosswalk": "A film's ids at the other services",
    "Capability_ShowIdCrosswalk": "A show's ids at the other services",
    "Capability_FilmSearch": "Finding films",
    "Capability_FilmRuntime": "Running time of films",
    "Capability_FilmSeries": "Film series",
    "Capability_ShowSearch": "Finding shows",
    "Capability_ShowEpisodes": "Episodes of shows",
    "Capability_EpisodeRuntime": "Running time of episodes",
    "Capability_VisionAssessment": "AI verdict on the picture",
    "Capability_UsagePlanLimits": "Usage limits of your plan",
    "Capability_UsageCost": "Cost of the calls",
    # Features
    "Feature_SeriesCompleteness": "Missing episodes (Completeness)",
    "Feature_FilmSeries": "Missing films of a film series (Film series)",
    "Feature_FilmLengthCheck": "Length of films (Health)",
    "Feature_EpisodeLengthCheck": "Length of episodes (Health)",
    "Feature_AiVerdicts": "AI verdict on the picture",
    "Feature_ClaudeUsage": "Claude usage page",
    # Claude Code turned off (Settings → Claude)
    "Claude_StatusTurnedOff": "Off: Claude Code is turned off in Settings → Online services.",
    # TVmaze's credit (its data is CC BY-SA 4.0; commercial use allowed with credit)
    "TvMaze_Attribution": "Show and episode data from TVmaze (tvmaze.com), licensed under CC BY-SA 4.0.",
    # Wikidata's credit (its data is CC0; named as the source of the running times)
    "Wikidata_Attribution": "Running times of films from Wikidata (wikidata.org), available under CC0.",
    # A page whose feature is turned off
    "Services_PageOff": "{0} is off: none of the services it needs is turned on. Turn on {1} in Settings → Online services.",
}
