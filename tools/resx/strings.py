"""Source of truth for src/Kinorascope.Desktop/Resources/Strings.resx (English, neutral culture).

Run: python tools/resx/strings.py  — regenerates the .resx. Add a language later by writing Strings.<culture>.resx
with the same keys.
"""
import os
from xml.sax.saxutils import escape

STRINGS = {
    # Application
    "App_Title": "Kinorascope",
    "App_Subtitle": "Picture-quality analyzer",
    # Navigation
    "Nav_Dashboard": "Dashboard",
    "Nav_Catalog": "Catalog",
    "Nav_Review": "Review",
    "Nav_Analysis": "Analysis",
    "Nav_Libraries": "Libraries",
    "Nav_ClaudeUsage": "Claude usage",
    "Nav_Settings": "Settings",
    "Nav_About": "About",
    # Common
    "Common_Refresh": "Refresh",
    "Common_Save": "Save",
    "Common_Cancel": "Cancel",
    "Common_Add": "Add",
    "Common_Remove": "Remove",
    "Common_Edit": "Edit",
    "Common_Browse": "Browse…",
    "Common_Back": "Back",
    "Common_Yes": "Yes",
    "Common_No": "No",
    "Common_Close": "Close",
    "Common_Any": "Any",
    "Common_All": "All",
    "Common_None": "—",
    "Common_Search": "Search title, episode or collection…",
    "Common_Working": "Working…",
    "Common_Test": "Test",
    "Common_OpenFolder": "Open folder",
    "Common_Play": "Play",
    "Common_CopyPath": "Copy path",
    "Common_Error": "Error",
    "Common_Done": "Done",
    # Quota widget (nav-rail footer)
    "Quota_Header": "Claude subscription",
    "Quota_FiveHour": "5h",
    "Quota_Weekly": "Week",
    "Quota_Unknown": "Quota unknown — no Claude call yet",
    "Quota_ResetsAt": "resets {0}",
    "Quota_Paused": "AI paused until {0}",
    # Dashboard
    "Dashboard_Title": "Dashboard",
    "Dashboard_Subtitle": "Overview of your libraries and analysis progress",
    "Dashboard_Items": "Items",
    "Dashboard_ItemsDetail": "{0} libraries",
    "Dashboard_Analysed": "Analysed",
    "Dashboard_AnalysedDetail": "{0} of {1} with frames",
    "Dashboard_CamSuspects": "Screen-recording suspects",
    "Dashboard_CamSuspectsDetail": "{0} assessed by AI",
    "Dashboard_ToReplace": "To replace",
    "Dashboard_ToReplaceDetail": "marked by you",
    "Dashboard_Libraries": "Libraries",
    "Dashboard_LibraryLine": "{0} items · {1} analysed · {2} suspects · avg {3}",
    # Catalog
    "Catalog_Title": "Catalog",
    "Catalog_Subtitle": "{0} items",
    "Catalog_Library": "Library",
    "Catalog_Tier": "Tier",
    "Catalog_Source": "Source",
    "Catalog_Resolution": "Resolution",
    "Catalog_Hdr": "HDR",
    "Catalog_State": "State",
    "Catalog_Verdict": "Verdict",
    "Catalog_CamSuspectsOnly": "Screen-recording suspects only",
    "Catalog_IncludeMissing": "Include missing",
    "Catalog_Presets": "Presets:",
    "Catalog_PresetUnanalysed": "Not analysed",
    "Catalog_PresetToReplace": "To replace",
    "Catalog_PresetHdBelow1080": "HD below 1080p",
    "Catalog_Preset4kWithoutHdr": "4K without HDR",
    "Catalog_ClearFilters": "Clear filters",
    "Catalog_ColTitle": "Title",
    "Catalog_ColYear": "Year",
    "Catalog_ColLibrary": "Library",
    "Catalog_ColFormat": "Format",
    "Catalog_ColCodec": "Codec",
    "Catalog_ColBitrate": "kbps",
    "Catalog_ColSize": "Size",
    "Catalog_ColDuration": "Duration",
    "Catalog_ColParts": "Parts",
    "Catalog_ColTechnical": "Tech",
    "Catalog_ColMetrics": "Metrics",
    "Catalog_ColAi": "AI",
    "Catalog_ColFinal": "Final",
    "Catalog_ColTier": "Tier",
    "Catalog_ColSource": "Source",
    "Catalog_ColState": "State",
    "Catalog_ColVerdict": "Verdict",
    "Catalog_OpenDetail": "Open detail",
    "Catalog_CaptureFrames": "Capture frames",
    "Catalog_ReRollFrames": "Re-roll frames",
    "Catalog_AssessAi": "Assess with Claude",
    "Catalog_StopBatch": "Stop",
    "Catalog_BatchProgress": "{0} / {1} — {2}",
    "Catalog_BatchDone": "Finished: {0} processed, {1} captured, {2} assessed, {3} failed",
    "Catalog_SelectionCount": "{0} selected",
    "Catalog_Empty": "No items match the filters. Add a library and scan it on the Libraries page.",
    # Item detail
    "Detail_Final": "Final",
    "Detail_Ai": "AI",
    "Detail_Technical": "Technical",
    "Detail_Metrics": "Metrics",
    "Detail_Provisional": "provisional — no AI verdict yet",
    "Detail_TabFrames": "Frames",
    "Detail_TabTechnical": "Technical",
    "Detail_TabAi": "AI verdict",
    "Detail_FrameNote": "Image",
    "Detail_TabHistory": "History",
    "Detail_NoFrames": "No frames captured yet. Use “Capture frames”.",
    "Detail_FrameInfo": "Frame {0} · {1} · part {2}",
    "Detail_CropInfo": "Native 1:1 crop · {0}",
    "Detail_MetricsLine": "YAVG {0:0} · YMIN {1:0} · SAT {2:0.0} · blur {3:0.00} · block {4:0.00}",
    "Detail_Tonemapped": "HDR tonemapped ({0})",
    "Detail_Files": "Files",
    "Detail_Subtitles": "Subtitles",
    "Detail_Video": "Video",
    "Detail_Audio": "Audio",
    "Detail_ProbeError": "Probe error",
    "Detail_NoVerdict": "No AI verdict yet.",
    "Detail_SecondOpinion": "Second opinion (precise model)",
    "Detail_VerdictHeader": "Your verdict",
    "Detail_VerdictBad": "Confirmed bad",
    "Detail_VerdictOk": "OK",
    "Detail_VerdictReplace": "To replace",
    "Detail_VerdictIgnore": "Ignore",
    "Detail_VerdictClear": "Clear",
    "Detail_VerdictNote": "Note",
    "Detail_HistoryCreated": "Created",
    "Detail_HistoryStatus": "Status",
    "Detail_HistoryVerdicts": "AI verdicts",
    "Detail_Reason": "Reason",
    "Detail_Flags": "Flags",
    "Detail_Confidence": "Confidence {0:0.00}",
    "Detail_Model": "Model",
    "Detail_Collection": "Collection: {0}",
    "Detail_Edition": "Edition: {0}",
    # Libraries
    "Libraries_Title": "Libraries",
    "Libraries_Subtitle": "Folders are only read — Kinorascope never changes anything inside them.",
    "Libraries_AddLibrary": "Add library",
    "Libraries_Name": "Name",
    "Libraries_Folder": "Folder",
    "Libraries_Kind": "Kind",
    "Libraries_Profile": "Scoring profile",
    "Libraries_ProfileHint": "SD: the AI verdict dominates (e.g. DivX). HD: resolution and HDR weigh more.",
    "Libraries_Scan": "Scan",
    "Libraries_Scanning": "Scanning…",
    "Libraries_CancelScan": "Cancel scan",
    "Libraries_RemoveConfirmTitle": "Remove library?",
    "Libraries_RemoveConfirm": "Remove “{0}” from the catalogue? Its catalogue entries and cached frames are deleted. The media files are not touched.",
    "Libraries_Stats": "{0} items · {1} missing · {2} analysed · {3} assessed · {4} screen-recording suspects",
    "Libraries_LastScan": "Last scan: {0}",
    "Libraries_NeverScanned": "Never scanned",
    "Libraries_Policy": "AI: {0} · {1} frames · model {2}",
    "Libraries_ScanDone": "{0}: {1} items ({2} new, {3} changed, {4} missing), {5} probed, {6} probe errors, {7} extras skipped",
    "Libraries_AiMode": "AI mode",
    "Libraries_FramesPerItem": "Frames per item",
    "Libraries_Model": "Model",
    "Libraries_Priority": "Priority",
    "Libraries_Enabled": "Enabled",
    "Libraries_SeriesSampling": "Series sampling",
    "Libraries_SaveSettings": "Save library settings",
    "Libraries_Saved": "Library settings saved.",
    # Settings
    "Settings_Title": "Settings",
    "Settings_Subtitle": "Stored in settings.json in the data folder",
    "Settings_TabGeneral": "General",
    "Settings_TabMedia": "Media tools",
    "Settings_TabCapture": "Capture",
    "Settings_TabClaude": "Claude & quota",
    "Settings_TabQuota": "Quota guard",
    "Settings_TabScoring": "Scoring",
    "Settings_DataFolder": "Data folder",
    "Settings_DataFolderHint": "Database, frames, logs and exports live here. Changing it requires a restart.",
    "Settings_ChangeDataFolder": "Change…",
    "Settings_DataFolderChanged": "Data folder changed to {0}. Restart Kinorascope to use it.",
    "Settings_LogLevel": "Log level",
    "Settings_OpenLogs": "Open log folder",
    "Settings_FfmpegPath": "ffmpeg.exe path",
    "Settings_FfprobePath": "ffprobe.exe path",
    "Settings_PathHint": "Leave empty to find it by itself: first in the tools folder of the data folder (Download… below), then on PATH (e.g. a winget installation).",
    "Settings_ReadsPerDisk": "Concurrent reads per physical disk",
    "Settings_ToolFound": "Found: {0}",
    "Settings_ToolMissing": "Not found",
    "Settings_RangeStart": "Timeline start (%)",
    "Settings_RangeEnd": "Timeline end (%)",
    "Settings_BlackThreshold": "Black-frame threshold (mean luma)",
    "Settings_MaxRetries": "Retries per rejected frame",
    "Settings_AiMaxEdge": "Max long edge of AI images (px)",
    "Settings_NativeCrop": "Native 1:1 crop for 1080p/2160p",
    "Settings_NativeCropSize": "Native crop size (px)",
    "Settings_ThumbnailWidth": "Thumbnail width (px)",
    "Settings_CliPath": "claude.exe path",
    "Settings_CliPathHint": "Leave empty for auto-discovery (VS Code extension, PATH).",
    "Settings_DefaultModel": "Default model",
    "Settings_PreciseModel": "Precise / second-opinion model",
    "Settings_Effort": "Effort",
    "Settings_Workers": "Parallel workers",
    "Settings_Timeout": "Timeout per call (s)",
    "Settings_IncludeTitle": "Send title and year with the frames",
    "Settings_PreciseThreshold": "Precise mode: re-check below confidence",
    "Settings_ImageTransport": "Image transport",
    "Settings_HealthCheck": "Check Claude CLI",
    "Settings_FiveHourCeiling": "Pause at 5-hour utilization (%)",
    "Settings_WeeklyCeiling": "Pause at weekly utilization (%)",
    "Settings_ResumeDelay": "Resume delay after reset (min)",
    "Settings_QuotaHint": "Claude's analysis pauses when the 5-hour or the weekly utilization reaches its value here, and continues by itself once both are below again — after the window resets, or soon after you raise a value. The quota is shared with your own Claude usage — the values keep headroom for it.",
    "Settings_CamThreshold": "Screen-recording confidence threshold",
    "Settings_TierBounds": "Tier lower bounds (tenths): Bad, Poor, Standard, Good, Excellent",
    "Settings_Saved": "Settings saved.",
    "Settings_Invalid": "Settings are invalid: {0}",
    # Placeholders
    "Review_Title": "Review",
    "Review_Description": "Walk through the screen-recording suspects with large frames and one-key decisions (C / O / R / I).",
    "Analysis_Title": "Analysis",
    "Analysis_Description": "Unattended, resumable analysis jobs with quota pauses and live progress.",
    "Usage_Title": "Claude usage",
    "Usage_Description": "What the AI assessment used — tokens and cost per call.",
    "Usage_DescriptionPlan": "What the AI assessment used — tokens and cost per call, and your Claude plan's 5-hour and weekly utilization.",
    # About
    "About_Title": "About",
    "About_Version": "Version {0}",
    "About_DataFolder": "Data folder: {0}",
    "About_Description": "Catalogues your film and series libraries and rates the picture quality of every title from 0 to 10.",
    # Startup
    "Startup_DataFolderMissingTitle": "Data folder not available",
    "Startup_DataFolderMissing": "The data folder {0} is not available (drive missing?). Choose another folder or retry.",
    "Startup_ChooseFolder": "Choose folder",
    "Startup_Retry": "Retry",
    "Startup_Fatal": "Kinorascope could not start: {0}",
    "Startup_DataFolderInLibrary": "The data folder {0} lies inside a library. Choose another data folder — the libraries are only read.",
    "Error_Unexpected": "An unexpected error occurred: {0}",
    # Enum display names
    "Tier_Unwatchable": "Unwatchable",
    "Tier_Bad": "Bad (recorded off a screen)",
    "Tier_Poor": "Poor",
    "Tier_Standard": "Standard (SD)",
    "Tier_Good": "Good (HD)",
    "Tier_Excellent": "Excellent",
    "State_NotAnalyzed": "Not analysed",
    "State_Provisional": "Provisional",
    "State_Assessed": "AI assessed",
    "Kind_Movies": "Movies",
    "Kind_Series": "Series",
    "Profile_StandardDefinition": "SD-oriented",
    "Profile_HighDefinition": "HD-oriented",
    "AiMode_AllItems": "All items",
    "AiMode_SuspectsOnly": "Suspects only",
    "AiMode_Off": "Off",
    "Verdict_ConfirmedBad": "Confirmed bad",
    "Verdict_ConfirmedOk": "Confirmed OK",
    "Verdict_ToReplace": "To replace",
    "Verdict_Ignore": "Ignore",
    # Usage page details
    "Usage_FiveHourWindow": "5-hour window",
    "Usage_WeeklyWindow": "Weekly window",
    "Usage_LastCall": "Last call",
    "Usage_Today": "Today",
    "Usage_Week": "Last 7 days",
    "Usage_PerModel": "Per model",
    "Usage_Capacity": "Capacity",
    "Usage_Guard": "Quota guard",
    "Usage_RefreshQuota": "Refresh quota",
    "Usage_ColWhen": "When",
    "Usage_ColPurpose": "Purpose",
    "Usage_ColModel": "Model",
    "Usage_ColTokens": "Tokens",
    "Usage_ColFiveHour": "5h",
    "Usage_ColWeek": "Week",
    "Usage_ColDuration": "Duration",
    "Usage_ColStatus": "Status",
    "Usage_TotalsLine": "{0:N0} calls · {1:N0} tokens · ≈ ${2:0.00} list-price equivalent",
    "Usage_LastCallLine": "{0} · {1} · {2} · {3:N0} context tokens{4} · {5:N0} out ({6:N0} thinking) · {7:0.0} s · ≈ ${8:0.0000}",
    "Usage_ContextOfWindow": " / {0:N0} ({1:P1})",
    "Usage_CapacityLine": "≈ {0:0.00} % of the 5-hour window per item · ≈ {1:N0} items until the 5-hour ceiling · ≈ {2:N0} until the weekly ceiling (sample {3})",
    "Usage_CapacityUnknown": "Not enough calls yet to estimate the cost per item (needs {0} in one window).",
    "Quota_Details": "Pauses at: 5-hour {0:0} %, weekly {1:0} %{2}\n{3}",
    "Quota_Capacity": "\n≈ {0:N0} items until the 5-hour ceiling",
    # Item detail technical tab
    "Detail_Part": "Part {0}",
    "Detail_Size": "Size",
    "Detail_Container": "Container",
    "Detail_Duration": "Duration",
    "Detail_OverallBitrate": "Overall bitrate",
    "Detail_DynamicRange": "Dynamic range",
    "Detail_Format": "Format",
    "Detail_PartCount": "{0} part(s)",
}

HEADER = """<?xml version="1.0" encoding="utf-8"?>
<root>
  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>
  <resheader name="version"><value>2.0</value></resheader>
  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
"""


CSHARP_HEADER = """// <auto-generated>
//     Generated by tools/resx/strings.py from the same table as Strings.resx. Do not edit by hand.
// </auto-generated>
using System.Globalization;
using System.Resources;

namespace Kinorascope.Desktop.Resources;

/// <summary>Strongly typed access to the UI strings in <c>Strings.resx</c> (NFR-10: no hard-coded UI text).</summary>
public static class Strings
{
    private static readonly ResourceManager Manager = new("Kinorascope.Desktop.Resources.Strings", typeof(Strings).Assembly);

    /// <summary>Gets the resource manager (used for enum display names).</summary>
    public static ResourceManager ResourceManager => Manager;

    private static string Get(string key) => Manager.GetString(key, CultureInfo.CurrentUICulture) ?? key;
"""


def merge_extra_tables(here):
    """Merges the per-feature tables tools/resx/strings_*.py (each defines STRINGS) into the main table."""
    import collections
    import glob
    import importlib.util
    import re
    for path in [os.path.join(here, "strings.py")] + sorted(glob.glob(os.path.join(here, "strings_*.py"))):
        # A key written twice in one table: Python keeps the last one silently (a new key once replaced the toolbar's "From"
        # with "from {0}") — read the keys from the text.
        with open(path, encoding="utf-8") as source:
            keys = re.findall(r'^\s*"([A-Za-z0-9_]+)"\s*:', source.read(), re.M)
        repeated = sorted(key for key, count in collections.Counter(keys).items() if count > 1)
        if repeated:
            raise SystemExit(f"String keys written twice in {os.path.basename(path)}: {repeated}")

    for path in sorted(glob.glob(os.path.join(here, "strings_*.py"))):
        spec = importlib.util.spec_from_file_location(os.path.splitext(os.path.basename(path))[0], path)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        duplicates = set(module.STRINGS) & set(STRINGS)
        if duplicates:
            raise SystemExit(f"Duplicate string keys in {os.path.basename(path)}: {sorted(duplicates)}")
        STRINGS.update(module.STRINGS)


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    merge_extra_tables(here)
    resources = os.path.join(here, "..", "..", "src", "Kinorascope.Desktop", "Resources")
    os.makedirs(resources, exist_ok=True)
    with open(os.path.join(resources, "Strings.resx"), "w", encoding="utf-8", newline="\n") as f:
        f.write(HEADER)
        for key in sorted(STRINGS):
            f.write(f'  <data name="{key}" xml:space="preserve"><value>{escape(STRINGS[key])}</value></data>\n')
        f.write("</root>\n")
    with open(os.path.join(resources, "Strings.cs"), "w", encoding="utf-8", newline="\n") as f:
        f.write(CSHARP_HEADER)
        for key in sorted(STRINGS):
            summary = escape(STRINGS[key]).replace("\n", " ")
            f.write(f"\n    /// <summary>Gets the text: {summary}</summary>\n")
            f.write(f'    public static string {key} => Get("{key}");\n')
        f.write("}\n")
    print(f"{len(STRINGS)} strings written to {os.path.normpath(resources)} (Strings.resx + Strings.cs)")


if __name__ == "__main__":
    main()
