"""Claude through the user's own Anthropic API key: Settings → Claude & quota → Anthropic API (the key, its test, the
spending limits in dollars or tokens, what was used), the Claude usage page's API card. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Api_Section": "Anthropic API — your own key",
    "Api_Hint": (
        "Claude can judge the frames through your own Anthropic API key. Anthropic charges your API account per call — roughly a cent "
        "for an SD film and two for an HD one with Sonnet, an estimate that varies from film to film — and Kinorascope never goes over "
        "the limits below. "
        "Create a key in the Anthropic Console under API keys."
    ),
    "Api_Key": "API key",
    "Api_KeyShowHint": "Show or hide the key",
    "Api_Test": "Test key",
    "Api_Remove": "Remove key",
    "Api_KeyStored": "A key is stored.",
    "Api_KeyNone": "No key stored.",
    "Api_KeyNew": "The new key is stored when you click Save.",
    "Api_KeyRemoved": "The key will be removed when you click Save.",
    "Api_KeyHint": "Stored when you click Save, encrypted so that only your Windows account can read it. Test key asks Anthropic for its list of models, which costs nothing.",
    "Api_LimitUnit": "Limits in",
    "Api_UnitDollars": "US dollars",
    "Api_UnitTokens": "Tokens",
    "Api_DailyLimit": "Daily limit",
    "Api_MonthlyLimit": "Monthly limit",
    "Api_LimitHint": (
        "A call is made only when the most it could use still fits within both limits. A day and a month follow this PC's calendar; "
        "when a limit is reached, the API waits for the next day or month and another way to Claude, if one is on, answers meanwhile."
    ),
    "Api_Spending": "Used today: {0} of {1} · this month: {2} of {3}",
    "Api_Calls": "{0} calls today, {1} this month",
    "Usage_ApiTitle": "Anthropic API",
    "Analysis_PlanApiLine": "Through the Anthropic API: about {0} at most — never above the daily and monthly limits in Settings → Claude & quota.",
    "Usage_ApiSubtitle": "What your own API key used, against the limits in Settings → Claude & quota.",
}
