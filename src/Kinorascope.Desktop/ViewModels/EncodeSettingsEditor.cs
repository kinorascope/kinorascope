using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// A language tick: every language found in the file, all ticked by default. It shows its tracks (the ticks above and the tracks
/// below must agree): ticked = all its tracks go into the encode, empty = none, filled = some. A click ticks or
/// unticks all its tracks.
/// </summary>
public sealed partial class LanguageTick : ObservableObject
{
    private readonly Action<LanguageTick> _clicked;
    private bool _showing;

    /// <summary>Initializes a new instance of the <see cref="LanguageTick"/> class.</summary>
    /// <param name="kind">Audio or subtitles.</param>
    /// <param name="code">Language key.</param>
    /// <param name="count">Number of tracks with that language.</param>
    /// <param name="isExcluded">Whether the language is unticked (its tracks are left out unless ticked one by one).</param>
    /// <param name="clicked">Called when the user clicks the tick.</param>
    public LanguageTick(TrackKind kind, string code, int count, bool isExcluded, Action<LanguageTick> clicked)
    {
        Kind = kind;
        Code = code;
        Count = count;
        IsExcluded = isExcluded;
        Show(!isExcluded);
        _clicked = clicked;
    }

    /// <summary>Gets whether the tick is for audio or subtitle tracks.</summary>
    public TrackKind Kind { get; }

    /// <summary>Gets the language key.</summary>
    public string Code { get; }

    /// <summary>Gets or sets a value indicating whether the language is unticked (stored as an excluded language).</summary>
    public bool IsExcluded { get; set; }

    /// <summary>Gets the number of tracks.</summary>
    public int Count { get; }

    /// <summary>Gets the label (e.g. <c>eng (2)</c>, <c>unknown</c>).</summary>
    public string Label => (Code == LanguageCodes.Unknown ? Strings.Encode_LanguageUnknown : Code) + (Count > 1 ? $" ({Count})" : string.Empty);

    /// <summary>Gets or sets whether its tracks go into the output: all (<see langword="true"/>), none, or some (<see langword="null"/>).</summary>
    [ObservableProperty]
    public partial bool? IsIncluded { get; set; }

    /// <summary>Shows the state of the language's tracks without counting it as a click.</summary>
    /// <param name="state">All, none or some.</param>
    public void Show(bool? state)
    {
        _showing = true;
        IsIncluded = state;
        _showing = false;
    }

    partial void OnIsIncludedChanged(bool? value)
    {
        if (!_showing)
        {
            _clicked?.Invoke(this);
        }
    }
}

/// <summary>
/// One audio or subtitle track as planned, with the user's tick: unticked = left out of the
/// encode, ticked = kept (copied or converted as the rules say) even when its language is unticked.
/// </summary>
public sealed partial class TrackTick : ObservableObject
{
    private readonly Action<TrackTick> _changed;
    private bool _showing;

    /// <summary>Initializes a new instance of the <see cref="TrackTick"/> class.</summary>
    /// <param name="index">The track's stream index in the source.</param>
    /// <param name="kind">Audio or subtitles.</param>
    /// <param name="language">The track's language key.</param>
    /// <param name="text">The description, e.g. <c>🔊 #1 eng TrueHD 7.1 → AC-3 5.1 640k</c>.</param>
    /// <param name="isKept">Whether the track goes into the output.</param>
    /// <param name="changed">Called when the user changes the tick.</param>
    public TrackTick(int index, TrackKind kind, string language, string text, bool isKept, Action<TrackTick> changed)
    {
        Index = index;
        Kind = kind;
        Language = language;
        Text = text;
        IsKept = isKept;
        _changed = changed;
    }

    /// <summary>Gets the track's stream index in the source.</summary>
    public int Index { get; }

    /// <summary>Gets whether the track is audio or subtitles.</summary>
    public TrackKind Kind { get; }

    /// <summary>Gets the track's language key.</summary>
    public string Language { get; }

    /// <summary>Gets the description.</summary>
    public string Text { get; }

    /// <summary>Gets or sets a value indicating whether the track goes into the output.</summary>
    [ObservableProperty]
    public partial bool IsKept { get; set; }

    /// <summary>Shows the tick a language click gave the track (the preview that follows confirms it).</summary>
    /// <param name="kept">Whether the track goes into the output.</param>
    public void Show(bool kept)
    {
        _showing = true;
        IsKept = kept;
        _showing = false;
    }

    partial void OnIsKeptChanged(bool value)
    {
        if (!_showing)
        {
            _changed?.Invoke(this);
        }
    }
}

/// <summary>One choice of a film's default audio or subtitle track: <em>Automatic</em> (the rule), none (subtitles) or one kept track.</summary>
/// <param name="Track">The track's stream index, <see cref="TranscodeSettings.NoTrack"/> for none, or <see langword="null"/> for automatic.</param>
/// <param name="Label">What the list shows.</param>
public sealed record DefaultTrackOption(int? Track, string Label);

/// <summary>
/// Settings of one waiting entry: simple choices map onto the values of the advanced view; every change
/// rebuilds the preview (plan, exact command, estimate) after a short pause. Ticked tracks and languages are stored on the entry at once;
/// <em>Save</em> stores the other settings (<see cref="HasUnsavedChanges"/> until then) — for this film only (the defaults of films added
/// later are in Settings → Encode).
/// </summary>
public sealed partial class EncodeSettingsEditor : ObservableObject, IDisposable
{
    private readonly EncodeEntryRow _row;
    private readonly UseCaseRunner _runner;
    private readonly TranscodeSuggestRunner _suggestions;
    private readonly ISettingsStore _settings;
    private readonly ToastService _toasts;
    private readonly Func<Task> _reload;
    private readonly Func<Task<bool>> _confirmAnalysis;
    private readonly Func<TranscodeEntryId, Task<bool?>> _keepMeasured;
    private readonly System.Windows.Threading.DispatcherTimer _debounce;
    private readonly Dictionary<int, TrackAction> _trackChoices = [];
    private TranscodeSource? _source;

    // The plan of the last preview: the tracks ticked now, which the analysis's measured video is added to.
    private TranscodePlan? _plan;
    private bool _loading = true;

    // The film's own default tracks (null = automatic; for subtitles NoTrack = none), and whether the lists are being filled.
    private int? _defaultAudioTrack;
    private int? _defaultSubtitleTrack;
    private bool _showingDefaults;

    // The film's settings as last loaded or saved — what "unsaved changes" compares with (null until the first preview read the source).
    private TranscodeSettings? _baseline;

    // Ticked tracks and languages are saved at once: a tick waiting for its save, and the save running.
    private bool _tracksPending;
    private Task? _tracksSaving;

    // Whether the user changed the speed, the goal or the encoder since the settings were loaded: only then does "Fit in the time budget"
    // replace the preset with the budget's (SpeedChoice.PreviewPreset) — reopening an entry and applying it keeps its preset.
    private bool _speedChanged;

    /// <summary>Initializes a new instance of the <see cref="EncodeSettingsEditor"/> class.</summary>
    /// <param name="row">The entry.</param>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="suggestions">The analysis line of <em>Analyse &amp; suggest</em>.</param>
    /// <param name="settings">Settings.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="reload">Reloads the queue after Apply.</param>
    /// <param name="confirmAnalysis">Asks how an analysis shares the processor with a running encode; <see langword="false"/> = cancelled.</param>
    /// <param name="keepMeasured">
    /// Decides whether stopping an entry's analysis keeps what it measured — asking the user when the film has an earlier analysis;
    /// <see langword="null"/> = go on measuring.
    /// </param>
    public EncodeSettingsEditor(
        EncodeEntryRow row,
        UseCaseRunner runner,
        TranscodeSuggestRunner suggestions,
        ISettingsStore settings,
        ToastService toasts,
        Func<Task> reload,
        Func<Task<bool>> confirmAnalysis,
        Func<TranscodeEntryId, Task<bool?>> keepMeasured)
    {
        ArgumentNullException.ThrowIfNull(row);
        _row = row;
        _runner = runner;
        _suggestions = suggestions;
        _settings = settings;
        _toasts = toasts;
        _reload = reload;
        _confirmAnalysis = confirmAnalysis;
        _keepMeasured = keepMeasured;
        _debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await PreviewAsync().ConfigureAwait(true);
        };
        Load(row.Entry.Settings);
        ShowStoredSuggestion();
    }

    /// <summary>Gets the title.</summary>
    public string Title => _row.Title;

    /// <summary>Gets the goals offered (quality target comes with <em>Analyse &amp; suggest</em>).</summary>
    public IReadOnlyList<TranscodeGoal> Goals { get; } = [TranscodeGoal.BestQuality, TranscodeGoal.Balanced, TranscodeGoal.Smaller, TranscodeGoal.TargetSize, TranscodeGoal.QualityTarget];

    /// <summary>Gets the speed choices.</summary>
    public IReadOnlyList<EncodeSpeed> Speeds { get; } = Enum.GetValues<EncodeSpeed>();

    /// <summary>Gets the encoders.</summary>
    public IReadOnlyList<VideoEncoder> Encoders { get; } = Enum.GetValues<VideoEncoder>();

    /// <summary>Gets the presets.</summary>
    public IReadOnlyList<X265Preset> Presets { get; } = Enum.GetValues<X265Preset>();

    /// <summary>Gets the audio handlings.</summary>
    public IReadOnlyList<AudioHandling> AudioHandlings { get; } = Enum.GetValues<AudioHandling>();

    /// <summary>Gets the audio codecs.</summary>
    public IReadOnlyList<AudioCodec> AudioCodecs { get; } = Enum.GetValues<AudioCodec>();

    /// <summary>Gets the HDR handlings.</summary>
    public IReadOnlyList<DynamicHdrHandling> HdrHandlings { get; } = Enum.GetValues<DynamicHdrHandling>();

    /// <summary>Gets the tunes ("" = none).</summary>
    public IReadOnlyList<string> Tunes { get; } = [string.Empty, "grain", "animation"];

    /// <summary>Gets the audio language ticks.</summary>
    public ObservableCollection<LanguageTick> AudioLanguages { get; } = [];

    /// <summary>Gets or sets the choices of the default audio track: automatic and every kept audio track.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<DefaultTrackOption> DefaultAudioOptions { get; set; } = [];

    /// <summary>Gets or sets the chosen default audio track.</summary>
    [ObservableProperty]
    public partial DefaultTrackOption? SelectedDefaultAudio { get; set; }

    /// <summary>Gets or sets the choices of the default subtitle track: automatic, none and every kept subtitle track.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<DefaultTrackOption> DefaultSubtitleOptions { get; set; } = [];

    /// <summary>Gets or sets the chosen default subtitle track.</summary>
    [ObservableProperty]
    public partial DefaultTrackOption? SelectedDefaultSubtitle { get; set; }

    /// <summary>Gets or sets a value indicating whether a subtitle track is kept (only then is a default subtitle chosen).</summary>
    [ObservableProperty]
    public partial bool HasSubtitleTracks { get; set; }

    /// <summary>Gets the subtitle language ticks.</summary>
    public ObservableCollection<LanguageTick> SubtitleLanguages { get; } = [];

    /// <summary>Gets the planned tracks with the user's ticks.</summary>
    public ObservableCollection<TrackTick> Tracks { get; } = [];

    /// <summary>Gets or sets the goal.</summary>
    [ObservableProperty]
    public partial TranscodeGoal Goal { get; set; }

    /// <summary>Gets or sets the target size in GB (target-size goal).</summary>
    [ObservableProperty]
    public partial double TargetSizeGb { get; set; } = 2.3;

    /// <summary>Gets or sets the speed.</summary>
    [ObservableProperty]
    public partial EncodeSpeed Speed { get; set; }

    /// <summary>Gets or sets the encoder.</summary>
    [ObservableProperty]
    public partial VideoEncoder Encoder { get; set; }

    /// <summary>Gets or sets a value indicating whether the video is copied unchanged (a GoPro clip whose re-encode does not pay off).</summary>
    [ObservableProperty]
    public partial bool CopyVideo { get; set; }

    /// <summary>Gets a value indicating whether the entry is a GoPro clip (only its video can be copied unchanged).</summary>
    public bool IsGoPro => _row.Entry.Kind == EncodeSourceKind.GoPro;

    /// <summary>Gets a value indicating whether the video settings apply (not while the video is copied).</summary>
    public bool CanEditVideo => !CopyVideo;

    /// <summary>Gets or sets the CRF / ICQ value.</summary>
    [ObservableProperty]
    public partial double Quality { get; set; }

    /// <summary>Gets the highest quality value of the encoder (51, or 63 for AV1).</summary>
    public double QualityMaximum => TranscodeSettings.MaximumQualityFor(Encoder);

    /// <summary>Gets a value indicating whether the encoder is x265 (tune and x265 parameters apply).</summary>
    public bool IsX265 => Encoder == VideoEncoder.X265;

    /// <summary>Gets a value indicating whether the encoder is AV1.</summary>
    public bool IsAv1 => Encoder == VideoEncoder.SvtAv1;

    /// <summary>Gets the SVT-AV1 preset of the chosen speed, or an empty text.</summary>
    public string PresetHint => Encoder == VideoEncoder.SvtAv1 ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_PresetAv1, QualityPolicy.SvtAv1Preset(Preset)) : string.Empty;

    /// <summary>Gets or sets the preset.</summary>
    [ObservableProperty]
    public partial X265Preset Preset { get; set; }

    /// <summary>Gets or sets the tune ("" = none).</summary>
    [ObservableProperty]
    public partial string Tune { get; set; } = string.Empty;

    /// <summary>Gets or sets the extra x265 parameters.</summary>
    [ObservableProperty]
    public partial string ExtraParams { get; set; } = string.Empty;

    /// <summary>Gets or sets the VBV maximum rate (kbit/s), empty for none.</summary>
    [ObservableProperty]
    public partial string VbvMaxrate { get; set; } = string.Empty;

    /// <summary>Gets or sets the VBV buffer (kbit), empty for none.</summary>
    [ObservableProperty]
    public partial string VbvBufsize { get; set; } = string.Empty;

    /// <summary>Gets or sets the audio handling.</summary>
    [ObservableProperty]
    public partial AudioHandling Audio { get; set; }

    /// <summary>Gets or sets the codec of converted audio.</summary>
    [ObservableProperty]
    public partial AudioCodec AudioCodec { get; set; }

    /// <summary>Gets or sets the HDR10+ / Dolby Vision handling.</summary>
    [ObservableProperty]
    public partial DynamicHdrHandling DynamicHdr { get; set; }

    /// <summary>Gets or sets a value indicating whether VMAF is measured after the encode.</summary>
    [ObservableProperty]
    public partial bool VerifyWithVmaf { get; set; }

    /// <summary>Gets or sets a value indicating whether the advanced settings are shown.</summary>
    [ObservableProperty]
    public partial bool ShowAdvanced { get; set; }

    /// <summary>Gets or sets the source description.</summary>
    [ObservableProperty]
    public partial string SourceText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the source has HDR10+ / Dolby Vision (the HDR choice is shown).</summary>
    [ObservableProperty]
    public partial bool HasDynamicHdr { get; set; }

    /// <summary>Gets or sets the estimate line.</summary>
    [ObservableProperty]
    public partial string EstimateText { get; set; } = string.Empty;

    /// <summary>Gets or sets the estimate's file in parts: the video, the sound and subtitle tracks that stay, the tracks left out.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<FilePartRow> EstimateParts { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether the estimate exceeds the time budget.</summary>
    [ObservableProperty]
    public partial bool IsOverBudget { get; set; }

    /// <summary>Gets or sets the command lines.</summary>
    [ObservableProperty]
    public partial string CommandText { get; set; } = string.Empty;

    /// <summary>Gets or sets the planning notes (HDR fallback, lost Atmos, kept audio track).</summary>
    [ObservableProperty]
    public partial string NotesText { get; set; } = string.Empty;

    /// <summary>Gets or sets the error of the current settings, if any.</summary>
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    /// <summary>Gets or sets the output path.</summary>
    [ObservableProperty]
    public partial string OutputText { get; set; } = string.Empty;

    /// <summary>Gets or sets whether the encode runs in parts (resumable) or in one piece, and why.</summary>
    [ObservableProperty]
    public partial string PartsText { get; set; } = string.Empty;

    /// <summary>Gets or sets the expected video quality (VMAF measured for these settings, read as a visible difference).</summary>
    [ObservableProperty]
    public partial string QualityVideoText { get; set; } = string.Empty;

    /// <summary>Gets or sets every kept audio track: the original, the new file and what changes.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AudioComparisonRow> AudioComparisons { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the editor holds changes not saved for this film (<em>Save for this film</em> keeps them;
    /// switching to another film or starting the queue asks first).
    /// </summary>
    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; set; }

    /// <summary>Gets or sets the note shown when every audio track was unticked and one stays anyway, or an empty text.</summary>
    [ObservableProperty]
    public partial string KeptAudioText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the preview is being built.</summary>
    [ObservableProperty]
    public partial bool IsWorking { get; set; }

    /// <summary>Builds the first preview (probes the source).</summary>
    /// <returns>A task.</returns>
    public async Task InitializeAsync()
    {
        _loading = false;
        await PreviewAsync().ConfigureAwait(true);
        MarkSaved();
    }

    /// <summary>Saves the editor's settings for this film (what <em>Save for this film</em> does) — asked before switching films.</summary>
    /// <returns><see langword="true"/> when saved.</returns>
    public Task<bool> SaveChangesAsync() => SaveAsync("editor — Apply");

    /// <summary>Builds the settings from the editor values.</summary>
    /// <returns>The settings.</returns>
    public TranscodeSettings Build()
    {
        var rateControl = Goal == TranscodeGoal.TargetSize && Encoder != VideoEncoder.QuickSync
            ? RateControlMode.TargetSize
            : VbvMaxrate.Length > 0 && VbvBufsize.Length > 0 && Encoder != VideoEncoder.QuickSync ? RateControlMode.CappedCrf : RateControlMode.Crf;
        var (surround, stereo) = TranscodeSettings.DefaultAudioBitrates(AudioCodec);
        return _row.Entry.Settings with
        {
            Goal = Goal,
            Encoder = Encoder,
            RateControl = rateControl,
            Quality = Quality,
            TargetSizeBytes = Goal == TranscodeGoal.TargetSize ? (long)(TargetSizeGb * 1e9) : null,
            VbvMaxrateKbps = ParseInt(VbvMaxrate),
            VbvBufsizeKbps = ParseInt(VbvBufsize),
            Preset = Preset,
            Tune = Tune.Length == 0 ? null : Tune,
            ExtraX265Params = ExtraParams.Trim().Length == 0 ? null : ExtraParams.Trim(),
            Audio = Audio,
            AudioCodec = AudioCodec,
            SurroundKbps = surround,
            StereoKbps = stereo,
            ExcludedAudioLanguages = Excluded(AudioLanguages, _row.Entry.Settings.ExcludedAudioLanguages),
            ExcludedSubtitleLanguages = Excluded(SubtitleLanguages, _row.Entry.Settings.ExcludedSubtitleLanguages),
            TrackChoices = [.. _trackChoices.OrderBy(pair => pair.Key).Select(pair => new TrackChoice(pair.Key, pair.Value))],
            DefaultAudioTrack = _defaultAudioTrack,
            DefaultSubtitleTrack = _defaultSubtitleTrack,
            DynamicHdr = DynamicHdr,
            VerifyWithVmaf = VerifyWithVmaf,
            CopyVideo = CopyVideo && IsGoPro,
            FitTimeBudget = Speed == EncodeSpeed.FitBudget,
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The analysis of this entry goes on in the analysis line; only the test segment belongs to the editor.
        _debounce.Stop();
        _segmentCancellation?.Cancel();
    }

    [RelayCommand]
    private Task ApplyAsync() => SaveAsync("editor — Apply");

    /// <summary>Stores the editor's settings on the entry (the handler logs who saved and what changed).</summary>
    /// <param name="origin">Which button saved, for the log.</param>
    /// <param name="chosen">The measured point of the analysis the user chose, if any.</param>
    /// <returns><see langword="true"/> when saved.</returns>
    private async Task<bool> SaveAsync(string origin, SuggestPoint? chosen = null)
    {
        var settings = Build();
        var result = await _runner.RunAsync<UpdateTranscodeEntryHandler, Result>(handler =>
                handler.HandleAsync(new UpdateTranscodeEntryCommand(_row.Id, settings, origin, chosen), CancellationToken.None))
            .ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorText = result.Error!.Message;
            UpdateUnsaved();
            return false;
        }

        _toasts.Show(ToastKind.Success, Strings.Encode_Applied, _row.Title);
        await _reload().ConfigureAwait(true);
        MarkSaved();
        return true;
    }

    /// <summary>What the editor shows now is what the film has stored (after the first preview and after every save).</summary>
    private void MarkSaved()
    {
        _baseline = Build();
        HasUnsavedChanges = false;
    }

    /// <summary>
    /// Compares the editor's values with the film's stored settings as they were last loaded or saved — without the tracks and languages,
    /// which are saved at once as they are ticked.
    /// </summary>
    private void UpdateUnsaved() =>
        HasUnsavedChanges = _baseline is { } saved && !(Build() with
        {
            TrackChoices = saved.TrackChoices,
            ExcludedAudioLanguages = saved.ExcludedAudioLanguages,
            ExcludedSubtitleLanguages = saved.ExcludedSubtitleLanguages,
            DefaultAudioTrack = saved.DefaultAudioTrack,
            DefaultSubtitleTrack = saved.DefaultSubtitleTrack,
        }).SameAs(saved);

    /// <summary>
    /// A track or a language was ticked: the film's tracks and languages are saved at once — only they, the other settings stay as stored
    /// until <em>Save</em>. One save after the other; a tick during a save is saved right after it, so the last
    /// ticks are always the ones stored.
    /// </summary>
    private void SaveTracks()
    {
        _tracksPending = true;
        _tracksSaving ??= SaveTracksAsync();
    }

    private async Task SaveTracksAsync()
    {
        try
        {
            while (_tracksPending)
            {
                _tracksPending = false;
                var current = Build();
                var tracks = _row.Entry.Settings with
                {
                    TrackChoices = current.TrackChoices,
                    ExcludedAudioLanguages = current.ExcludedAudioLanguages,
                    ExcludedSubtitleLanguages = current.ExcludedSubtitleLanguages,
                    DefaultAudioTrack = current.DefaultAudioTrack,
                    DefaultSubtitleTrack = current.DefaultSubtitleTrack,
                };
                var result = await _runner.RunAsync<UpdateTranscodeEntryHandler, Result>(handler =>
                        handler.HandleAsync(new UpdateTranscodeEntryCommand(_row.Id, tracks, "editor — tracks ticked", null), CancellationToken.None))
                    .ConfigureAwait(true);
                if (result.IsFailure)
                {
                    ErrorText = result.Error!.Message;
                    return;
                }

                // The tracks are saved; other changes still waiting for Save stay marked.
                if (_baseline is { } saved)
                {
                    _baseline = saved with
                    {
                        TrackChoices = tracks.TrackChoices,
                        ExcludedAudioLanguages = tracks.ExcludedAudioLanguages,
                        ExcludedSubtitleLanguages = tracks.ExcludedSubtitleLanguages,
                        DefaultAudioTrack = tracks.DefaultAudioTrack,
                        DefaultSubtitleTrack = tracks.DefaultSubtitleTrack,
                    };
                }

                await _reload().ConfigureAwait(true);
                UpdateUnsaved();
            }
        }
        finally
        {
            _tracksSaving = null;
        }
    }

    [RelayCommand]
    private void CopyCommand() => DialogService.CopyToClipboard(CommandText);

    partial void OnGoalChanged(TranscodeGoal value) => SimpleChanged(speedChanged: false);

    partial void OnTargetSizeGbChanged(double value) => Changed();

    partial void OnSpeedChanged(EncodeSpeed value) => SimpleChanged(speedChanged: true);

    partial void OnEncoderChanged(VideoEncoder oldValue, VideoEncoder newValue)
    {
        OnPropertyChanged(nameof(QualityMaximum));
        OnPropertyChanged(nameof(IsX265));
        OnPropertyChanged(nameof(IsAv1));
        OnPropertyChanged(nameof(PresetHint));

        // A quality of its own (not from a goal) keeps its meaning on the other encoder's scale (x265 21 ≈ AV1 18).
        if (!_loading && Goal is TranscodeGoal.QualityTarget or TranscodeGoal.TargetSize)
        {
            Quality = Math.Clamp(QualityPolicy.Convert(Quality, oldValue, newValue), 1, TranscodeSettings.MaximumQualityFor(newValue));
        }

        SimpleChanged(speedChanged: false);
    }

    partial void OnQualityChanged(double value) => Changed();

    partial void OnPresetChanged(X265Preset value)
    {
        OnPropertyChanged(nameof(PresetHint));

        // A preset chosen by hand (the advanced settings): the speed shows it and no longer follows the time budget — the budget gave a
        // preset set by hand back on the next preview before. Shown without counting as a speed change (that would reset the quality).
        if (!_loading && SpeedChoice.ForPreset(value) is var speed && speed != Speed)
        {
            _loading = true;
            Speed = speed;
            _loading = false;
        }

        Changed();
    }

    partial void OnTuneChanged(string value) => Changed();

    partial void OnExtraParamsChanged(string value) => Changed();

    partial void OnVbvMaxrateChanged(string value) => Changed();

    partial void OnVbvBufsizeChanged(string value) => Changed();

    partial void OnAudioChanged(AudioHandling value) => Changed();

    partial void OnAudioCodecChanged(AudioCodec value) => Changed();

    partial void OnDynamicHdrChanged(DynamicHdrHandling value) => Changed();

    partial void OnVerifyWithVmafChanged(bool value) => Changed();

    partial void OnCopyVideoChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditVideo));
        Changed();
    }

    private static double GoalQuality(TranscodeGoal goal, ResolutionClass resolution) => QualityPolicy.CrfFor(goal, resolution);

    /// <summary>
    /// The excluded languages of the editor: the entry's own list until the source is read — the first preview comes before the language
    /// ticks exist, and building them from no ticks showed every language ticked again on reopening and stored that on the next save
    /// (it happened on two films) — then the ticks over the stored list (<see cref="LanguageCodes.Excluded"/>).
    /// </summary>
    private IReadOnlyList<string> Excluded(IEnumerable<LanguageTick> ticks, IReadOnlyList<string> stored) =>
        _source is null ? stored : LanguageCodes.Excluded(stored, [.. ticks.Select(tick => (tick.Code, tick.IsExcluded))]);

    private static int? ParseInt(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) && value > 0 ? value : null;

    private void Load(TranscodeSettings settings)
    {
        _loading = true;
        Goal = settings.RateControl == RateControlMode.TargetSize ? TranscodeGoal.TargetSize : settings.Goal;
        TargetSizeGb = settings.TargetSizeBytes is { } bytes ? Math.Round(bytes / 1e9, 2) : 2.3;
        Encoder = settings.Encoder;
        Quality = settings.Quality;
        Preset = settings.Preset;
        Speed = SpeedChoice.Of(settings);
        _speedChanged = false;
        Tune = settings.Tune ?? string.Empty;
        ExtraParams = settings.ExtraX265Params ?? string.Empty;
        VbvMaxrate = settings.VbvMaxrateKbps?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        VbvBufsize = settings.VbvBufsizeKbps?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        Audio = settings.Audio;
        AudioCodec = settings.AudioCodec;
        DynamicHdr = settings.DynamicHdr;
        VerifyWithVmaf = settings.VerifyWithVmaf;
        CopyVideo = settings.CopyVideo;
        _trackChoices.Clear();
        foreach (var choice in settings.TrackChoices)
        {
            _trackChoices[choice.Index] = choice.Action;
        }

        _defaultAudioTrack = settings.DefaultAudioTrack;
        _defaultSubtitleTrack = settings.DefaultSubtitleTrack;
    }

    partial void OnSelectedDefaultAudioChanged(DefaultTrackOption? value) => DefaultChosen(value, TrackKind.Audio);

    partial void OnSelectedDefaultSubtitleChanged(DefaultTrackOption? value) => DefaultChosen(value, TrackKind.Subtitle);

    /// <summary>The user chose a default track: stored at once, like the ticks.</summary>
    private void DefaultChosen(DefaultTrackOption? value, TrackKind kind)
    {
        if (_showingDefaults || _loading || value is null)
        {
            return;
        }

        if (kind == TrackKind.Audio)
        {
            _defaultAudioTrack = value.Track;
        }
        else
        {
            _defaultSubtitleTrack = value.Track;
        }

        Changed();
        SaveTracks();
    }

    /// <summary>
    /// Fills the default-track lists from the plan: <em>Automatic</em> names the track the rule gives (the film's choice left out), then the
    /// kept tracks; a chosen track that is no longer kept shows <em>Automatic</em> (the plan ignores it until it is ticked again).
    /// </summary>
    private void ShowDefaults(IReadOnlyList<TrackPlan> plans, TranscodeSettings settings)
    {
        _showingDefaults = true;
        try
        {
            var audio = Options(plans, TrackKind.Audio, settings);
            DefaultAudioOptions = audio;
            SelectedDefaultAudio = audio.FirstOrDefault(option => option.Track is not null && option.Track == _defaultAudioTrack) ?? audio.FirstOrDefault();
            var subtitles = Options(plans, TrackKind.Subtitle, settings);
            DefaultSubtitleOptions = subtitles;
            SelectedDefaultSubtitle = subtitles.FirstOrDefault(option => option.Track is not null && option.Track == _defaultSubtitleTrack) ?? subtitles.FirstOrDefault();
            HasSubtitleTracks = plans.Any(plan => plan.Track.Kind == TrackKind.Subtitle && plan.Action != TrackAction.Drop);
        }
        finally
        {
            _showingDefaults = false;
        }
    }

    private static List<DefaultTrackOption> Options(IReadOnlyList<TrackPlan> plans, TrackKind kind, TranscodeSettings settings)
    {
        var kept = plans.Where(plan => plan.Track.Kind == kind && plan.Action != TrackAction.Drop).Select(plan => plan.Track).ToList();
        if (kept.Count == 0)
        {
            return [];
        }

        var automatic = TrackPlanPolicy.DefaultTrack(plans, kind, settings, ignoreChoice: true) is { } index && kept.FirstOrDefault(track => track.Index == index) is { } track
            ? ShortName(track)
            : Strings.Encode_DefaultNone;
        var options = new List<DefaultTrackOption> { new(null, string.Format(CultureInfo.CurrentCulture, Strings.Encode_DefaultAutomatic, automatic)) };
        if (kind == TrackKind.Subtitle)
        {
            options.Add(new(TranscodeSettings.NoTrack, Strings.Encode_DefaultNone));
        }

        options.AddRange(kept.Select(track => new DefaultTrackOption(track.Index, ShortName(track))));
        return options;
    }

    /// <summary>A track's short name: <c>#2 eng TrueHD 7.1 "Commentary"</c>.</summary>
    private static string ShortName(SourceTrack track) =>
        $"#{track.Index} {track.LanguageKey} {CodecNames.Source(track.Codec, track.Profile)}" +
        (track.Kind == TrackKind.Audio ? $" {Layout(track.Channels)}" : string.Empty) +
        (track.IsForced ? $" ({Strings.Encode_TrackForced})" : string.Empty) +
        (track.Title is { } title ? $" \"{title}\"" : string.Empty);

    /// <summary>The user ticked or unticked one track: that track's choice wins over its language tick, which shows it at once.</summary>
    /// <param name="tick">The track.</param>
    private void TrackTicked(TrackTick tick)
    {
        _trackChoices[tick.Index] = tick.IsKept ? TrackAction.Keep : TrackAction.Drop;
        ShowLanguages();
        Changed();
        SaveTracks();
    }

    /// <summary>
    /// A language was clicked: all its tracks go in (from unticked or some) or out (from ticked) — their own ticks are forgotten. The
    /// tracks show it at once; the preview that follows applies the rules (at least one audio track always stays).
    /// </summary>
    /// <param name="tick">The language.</param>
    private void LanguageClicked(LanguageTick tick)
    {
        var include = tick.IsIncluded == true;
        tick.IsExcluded = !include;
        foreach (var track in _source?.Tracks.Where(track => track.Kind == tick.Kind && track.LanguageKey == tick.Code) ?? [])
        {
            _trackChoices.Remove(track.Index);
        }

        foreach (var track in Tracks.Where(track => track.Kind == tick.Kind && track.Language == tick.Code))
        {
            track.Show(include);
        }

        Changed();
        SaveTracks();
    }

    /// <summary>Shows on every language tick whether all, none or some of its tracks go into the encode.</summary>
    private void ShowLanguages()
    {
        foreach (var tick in AudioLanguages.Concat(SubtitleLanguages))
        {
            var tracks = Tracks.Where(track => track.Kind == tick.Kind && track.Language == tick.Code).ToList();
            var kept = tracks.Count(track => track.IsKept);
            tick.Show(tracks.Count == 0 ? !tick.IsExcluded : kept == tracks.Count ? true : kept == 0 ? false : null);
        }
    }

    /// <summary>A simple choice changed: the quality follows the goal, the preset the speed — only when the speed itself was changed.</summary>
    /// <param name="speedChanged">Whether the speed was changed (a goal or encoder change keeps the preset).</param>
    private void SimpleChanged(bool speedChanged)
    {
        if (_loading)
        {
            return;
        }

        _speedChanged = true;
        var resolution = _source?.Resolution ?? ResolutionClass.Fhd1080;
        if (Goal is TranscodeGoal.BestQuality or TranscodeGoal.Balanced or TranscodeGoal.Smaller)
        {
            Quality = QualityPolicy.ForEncoder(GoalQuality(Goal, resolution), Encoder);
        }

        if (speedChanged && SpeedChoice.PresetOf(Speed) is { } preset)
        {
            Preset = preset;
        }

        Changed();
    }

    private void Changed()
    {
        if (_loading)
        {
            return;
        }

        UpdateUnsaved();
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task PreviewAsync()
    {
        IsWorking = true;
        try
        {
            var settings = Build();
            var source = new TranscodeSourceRef(_row.SourcePath, _row.Title, _row.MediaItemId, null);
            var preview = await _runner.RunAsync<PreviewTranscodeHandler, Result<TranscodePreview>>(handler => handler.HandleAsync(new PreviewTranscodeQuery(source, settings, CurrentMeasurement(settings)), CancellationToken.None))
                .ConfigureAwait(true);
            if (preview.IsFailure)
            {
                ErrorText = preview.Error!.Message;
                CommandText = string.Empty;
                EstimateText = string.Empty;
                EstimateParts = [];
                return;
            }

            ErrorText = null;
            var value = preview.Value;
            var first = _source is null;
            _source = value.Source;
            _plan = value.Plan;
            if (first)
            {
                FillSource(value.Source, settings);

                // The stored suggestion was shown before the source was known (its time as a multiple of the film length, its video by the
                // film's length); a running analysis's rows are made again by the next poll.
                if (_suggestion is { } stored && !_inLine)
                {
                    FillSuggestion(stored);
                }
                else if (_inLine)
                {
                    Probes.Clear();
                    RefreshCharts();
                }
            }
            else if (_suggestion is { } shown && !_inLine)
            {
                // The ticked tracks may have changed: the file's size in the suggestion and the chart's limit follow them.
                ShowSuggestionText(shown);
                OnPropertyChanged(nameof(SizeLimitGb));
            }

            // "Fit in the budget": the slowest preset whose measured speed keeps the encode within the budget — once the user changed the
            // speed, goal or encoder, and not for a quality target: its CRF was measured at this preset and holds only there.
            if (SpeedChoice.PreviewPreset(Speed, _speedChanged, Preset, value.Estimate.SuggestedPreset, Encoder, Goal) is var budget && budget != Preset)
            {
                _loading = true;
                Preset = budget;
                _loading = false;
                await PreviewAsync().ConfigureAwait(true);
                return;
            }

            OutputText = value.OutputPath;
            CommandText = string.Join(Environment.NewLine + Environment.NewLine, value.Commands);
            // A lost Dolby Atmos / DTS:X is told in the track's own description (Expected quality), not twice.
            var objectWarnings = value.Plan.Tracks.Tracks.Select(TrackPlanPolicy.ObjectAudioWarning).OfType<string>().ToHashSet(StringComparer.Ordinal);
            NotesText = string.Join(Environment.NewLine, value.Plan.Notes.Where(note => !objectWarnings.Contains(note)));
            var estimate = value.Estimate;
            IsOverBudget = !estimate.FitsBudget;
            var duration = value.Source.Duration;
            // Measured by a test segment of exactly these video settings, or by Analyse & suggest (a probe of them) — the text said "test segment" for both.
            var estimateFormat = !estimate.IsMeasured ? Strings.Encode_Estimate
                : _measuredByTry && _measuredSettings is { } tried && SameVideo(tried, settings) ? Strings.Encode_EstimateMeasured
                : Strings.Encode_EstimateAnalysed;
            EstimateText = string.Format(CultureInfo.CurrentCulture, estimateFormat,
                estimate.ExpectedBytes / 1e9, value.Source.SizeBytes > 0 ? 100.0 * (estimate.ExpectedBytes - value.Source.SizeBytes) / value.Source.SizeBytes : 0,
                Format.Duration(estimate.ExpectedTime), duration.TotalSeconds > 0 ? estimate.ExpectedTime.TotalSeconds / duration.TotalSeconds : 0,
                estimate.ExpectedFps, QualityPolicy.SpeedName(Encoder, estimate.SuggestedPreset));
            var file = FileSizePolicy.Of(value.Plan, estimate.VideoBytes);
            EstimateParts = FilePartRow.Of(file);
            Tracks.Clear();
            foreach (var track in file.Tracks)
            {
                var plan = track.Plan;
                Tracks.Add(new TrackTick(plan.Track.Index, plan.Track.Kind, plan.Track.LanguageKey, Describe(track), plan.Action != TrackAction.Drop, TrackTicked));
            }

            ShowLanguages();
            ShowDefaults(value.Plan.Tracks.Tracks, settings);
            KeptAudioText = value.Plan.Tracks.KeptOneAudio ? Strings.Encode_KeptOneAudio : string.Empty;

            PartsText = PartPolicy.OnePieceReason(value.Plan) is { } reason
                ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_OnePieceNote, reason)
                : Strings.Encode_PartsNote;
            DescribeQuality(settings, value.Plan);
            UpdateSuggestionNote();
        }
        finally
        {
            IsWorking = false;

            // The time budget may have moved the preset during the preview.
            UpdateUnsaved();
        }
    }

    private void FillSource(TranscodeSource source, TranscodeSettings settings)
    {
        SourceText = TranscodePreparation.Summarize(source) + " · " + Format.Duration(source.Duration) +
                     (source.ChapterCount > 0 ? string.Format(CultureInfo.CurrentCulture, " · " + Strings.Encode_Chapters, source.ChapterCount) : string.Empty);
        HasDynamicHdr = source.Video.HdrFormat is HdrFormat.Hdr10Plus or HdrFormat.DolbyVision;
        DurationSeconds = Math.Max(SegmentLength, source.Duration.TotalSeconds);
        SegmentStart = Math.Round(source.Duration.TotalSeconds * 0.3);
        AudioLanguages.Clear();
        foreach (var group in source.Audio.GroupBy(track => track.LanguageKey))
        {
            var language = group.Key;
            AudioLanguages.Add(new LanguageTick(TrackKind.Audio, language, group.Count(), LanguageCodes.Names(settings.ExcludedAudioLanguages, language), LanguageClicked));
        }

        SubtitleLanguages.Clear();
        foreach (var group in source.Subtitles.GroupBy(track => track.LanguageKey))
        {
            var language = group.Key;
            SubtitleLanguages.Add(new LanguageTick(TrackKind.Subtitle, language, group.Count(), LanguageCodes.Names(settings.ExcludedSubtitleLanguages, language), LanguageClicked));
        }
    }

    private static string Layout(int channels) => CodecNames.Layout(channels);

    private void DescribeQuality(TranscodeSettings settings, TranscodePlan plan)
    {
        if (settings.CopyVideo)
        {
            QualityVideoText = Strings.Encode_QualityVideoCopied;
        }
        else if (MeasuredVmaf(settings) is { } measured)
        {
            var difference = Strings.ResourceManager.GetString("VisibleDifference_" + QualityScale.Describe(measured.Vmaf), CultureInfo.CurrentCulture);
            QualityVideoText = string.Format(CultureInfo.CurrentCulture, Strings.Encode_QualityVideo, measured.Vmaf, QualityScale.KeptPercent(measured.Vmaf), difference,
                QualityScale.JndSteps(measured.Vmaf), measured.Source);
        }
        else
        {
            QualityVideoText = Strings.Encode_QualityVideoUnknown;
        }

        AudioComparisons = [.. QualityScale.CompareAudio(plan.Tracks).Select(comparison => new AudioComparisonRow(comparison))];
    }

    /// <summary>
    /// Describes one track with what happens to it and its size in the file: <c>… — copied · 7.00 GB · default</c>,
    /// <c>… → AC-3 5.1 640k · 0.66 GB instead of 6.99 GB</c>, <c>… — left out · 2.39 GB</c>.
    /// </summary>
    private static string Describe(TrackSize size)
    {
        var plan = size.Plan;
        var track = plan.Track;
        var kind = track.Kind == TrackKind.Audio ? "🔊" : "💬";
        var source = $"{kind} #{track.Index} {track.LanguageKey} {CodecNames.Source(track.Codec, track.Profile)}" +
                     (track.Kind == TrackKind.Audio ? $" {Layout(track.Channels)}" : string.Empty) +
                     (track.Bitrate is { } bitrate ? $" {bitrate / 1000}k" : string.Empty) +
                     (track.Title is { } title ? $" \"{title}\"" : string.Empty);
        var marked = plan.IsDefault ? "  ·  " + Strings.Encode_TrackDefault : string.Empty;
        return plan.Action switch
        {
            TrackAction.Convert when plan.Codec is { } codec => $"{source}  →  {CodecNames.Audio(codec)} {Layout(plan.Channels ?? track.Channels)} {plan.Kbps}k  ·  " +
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_TrackSizeConverted, Format.Size(size.Bytes), Format.Size(size.SourceBytes)) + marked,
            TrackAction.Drop => $"{source}  —  {Strings.Encode_TrackDropped}  ·  {Format.Size(size.SourceBytes)}",
            _ => $"{source}  —  {Strings.Encode_TrackCopied}  ·  {Format.Size(size.Bytes)}{marked}",
        };
    }
}
