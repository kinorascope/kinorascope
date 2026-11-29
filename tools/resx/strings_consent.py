"""The user's opt-in before frames go to Claude (Microsoft Store policy 10.5.2): the question, the Settings row and the status
while Claude Code is ready but not turned on. Merged into Strings.resx by strings.py."""

STRINGS = {
    # The question — asked once when Claude Code is found and signed in, and from Settings → Turn on Claude…
    "Consent_Title": "Send frames to Claude?",
    # {0} = the way(s) to Claude turned on (Consent_Way*), {1} = what an assessment costs that way (Consent_Cost*).
    "Consent_Text": (
        "Kinorascope can ask Claude to judge the picture of a film or an episode. For that it sends, through {0}:\n\n"
        "•  up to five still frames of the film (JPEG pictures),\n"
        "•  its technical facts (resolution, codec, bitrate …),\n"
        "•  its title and year — unless you turn that off in Settings → Claude & quota.\n\n"
        "They go to Anthropic, the maker of Claude. {1} Anthropic's terms and privacy policy apply to what is sent.\n\n"
        "Nothing is sent until you agree. You can turn Claude off at any time in Settings → Claude & quota; without Claude the app "
        "catalogues, scores from the technical analysis, checks and re-encodes as usual."
    ),
    "Consent_WayApi": "your own Anthropic API key",
    "Consent_WayClaudeCode": "your own Claude Code",
    "Consent_WayBoth": "your own Anthropic API key or your own Claude Code",
    "Consent_CostApi": "Every assessment is charged to your Anthropic API account, never above the limits you set.",
    "Consent_CostClaudeCode": "Every assessment uses part of your Claude plan's usage limits; the Quota Guard keeps the app below the limits you set.",
    "Consent_CostBoth": (
        "Through the API key every assessment is charged to your Anthropic API account, never above the limits you set; through Claude Code it "
        "uses part of your Claude plan's usage limits, below the ceilings you set."
    ),
    "Consent_Agree": "Turn on Claude",
    "Consent_NotNow": "Not now",
    # Settings → Claude & quota
    "Consent_Label": "Sending frames to Claude",
    "Consent_Given": "On — you agreed on {0}.",
    "Consent_None": "Off — nothing is sent to Claude.",
    "Consent_TurnOn": "Turn on Claude…",
    "Consent_TurnOff": "Turn off Claude",
    "Consent_Hint": "Signing out of Claude Code turns this off too; the app asks again after the next sign-in.",
    "Consent_TurnOffTitle": "Turn off Claude?",
    "Consent_TurnOffQuestion": "No frames, titles or questions will be sent to Claude any more. Verdicts already stored stay. You can turn it on again at any time.",
    "Consent_HealthOff": "Claude is off: you have not agreed to send frames to Claude (the self-test does not run either).",
    # The status line while Claude Code is ready but not turned on
    "Claude_StatusOffNoConsent": "Claude Code {0} is signed in — Claude is off until you turn it on below.",
    # Without Claude Code (the Store edition) or beside it: the API's state
    "Claude_StatusApiReady": "Ready — an Anthropic API key is stored.",
    "Claude_StatusApiNoConsent": "An Anthropic API key is stored — Claude is off until you turn it on below.",
    "Claude_StatusApiNoKey": "Not connected — no Anthropic API key is stored. Enter one below.",
}
