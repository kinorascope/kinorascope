"""Strings of the library model that follows the settings' default model, the native crops per film, the verdict that counts, and of the encode candidates that save too little
(2026-12-09): Settings → Default model reached no library before; a candidate whose expected saving is below the required saving is
left out of the list unless its tick is on."""

STRINGS = {
    # Libraries → a library's settings, and Settings → Claude
    "Libraries_ModelDefault": "Default ({0})",
    "Settings_DefaultModelHint": "The model of every library set to Default on the Libraries page — a library can choose its own model "
                                 "there. Second opinions use the precise model below.",

    # Settings → Capture, and the film page's AI tab
    "Settings_NativeCropCount": "Native crops per film",
    "Settings_NativeCropCountHint": "1–5 (3 by default): one from each of the sharpest frames, where the frame shows the most detail. "
                                    "More crops judge the detail of a 1080p or 2160p film more surely and cost more usage per verdict.",
    "Detail_VerdictCounts": "Counts for the score — the middle of this model's verdicts with this question ({0}); AI score {1:0.0}",

    # Re-roll frames (the film page, Review, the Catalog): the earlier analyses and their AI verdicts are deleted
    "ReRoll_Title": "Re-roll frames?",
    "ReRoll_FilmQuestion": "New frames replace the current ones. The current frames and their AI verdicts ({0}) are deleted, together with "
                           "the earlier frame sets ({1}) and their verdicts. This cannot be undone — the new frames need a new verdict.",
    "ReRoll_CatalogQuestion": "New frames replace the current ones of the selected titles ({0}). Their earlier frames and AI verdicts are "
                              "deleted — titles with a verdict: {1}. This cannot be undone.",
    "ReRoll_Yes": "Re-roll and delete",

    # Encode → Candidates
    "Encode_ShowSmallSaving": "Saving under {0:0} %",
    "Encode_ShowSmallSavingHint": "Also list films expected to save less than {0:0} % of their size (Settings → Encode → Required saving): "
                                  "Analyse & suggest would not make them that much smaller. The estimate is rough — the analysis measures it.",
    "Encode_CandidatesSmallSavingHidden": " · {0:N0} saving under {1:0} % not listed",
    "Encode_CandidateSeason": "{0} · season {1} · {2} episodes",
    "Encode_SeasonInQueue": "{0} of these episodes are in the encode queue already.",
    "Encode_SeasonEncodedBefore": "{0} of these episodes were encoded before (see the history).",
}
