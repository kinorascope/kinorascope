"""Strings of stopping Analyse & suggest and keeping what it measured. Merged into Strings.resx by strings.py."""

STRINGS = {
    # The question when the film already has an analysis.
    "Encode_StopKeepTitle": "Keep what the analysis measured?",
    "Encode_StopKeepText": "{0}: the analysis you are stopping has measured {1}.\n\nKeep the new: the suggestion is made from these probes by the same rules and replaces the earlier analysis ({2}).\n\nKeep the earlier: the earlier analysis stays. The samples measured now are kept, so analysing this film again with the same settings uses them at once.",
    "Encode_StopKeepProbes": "{0} CRF {1}",
    "Encode_StopKeepEarlier": "{0} → VMAF {1:0.0}, {2:0.00} GB",
    "Encode_StopKeepNew": "Keep the new",
    "Encode_StopKeepOld": "Keep the earlier",
    "Encode_StopKeepGoOn": "Go on measuring",
    "Encode_SuggestCancelHint": "Stops the analysis. The probes it has measured make the suggestion — when the film has an earlier analysis, you are asked which one stays.",
    # A suggestion made from a stopped analysis (the editor's card and the queue's rows).
    "Encode_SuggestStopped": " · stopped by you — made from the probes measured until then: {0}",
    "Encode_RowStopped": " · stopped early",
}
