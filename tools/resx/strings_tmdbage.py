"""Strings of keeping TMDB data no older than six months (TMDB's terms): refreshed in the background, removed when it cannot be.
Merged into Strings.resx by strings.py."""

STRINGS = {
    # The short line at the foot of the Completeness and Film series pages.
    "TmdbAge_PageNote": "TMDB data is refreshed automatically after five and a half months, or removed before it is six months old when it cannot be refreshed.",
    # Settings → Online services.
    "TmdbAge_SettingsNote": "TMDB data is kept for less than six months: after five and a half months it is refreshed automatically in the background, with your key. "
                            "When that is not possible — no key, TMDB cannot be reached, or the show or film is no longer on TMDB — it is "
                            "tried again for up to 14 days (never past six months), then that show's or film's TMDB data is removed. Your links, ignores and choices stay; "
                            "the show or film then needs a new check.",
    # Completeness: a show whose TMDB data was removed.
    "TmdbAge_StatusCheckAgain": "Check again",
    "TmdbAge_DetailRemoved": "TMDB data removed on {0} — it could not be refreshed within six months. Check this show or Check series reads it again.",
    "TmdbAge_SummaryShows": " · {0:N0} to check again",
    # Film series: films and series whose TMDB data was removed.
    "TmdbAge_SummaryFilms": " · {0:N0} films and {1:N0} series to check again",
    "TmdbAge_ChoiceCheckAgain": "matched — check again",
}
