"""Strings of the fixes found while writing the user guide: scan phases, a scan without FFprobe, source types, AI flags, frame kinds."""

STRINGS = {
    # Scan progress in words
    "Libraries_PhaseEnumerating": "Listing the files",
    "Libraries_PhaseMatching": "Matching with the catalogue",
    "Libraries_PhaseProbing": "Reading the files",
    "Libraries_PhaseCompleted": "Finished",
    "Libraries_NotProbed": "FFprobe was not found, so {0} files were not read. Download it in Settings → Media tools — the next scan reads them.",

    # Where a copy came from (the AI's source type)
    "Source_Unknown": "Unknown",
    "Source_Cam": "Screen recording",
    "Source_Telesync": "Screen recording, direct sound",
    "Source_Screener": "Preview copy",
    "Source_Vhs": "VHS",
    "Source_TvRip": "TV recording",
    "Source_DvdRip": "From DVD",
    "Source_WebRip": "Web (re-encoded)",
    "Source_WebDl": "Web (original)",
    "Source_BluRay": "Blu-ray",
    "Source_Remux": "Remux",
    "Source_Upscale": "Upscale",

    # What the AI saw in the frames
    "Flag_TheaterScreenEdges": "cinema screen edges",
    "Flag_AudienceSilhouettes": "audience silhouettes",
    "Flag_KeystoneDistortion": "keystone distortion",
    "Flag_WashedOutColors": "washed-out colours",
    "Flag_LiftedOrCrushedBlacks": "lifted or crushed blacks",
    "Flag_BlownHighlights": "blown highlights",
    "Flag_HeavyBlocking": "heavy blocking",
    "Flag_HeavyBlur": "heavy blur",
    "Flag_HeavyNoise": "heavy noise",
    "Flag_Interlacing": "interlacing",
    "Flag_VhsTrackingNoise": "VHS tracking noise",
    "Flag_ChromaBleed": "chroma bleed",
    "Flag_Watermark": "watermark",
    "Flag_ChannelLogo": "TV channel logo",
    "Flag_HardcodedSubtitles": "burned-in subtitles",
    "Flag_Windowboxed": "black bars on all sides",
    "Flag_StretchedAspect": "stretched picture",
    "Flag_ColorCast": "colour cast",
    "Flag_UpscaledSoftness": "soft like an upscale",

    # The film page's frame strip and verdict cards
    "FrameKind_Sampled": "Frame",
    "FrameKind_NativeCrop": "1:1 crop",
    "Detail_PromptVersion": "prompt {0}",

    # Claude usage: the recent calls
    "Purpose_Assessment": "Assessment",
    "Purpose_SecondOpinion": "Second opinion",
    "Purpose_Ping": "Usage refresh",
    "Purpose_SelfTest": "Self-test",
    "Usage_TokensInOut": "{0:N0} in · {1:N0} out",
    "Usage_CallOk": "OK",
    "Usage_CallFailed": "failed",

    # Settings → Claude & quota: how the frames reach Claude Code
    "Transport_Base64StreamJson": "In the message (default)",
    "Transport_FilePathReadTool": "As files Claude Code reads",

    # The film page: an assessment that did not work
    "Detail_AssessFailed": "{0}: {1}",
    "AiFailure_QuotaLimitReached": "Usage limit reached",
    "AiFailure_Timeout": "No answer in time",
    "AiFailure_ProviderUnavailable": "Claude not available",
    "AiFailure_InvalidOutput": "Unreadable answer",
    "AiFailure_ProviderError": "Claude reported an error",
    "AiFailure_Cancelled": "Cancelled",

    # Settings → Claude & quota → Check Claude CLI
    "Settings_HealthAvailable": "Available: {0}",
    "Settings_HealthPath": "Path: {0}",
    "Settings_HealthVersion": "Version: {0}",
    "Settings_HealthSignedIn": "Signed in: {0} ({1}, {2})",
    "Settings_HealthSelfTest": "Self-test: {0}",
    "Settings_HealthSelfTestNotRun": "not run",
    "Settings_HealthSelfTestPassed": "passed",
    "Settings_HealthSelfTestFailed": "FAILED",

    # Settings → Scoring: the question after a change of the tiers or the CAM threshold
    "Settings_RescoreTitle": "Rescore with the new settings?",

    # The film page's Health tab: a file without a finding that was never checked (or whose check failed)
    "Detail_HealthNotChecked": "{0}: {1}",

    # Settings → Storage: the purge of superseded frames names what it removes
    "Settings_PurgeSupersededCount": "Delete the frame images of superseded analyses (re-rolls, changed files): {0}? The analysis records and their metrics stay; your films are not touched.",
    "Settings_PurgeNothing": "No superseded analyses with frames — nothing to purge.",

    # About: notices
    "About_Notices": "Notices",
    "About_NoticeAnthropicApi": "The AI verdict uses your own Anthropic API key; Anthropic charges your API account, and its terms apply to that use. Kinorascope is not affiliated with or endorsed by Anthropic. Claude is a trademark of Anthropic.",
    "About_NoticeClaude": "The AI verdict uses your own Anthropic API key, or your own Claude Code installation and your own Claude plan; Anthropic's terms apply to that use. Kinorascope is not affiliated with or endorsed by Anthropic. Claude is a trademark of Anthropic.",
    "About_Trademarks": "Kinorascope is an independent program, not affiliated with, sponsored or endorsed by any company named here. Plex and Plex Media Server are trademarks of Plex and used under a license. GoPro and HERO are trademarks or registered trademarks of GoPro, Inc. Dolby and Dolby Vision are trademarks of Dolby Laboratories Licensing Corporation. HDR10+ is a trademark of HDR10+ Technologies, LLC. IMDb is a trademark of IMDb.com, Inc. x265 is a registered trademark of MulticoreWare, Inc. FFmpeg is a trademark of Fabrice Bellard. Blu-ray is a trademark of the Blu-ray Disc Association. Microsoft, Microsoft Store and Windows are trademarks of the Microsoft group of companies. These names only describe the files, formats and services Kinorascope works with.",
    "About_Patents": "Video formats such as H.265 (HEVC) may be covered by patents in some countries. Kinorascope includes no encoder and grants no patent licence; the tools you download come with their own terms.",
    "About_Copyright": "Copyright © 2026 Ivan Stanojkovski. All rights reserved. Free to use under the End-User License Agreement.",
    # The film page's History tab: an analysis's state in words.
    "AnalysisStatus_Pending": "Waiting",
    "AnalysisStatus_FramesCaptured": "Frames captured",
    "AnalysisStatus_Completed": "Completed",
    "AnalysisStatus_Failed": "Failed",
    "AnalysisStatus_Superseded": "Replaced by a newer one",
}
