using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Bitrate;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Settings;

/// <summary>
/// User settings stored in <c>&lt;DataFolder&gt;\settings.json</c>. Plain, serialisable classes with defaults;
/// converted into validated domain policies where they are used.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Gets or sets general settings.</summary>
    public GeneralSettings General { get; set; } = new();

    /// <summary>Gets or sets FFmpeg/FFprobe settings.</summary>
    public MediaToolsSettings MediaTools { get; set; } = new();

    /// <summary>Gets or sets frame capture settings.</summary>
    public CaptureSettings Capture { get; set; } = new();

    /// <summary>Gets or sets Claude CLI settings.</summary>
    public ClaudeSettings Claude { get; set; } = new();

    /// <summary>Gets or sets Quota Guard settings.</summary>
    public QuotaGuardSettings QuotaGuard { get; set; } = new();

    /// <summary>Gets or sets scoring settings.</summary>
    public ScoringSettings Scoring { get; set; } = new();

    /// <summary>Gets or sets the online reference data settings (series completeness).</summary>
    public MetadataSettings Metadata { get; set; } = new();

    /// <summary>Gets or sets the online services turned off and their order per capability.</summary>
    public ServicesSettings Services { get; set; } = new();

    /// <summary>Gets or sets the Anthropic API — the user's own key and its spending limits.</summary>
    public AnthropicApiSettings AnthropicApi { get; set; } = new();

    /// <summary>Gets or sets the re-encoding settings.</summary>
    public EncodeSettings Encode { get; set; } = new();

    /// <summary>Gets or sets the dashboard's cards.</summary>
    public DashboardSettings Dashboard { get; set; } = new();

    /// <summary>Gets or sets the bitrate &amp; sound graphs.</summary>
    public BitrateSettings Bitrate { get; set; } = new();
}

/// <summary>Bitrate &amp; sound graphs.</summary>
public sealed class BitrateSettings
{
    /// <summary>Gets or sets how fine the video of a new measurement is kept (per second by default, per frame on request).</summary>
    public BitrateDetail Detail { get; set; } = BitrateDetail.PerSecond;

    /// <summary>Gets or sets a value indicating whether a measurement reads every audio track (only the default track by default).</summary>
    public bool AllAudioTracks { get; set; }

    /// <summary>Gets or sets a value indicating whether a finished encode gets its original's and its own graph measured.</summary>
    public bool MeasureAfterEncode { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether <i>Sync libraries</i> queues the new and replaced films and episodes for their graphs.
    /// </summary>
    public bool MeasureAfterSync { get; set; } = true;
}

/// <summary>Re-encoding to H.265.</summary>
public sealed class EncodeSettings
{
    /// <summary>Proposed encode folder — confirmed by the user on first use.</summary>
    public static readonly string ProposedFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Kinorascope encodes");

    /// <summary>
    /// Gets or sets the encode folder the user chose; <see langword="null"/> until chosen. Never inside a library, the frame store or
    /// the tools folder (validated).
    /// </summary>
    public string? Folder { get; set; }

    /// <summary>Gets or sets whether the output goes into a sub-folder named like the source's folder.</summary>
    public OutputFolderLayout Layout { get; set; } = OutputFolderLayout.SourceFolderName;

    /// <summary>Gets or sets the default goal of new queue entries.</summary>
    public TranscodeGoal Goal { get; set; } = TranscodeGoal.Balanced;

    /// <summary>Gets or sets the time budget as a multiple of the film length (guidance for the preset).</summary>
    public double TimeBudget { get; set; } = SpeedPolicy.DefaultBudget;

    /// <summary>
    /// Gets or sets the saving a re-encode must reach in percent of the source: <em>Analyse &amp; suggest</em>
    /// never suggests a larger file and stops lowering the CRF where the film would no longer be this much smaller.
    /// </summary>
    public double RequiredSavingPercent { get; set; } = SuggestionPolicy.DefaultRequiredSavingPercent;

    /// <summary>
    /// Gets or sets which encoders <em>Analyse &amp; suggest</em> tries for a film: x265 and AV1 by default —
    /// the smaller file at the target VMAF wins.
    /// </summary>
    public SuggestEncoders SuggestEncoders { get; set; } = SuggestEncoders.Both;

    /// <summary>
    /// Gets or sets how far below the VMAF target the weakest sample of a CRF may be; 0 = only
    /// the mean decides.
    /// </summary>
    public double WeakestSampleMargin { get; set; } = SuggestRules.DefaultWeakestMargin;

    /// <summary>Gets or sets which point <em>Analyse &amp; suggest</em> suggests (and <em>Accept all</em> takes): balanced (default) or the smallest file.</summary>
    public SuggestChoice SuggestChoice { get; set; } = SuggestChoice.Balanced;

    /// <summary>
    /// Gets or sets the VMAF a doubling of the file must buy for a better CRF; 0 = no balancing.
    /// </summary>
    public double BalancePerDoubling { get; set; } = SuggestRules.DefaultPerDoubling;

    /// <summary>Gets or sets how far above the target balancing may go (2: up to VMAF 97 for 95); 0 = no ceiling.</summary>
    public double BalanceCeilingAbove { get; set; } = SuggestRules.DefaultCeilingAbove;

    /// <summary>Gets or sets a value indicating whether the search aims higher by what the verified encodes show.</summary>
    public bool CalibrateFromVerifications { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the balanced threshold is learned from the user's choices.</summary>
    public bool LearnFromChoices { get; set; } = true;

    /// <summary>Gets or sets since when the user's choices count (<em>Reset</em> forgets the earlier ones), or <see langword="null"/> for all.</summary>
    public DateTime? LearnSinceUtc { get; set; }

    /// <summary>Gets or sets the default audio handling.</summary>
    public AudioHandling Audio { get; set; } = AudioHandling.ConvertLarge;

    /// <summary>Gets or sets the codec of converted audio tracks.</summary>
    public AudioCodec AudioCodec { get; set; } = AudioCodec.Ac3;

    /// <summary>Gets or sets the audio languages left out of every encode (the remembered unticked languages).</summary>
    public List<string> ExcludedAudioLanguages { get; set; } = [];

    /// <summary>Gets or sets the subtitle languages left out of every encode.</summary>
    public List<string> ExcludedSubtitleLanguages { get; set; } = [];

    /// <summary>
    /// Gets or sets the languages a new film's default audio track is chosen by, in order of preference (the first with a kept track wins;
    /// empty = the file's own mark).
    /// </summary>
    public List<string> DefaultAudioLanguages { get; set; } = [];

    /// <summary>Gets or sets the languages a new film's default subtitle track is chosen by, in order of preference.</summary>
    public List<string> DefaultSubtitleLanguages { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether a new film shows no subtitle by default (wins over the subtitle languages).</summary>
    public bool NoDefaultSubtitle { get; set; }

    /// <summary>Gets or sets the default handling of HDR10+ / Dolby Vision.</summary>
    public DynamicHdrHandling DynamicHdr { get; set; } = DynamicHdrHandling.Keep;

    /// <summary>Gets or sets a value indicating whether VMAF is measured after every encode.</summary>
    public bool VerifyWithVmaf { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether a film's temporary files (test segments, compare frames) are removed when it is
    /// encoded without warnings. A film with warnings keeps them for a look.
    /// </summary>
    public bool RemoveTempAfterCleanEncode { get; set; } = true;

    /// <summary>Gets or sets how many logical processors stay free for the user's work (0 = use all).</summary>
    public int LeaveCoresFree { get; set; }

    /// <summary>
    /// Gets or sets how many parts of a film are encoded at once: 0 = the app decides from the processor share of the
    /// first part (a 720p film leaves most of the processor idle), 1 = one after the other, 2–4 = always that many.
    /// </summary>
    public int PartsAtOnce { get; set; }

    /// <summary>
    /// Gets or sets what the encode queue does with the waiting entries without an accepted suggestion — the user's last choice at
    /// <em>Start queue</em>, offered again there.
    /// </summary>
    public UnacceptedEntries UnacceptedEntries { get; set; } = UnacceptedEntries.AcceptWhenReady;

    /// <summary>Gets or sets the hour (0–23) from which queued encodes may start, or <see langword="null"/> for any time.</summary>
    public int? WindowStartHour { get; set; }

    /// <summary>Gets or sets the hour (0–23) at which no new encode starts, or <see langword="null"/>.</summary>
    public int? WindowEndHour { get; set; }

    /// <summary>Gets or sets what the candidate list shows and how it is sorted.</summary>
    public CandidateListSettings Candidates { get; set; } = new();

    /// <summary>Gets or sets how the Encode page's lists look.</summary>
    public EncodePageSettings Page { get; set; } = new();

    /// <summary>Gets or sets the settings of GoPro clips — apart from the films'.</summary>
    public GoProEncodeSettings GoPro { get; set; } = new();

    /// <summary>Creates the settings of a new queue entry for a source of the given resolution.</summary>
    /// <param name="resolution">Source resolution.</param>
    /// <returns>The settings.</returns>
    public TranscodeSettings CreateDefaults(Kinorascope.Domain.Catalog.ResolutionClass resolution)
    {
        var (surround, stereo) = TranscodeSettings.DefaultAudioBitrates(AudioCodec);
        return TranscodeSettings.Default with
        {
            Goal = Goal is TranscodeGoal.TargetSize or TranscodeGoal.QualityTarget ? TranscodeGoal.Balanced : Goal,
            Quality = QualityPolicy.CrfFor(Goal, resolution),
            Audio = Audio,
            AudioCodec = AudioCodec,
            SurroundKbps = surround,
            StereoKbps = stereo,
            ExcludedAudioLanguages = [.. ExcludedAudioLanguages],
            ExcludedSubtitleLanguages = [.. ExcludedSubtitleLanguages],
            DefaultAudioLanguages = [.. DefaultAudioLanguages],
            DefaultSubtitleLanguages = [.. DefaultSubtitleLanguages],
            NoDefaultSubtitle = NoDefaultSubtitle,
            DynamicHdr = DynamicHdr,
            VerifyWithVmaf = VerifyWithVmaf,
        };
    }
}

/// <summary>
/// GoPro clips: which encoders <i>Analyse &amp;
/// suggest</i> tries (AV1 by default — on their clips the same VMAF at about half of x265's size), the speed and the saving a re-encode must
/// reach. The rules of the suggestion (target, balance, ceiling) are the films'; what is learned is learned per kind.
/// </summary>
public sealed class GoProEncodeSettings
{
    /// <summary>The first CRF of a GoPro clip's search with SVT-AV1 (VMAF ≈ 95–99 on their walks and streets).</summary>
    public const double DefaultAv1Quality = 48;

    /// <summary>The first CRF of a GoPro clip's search with x265.</summary>
    public const double DefaultX265Quality = 30;

    /// <summary>Gets or sets which encoders <i>Analyse &amp; suggest</i> tries for a GoPro clip — and the encoder of a new GoPro entry.</summary>
    public SuggestEncoders SuggestEncoders { get; set; } = SuggestEncoders.Av1;

    /// <summary>Gets or sets the speed (x265 preset; SVT-AV1 maps it — Slow = preset 4, ≈ 9.5 fps on 4K, Medium = 6, ≈ 15 fps).</summary>
    public X265Preset Preset { get; set; } = X265Preset.Slow;

    /// <summary>Gets or sets the saving a re-encode of a GoPro clip must reach in percent of the source.</summary>
    public double RequiredSavingPercent { get; set; } = SuggestionPolicy.DefaultRequiredSavingPercent;

    /// <summary>Creates the settings of a new GoPro entry: the first encoder to try at its first CRF, the clip's sound copied.</summary>
    /// <returns>The settings.</returns>
    public TranscodeSettings CreateDefaults()
    {
        var encoder = SuggestEncoders == SuggestEncoders.X265 ? VideoEncoder.X265 : VideoEncoder.SvtAv1;
        return TranscodeSettings.Default with
        {
            Goal = TranscodeGoal.QualityTarget,
            Encoder = encoder,
            Quality = encoder == VideoEncoder.SvtAv1 ? DefaultAv1Quality : DefaultX265Quality,
            Preset = Preset,
            Audio = AudioHandling.KeepAll,
            VerifyWithVmaf = true,
        };
    }
}

/// <summary>
/// The Encode page's candidate list:
/// which resolutions, HDR and already efficient files are listed, and the order. Remembered between sessions.
/// </summary>
public sealed class CandidateListSettings
{
    /// <summary>Gets or sets the resolutions listed (SD stands for SD and below); 4K is left out by default.</summary>
    public List<ResolutionClass> Resolutions { get; set; } = [ResolutionClass.Hd720, ResolutionClass.Fhd1080];

    /// <summary>Gets or sets a value indicating whether HDR10, HDR10+ and Dolby Vision files are listed.</summary>
    public bool IncludeHdr { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether files already in HEVC / AV1 / VP9 are listed.</summary>
    public bool IncludeEfficient { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether films whose expected saving is below Settings → Encode → <em>Required saving</em> are
    /// listed too (left out by default: <em>Analyse &amp; suggest</em> would not make them smaller by that much anyway).
    /// </summary>
    public bool IncludeSmallSaving { get; set; }

    /// <summary>Gets or sets the order.</summary>
    public CandidateSort Sort { get; set; } = CandidateSort.Size;

    /// <summary>Gets or sets a value indicating whether the order is descending (the largest, newest, Z first).</summary>
    public bool Descending { get; set; } = true;
}

/// <summary>
/// How the Encode page's lists look ("a compact and a detailed view — on my resolution I see only
/// 3–4 films", "collapse Finished"): one line per film with the selected one in full, the finished list open or closed, and the
/// width of the lists. Remembered between sessions.
/// </summary>
public sealed class EncodePageSettings
{
    /// <summary>The lists' default width.</summary>
    public const double DefaultListWidth = 460;

    /// <summary>Gets or sets a value indicating whether the lists show one line per film (the selected film in full).</summary>
    public bool Compact { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the finished encodes are listed under the queue.</summary>
    public bool FinishedExpanded { get; set; } = true;

    /// <summary>Gets or sets the lists' width (pixels).</summary>
    public double ListWidth { get; set; } = DefaultListWidth;
}

/// <summary>The order of the candidate list.</summary>
public enum CandidateSort
{
    /// <summary>File size.</summary>
    Size = 0,

    /// <summary>Expected saving.</summary>
    Saving = 1,

    /// <summary>Title.</summary>
    Title = 2,

    /// <summary>Year.</summary>
    Year = 3,
}

/// <summary>
/// The online services as plug-ins: the services the user turned off (every built-in service is on otherwise — Plex has its own
/// switch, <see cref="MetadataSettings.UsePlexIds"/>) and, per capability, the order in which the services answer.
/// </summary>
public sealed class ServicesSettings
{
    /// <summary>Gets or sets the ids of the services turned off (<c>tmdb</c>, <c>tvmaze</c> …).</summary>
    public List<string> Off { get; set; } = [];

    /// <summary>Gets or sets the order of the services per capability (the capability's name → service ids); a service not listed follows
    /// in the default order.</summary>
    public Dictionary<string, List<string>> Order { get; set; } = [];
}

/// <summary>
/// Claude through the user's own Anthropic API key: the key and the spending limits per local day and month, in dollars or
/// tokens — never crossed (<c>ApiSpendingPolicy</c>). The models are the ones of Settings → Claude (the families <c>sonnet</c> / <c>opus</c> /
/// <c>haiku</c>), the consent the same as Claude Code's.
/// </summary>
public sealed class AnthropicApiSettings
{
    /// <summary>
    /// Gets or sets the API key, encrypted for the current Windows user (DPAPI, base64). Never stored or logged in plain text.
    /// </summary>
    public string? KeyProtected { get; set; }

    /// <summary>Gets or sets what the limits count.</summary>
    public Usage.SpendingUnit Unit { get; set; } = Usage.SpendingUnit.Dollars;

    /// <summary>Gets or sets the most the API may cost in one local day (USD).</summary>
    public double DailyLimitUsd { get; set; } = 5;

    /// <summary>Gets or sets the most the API may cost in one local month (USD).</summary>
    public double MonthlyLimitUsd { get; set; } = 20;

    /// <summary>Gets or sets the most tokens the API may use in one local day.</summary>
    public long DailyLimitTokens { get; set; } = 2_500_000;

    /// <summary>Gets or sets the most tokens the API may use in one local month.</summary>
    public long MonthlyLimitTokens { get; set; } = 10_000_000;
}

/// <summary>Online reference data (TMDB) for series completeness.</summary>
public sealed class MetadataSettings
{
    /// <summary>
    /// Gets or sets the TMDB API key or API Read Access Token, encrypted for the current Windows user (DPAPI, base64). Never
    /// stored or logged in plain text.
    /// </summary>
    public string? TmdbKeyProtected { get; set; }

    /// <summary>Gets or sets the language of show and episode names (TMDB <c>language</c> parameter).</summary>
    public string Language { get; set; } = "en-US";

    /// <summary>
    /// Gets or sets a value indicating whether the film check takes the films' TMDB ids from the user's Plex Media Server when its
    /// database is found on this PC (read-only — reading it directly is not supported by Plex). Off for a new installation
    /// (2026-11-22); a settings file that stores <c>usePlexIds: true</c> keeps it on (System.Text.Json sets only the values the file
    /// holds, the rest keep these defaults).
    /// </summary>
    public bool UsePlexIds { get; set; }

    /// <summary>
    /// Gets or sets the path of Plex's library database (<c>com.plexapp.plugins.library.db</c>); <see langword="null"/> finds it
    /// (registry <c>LocalAppDataPath</c>, else <c>%LOCALAPPDATA%\Plex Media Server</c>).
    /// </summary>
    public string? PlexDatabasePath { get; set; }
}

/// <summary>General settings.</summary>
public sealed class GeneralSettings
{
    /// <summary>Gets or sets the minimum log level (Trace, Debug, Info, Warn, Error, Fatal).</summary>
    public string LogLevel { get; set; } = "Info";

    /// <summary>
    /// Gets or sets a value indicating whether closing the window keeps Kinorascope running in the notification area, so that
    /// a multi-day analysis job continues (Phase 7.4). "Exit" in the tray menu ends the application.
    /// </summary>
    public bool KeepRunningInTray { get; set; } = true;

    /// <summary>Gets or sets the look of the window: light (as before), dark or the way Windows shows apps.</summary>
    public ThemeChoice Theme { get; set; } = ThemeChoice.Light;
}

/// <summary>The user's choice of theme. A new theme is a new value here and a new palette file in the desktop app.</summary>
public enum ThemeChoice
{
    /// <summary>The light theme (the default).</summary>
    Light,

    /// <summary>The dark theme (Windows 11 dark).</summary>
    Dark,

    /// <summary>Follows Windows' <em>app mode</em> (light or dark) and changes with it.</summary>
    System,
}

/// <summary>Which theme shows for a choice, and what the one-click switch chooses.</summary>
public static class ThemePolicy
{
    /// <summary>Whether the dark theme shows.</summary>
    /// <param name="choice">The user's choice.</param>
    /// <param name="windowsAppsDark">Whether Windows shows apps dark.</param>
    /// <returns><see langword="true"/> for the dark theme.</returns>
    public static bool IsDark(ThemeChoice choice, bool windowsAppsDark) => choice switch
    {
        ThemeChoice.Dark => true,
        ThemeChoice.System => windowsAppsDark,
        _ => false,
    };

    /// <summary>The choice after the switch in the navigation rail: the other of light and dark than what shows now.</summary>
    /// <param name="choice">The user's choice.</param>
    /// <param name="windowsAppsDark">Whether Windows shows apps dark.</param>
    /// <returns><see cref="ThemeChoice.Light"/> or <see cref="ThemeChoice.Dark"/>.</returns>
    public static ThemeChoice Toggle(ThemeChoice choice, bool windowsAppsDark) => IsDark(choice, windowsAppsDark) ? ThemeChoice.Light : ThemeChoice.Dark;
}

/// <summary>FFmpeg/FFprobe settings.</summary>
public sealed class MediaToolsSettings
{
    /// <summary>Gets or sets an explicit <c>ffmpeg.exe</c> path; <see langword="null"/> uses PATH.</summary>
    public string? FfmpegPath { get; set; }

    /// <summary>Gets or sets an explicit <c>ffprobe.exe</c> path; <see langword="null"/> uses PATH.</summary>
    public string? FfprobePath { get; set; }

    /// <summary>Gets or sets the number of concurrent reads per physical disk.</summary>
    public int ReadConcurrencyPerDisk { get; set; } = 2;

    /// <summary>Gets or sets the FFprobe timeout in seconds.</summary>
    public int ProbeTimeoutSeconds { get; set; } = 60;

    /// <summary>Gets or sets the timeout of one frame capture in seconds.</summary>
    public int CaptureTimeoutSeconds { get; set; } = 90;

    /// <summary>Gets or sets the MKVToolNix folder (<c>mkvmerge.exe</c>, <c>mkvpropedit.exe</c>); <see langword="null"/> searches.</summary>
    public string? MkvToolNixFolder { get; set; }

    /// <summary>Gets or sets an explicit <c>dovi_tool.exe</c> path; <see langword="null"/> searches.</summary>
    public string? DoviToolPath { get; set; }

    /// <summary>Gets or sets an explicit <c>hdr10plus_tool.exe</c> path; <see langword="null"/> searches.</summary>
    public string? Hdr10PlusToolPath { get; set; }
}

/// <summary>Frame capture settings.</summary>
public sealed class CaptureSettings
{
    /// <summary>Gets or sets the start of the usable timeline in percent.</summary>
    public double RangeStartPercent { get; set; } = 8;

    /// <summary>Gets or sets the end of the usable timeline in percent.</summary>
    public double RangeEndPercent { get; set; } = 92;

    /// <summary>Gets or sets the mean-luma threshold below which a frame counts as black.</summary>
    public double BlackFrameLumaThreshold { get; set; } = 20;

    /// <summary>
    /// Gets or sets the brightest-pixel luma below which a dark frame counts as black — a dark scene with highlights is kept.
    /// </summary>
    public double BlackFrameHighlightThreshold { get; set; } = 80;

    /// <summary>Gets or sets the mean-luma threshold above which a frame counts as white.</summary>
    public double WhiteFrameLumaThreshold { get; set; } = 235;

    /// <summary>Gets or sets the number of retries for a rejected frame.</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>Gets or sets how many seconds later a rejected frame is retried.</summary>
    public double RetryOffsetSeconds { get; set; } = 7;

    /// <summary>Gets or sets the thumbnail width in pixels.</summary>
    public int ThumbnailWidth { get; set; } = 320;

    /// <summary>Gets or sets the maximum long edge of images sent to the AI.</summary>
    public int AiMaxImageEdge { get; set; } = 1280;

    /// <summary>Gets or sets a value indicating whether FHD/UHD items get a native 1:1 crop.</summary>
    public bool NativeCropEnabled { get; set; } = true;

    /// <summary>Gets or sets the size of the native crop in pixels.</summary>
    public int NativeCropSize { get; set; } = 1024;

    /// <summary>
    /// Gets or sets how many native crops an FHD/UHD item gets — one each from the sharpest frames, where the frame shows the most detail
    /// (<see cref="CropPlacementPolicy"/>).
    /// </summary>
    public int NativeCropCount { get; set; } = CropPlacementPolicy.DefaultCropCount;

    /// <summary>Converts the settings into a frame placement policy.</summary>
    /// <returns>The policy.</returns>
    public FramePlacementPolicy ToPlacementPolicy() =>
        FramePlacementPolicy.Create(RangeStartPercent / 100.0, RangeEndPercent / 100.0, TimeSpan.FromSeconds(RetryOffsetSeconds));
}

/// <summary>Claude Code CLI settings.</summary>
public sealed class ClaudeSettings
{
    /// <summary>Gets or sets an explicit <c>claude.exe</c> path; <see langword="null"/> enables auto-discovery.</summary>
    public string? CliPathOverride { get; set; }

    /// <summary>Gets or sets the default model alias — the model of every library whose model is <em>Default</em>.</summary>
    public string DefaultModel { get; set; } = "sonnet";

    /// <summary>Gets or sets the model used for second opinions and Precise mode.</summary>
    public string PreciseModel { get; set; } = "opus";

    /// <summary>Gets or sets the effort level (low, medium, high).</summary>
    public string Effort { get; set; } = "low";

    /// <summary>Gets or sets the number of parallel CLI workers.</summary>
    public int Workers { get; set; } = 1;

    /// <summary>Gets or sets the timeout of one CLI call in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 180;

    /// <summary>
    /// Gets or sets when the user agreed to send frames to Claude (UTC); <see langword="null"/> = not agreed — no call goes to Claude
    /// (Microsoft Store policy 10.5.2: personal information goes to a third party only after an opt-in). Stored at once, not with
    /// Settings → <i>Save</i>; cleared when Claude Code is seen signed out, so the next sign-in asks again.
    /// </summary>
    public DateTime? FramesConsentUtc { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the user answered <i>Not now</i> or turned Claude off: the app does not ask again by itself
    /// until Claude Code is signed out and in again (Settings → <i>Turn on Claude…</i> asks at any time).
    /// </summary>
    public bool FramesConsentDeclined { get; set; }

    /// <summary>Gets or sets a value indicating whether title and year are sent with the frames.</summary>
    public bool IncludeTitleAndYear { get; set; } = true;

    /// <summary>Gets or sets the image transport: <c>Base64StreamJson</c> (default) or <c>FilePathReadTool</c> (fallback).</summary>
    public string ImageTransport { get; set; } = "Base64StreamJson";

    /// <summary>Gets or sets how many times a failed call is retried.</summary>
    public int RetryCount { get; set; } = 2;

    /// <summary>Gets or sets the back-off before a retry in seconds (multiplied by the attempt number).</summary>
    public int RetryBackoffSeconds { get; set; } = 5;

    /// <summary>
    /// Gets or sets the confidence below which Precise mode asks the precise model for a second opinion.
    /// Default 0.45: sonnet reports 0.40–0.60 for most SD rips, 0.6 escalated ~85 %.
    /// </summary>
    public double PreciseConfidenceThreshold { get; set; } = PreciseModePolicy.DefaultConfidenceThreshold;
}

/// <summary>Quota Guard settings.</summary>
public sealed class QuotaGuardSettings
{
    /// <summary>Gets or sets the 5-hour ceiling in percent.</summary>
    public double FiveHourCeilingPercent { get; set; } = 70;

    /// <summary>Gets or sets the weekly ceiling in percent.</summary>
    public double WeeklyCeilingPercent { get; set; } = 80;

    /// <summary>Gets or sets the delay after a reset before work resumes, in minutes.</summary>
    /// <remarks>The weekly analyzer allowance stored by earlier versions (<c>weeklyAnalyzerAllowancePercent</c>) is ignored when read.</remarks>
    public double ResumeDelayMinutes { get; set; } = 2;

    /// <summary>Converts the settings into the domain policy.</summary>
    /// <returns>The policy.</returns>
    public QuotaGuardPolicy ToPolicy() => QuotaGuardPolicy.Create(
        FiveHourCeilingPercent / 100.0,
        WeeklyCeilingPercent / 100.0,
        TimeSpan.FromMinutes(ResumeDelayMinutes));
}

/// <summary>Scoring settings.</summary>
public sealed class ScoringSettings
{
    /// <summary>Gets or sets the confidence from which CAM/TS verdicts cap the score and flag suspects.</summary>
    public double CamConfidenceThreshold { get; set; } = ScoringPolicy.DefaultCamConfidenceThreshold;

    /// <summary>Gets or sets the tier lower bounds in tenths: Bad, Poor, Standard, Good, Excellent.</summary>
    public int[] TierBoundsTenths { get; set; } = [20, 40, 55, 70, 85];

    /// <summary>Converts the settings into the domain policy.</summary>
    /// <returns>The policy.</returns>
    public ScoringPolicy ToPolicy()
    {
        var bounds = TierBoundsTenths is { Length: 5 } b ? b : [20, 40, 55, 70, 85];
        return ScoringPolicy.Create(TierBands.Create(bounds[0], bounds[1], bounds[2], bounds[3], bounds[4]), CamConfidenceThreshold);
    }
}

/// <summary>Loads and saves the user settings.</summary>
public interface ISettingsStore
{
    /// <summary>Gets the current settings.</summary>
    AppSettings Current { get; }

    /// <summary>Raised after the settings were saved.</summary>
    event EventHandler<AppSettings>? Changed;

    /// <summary>Persists new settings.</summary>
    /// <param name="settings">The settings to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}
