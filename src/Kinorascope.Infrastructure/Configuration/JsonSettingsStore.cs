using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.FileSystem;

namespace Kinorascope.Infrastructure.Configuration;

/// <summary>Stores <see cref="AppSettings"/> as <c>&lt;DataFolder&gt;\settings.json</c>. Missing values fall back to defaults.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly GuardedFileSystem _fileSystem;
    private readonly ILogger<JsonSettingsStore> _logger;

    /// <summary>Initializes a new instance of the <see cref="JsonSettingsStore"/> class and loads the file.</summary>
    /// <param name="layout">Data folder layout.</param>
    /// <param name="fileSystem">Guarded file system.</param>
    /// <param name="logger">Logger.</param>
    public JsonSettingsStore(DataFolderLayout layout, GuardedFileSystem fileSystem, ILogger<JsonSettingsStore> logger)
    {
        ArgumentNullException.ThrowIfNull(layout);
        _path = layout.SettingsPath;
        _fileSystem = fileSystem;
        _logger = logger;
        Current = Load();
    }

    /// <inheritdoc />
    public event EventHandler<AppSettings>? Changed;

    /// <inheritdoc />
    public AppSettings Current { get; private set; }

    /// <inheritdoc />
    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Validate(settings);
        await _fileSystem.WriteAllTextAtomicAsync(_path, JsonSerializer.Serialize(settings, JsonOptions), cancellationToken).ConfigureAwait(false);
        Current = settings;
        _logger.LogInformation("Settings saved to {Path}", _path);
        Changed?.Invoke(this, settings);
    }

    /// <summary>Validates settings by converting them into the domain policies (which enforce their own invariants).</summary>
    /// <param name="settings">The settings.</param>
    public static void Validate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _ = settings.Capture.ToPlacementPolicy();
        _ = settings.QuotaGuard.ToPolicy();
        _ = settings.Scoring.ToPolicy();
        if (settings.Claude.Workers is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Claude workers must be between 1 and 4.");
        }

        if (settings.Claude.PreciseConfidenceThreshold is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "The Precise mode confidence threshold must be between 0 and 1.");
        }

        // Phase 7.2: every remaining numeric and enumerated setting is checked on save and on load.
        Require(settings.General.LogLevel is "Trace" or "Debug" or "Info" or "Warn" or "Error" or "Fatal", "The log level must be Trace, Debug, Info, Warn, Error or Fatal.");
        Require(Enum.IsDefined(settings.General.Theme), "The theme must be Light, Dark or System.");
        var media = settings.MediaTools;
        Require(media.ProbeTimeoutSeconds is >= 5 and <= 600, "The probe timeout must be between 5 and 600 seconds.");
        Require(media.CaptureTimeoutSeconds is >= 10 and <= 900, "The capture timeout must be between 10 and 900 seconds.");
        Require(media.ReadConcurrencyPerDisk is >= 1 and <= 8, "The read concurrency per disk must be between 1 and 8.");
        var capture = settings.Capture;
        Require(capture.MaxRetries is >= 0 and <= 10, "Capture retries must be between 0 and 10.");
        Require(capture.RetryOffsetSeconds is >= 1 and <= 120, "The capture retry offset must be between 1 and 120 seconds.");
        Require(capture.ThumbnailWidth is >= 64 and <= 1024, "The thumbnail width must be between 64 and 1024 pixels.");
        Require(capture.AiMaxImageEdge is >= 256 and <= 2576, "The AI image edge must be between 256 and 2576 pixels.");
        Require(capture.NativeCropSize is >= 256 and <= 2048, "The native crop size must be between 256 and 2048 pixels.");
        Require(capture.NativeCropCount is >= CropPlacementPolicy.MinimumCropCount and <= CropPlacementPolicy.MaximumCropCount,
            "The number of native crops must be between 1 and 5.");
        var claude = settings.Claude;
        Require(IsModelAlias(claude.DefaultModel) && IsModelAlias(claude.PreciseModel), "Models must be sonnet, opus or haiku.");
        Require(claude.Effort is "low" or "medium" or "high", "The effort must be low, medium or high.");
        Require(claude.ImageTransport is "Base64StreamJson" or "FilePathReadTool", "The image transport must be Base64StreamJson or FilePathReadTool.");
        Require(claude.TimeoutSeconds is >= 30 and <= 1800, "The Claude timeout must be between 30 and 1800 seconds.");
        Require(claude.RetryCount is >= 0 and <= 5, "Claude retries must be between 0 and 5.");
        Require(claude.RetryBackoffSeconds is >= 0 and <= 300, "The Claude retry back-off must be between 0 and 300 seconds.");
        settings.Metadata ??= new MetadataSettings();
        Require(System.Text.RegularExpressions.Regex.IsMatch(settings.Metadata.Language ?? string.Empty, "^[a-z]{2}(-[A-Z]{2})?$"),
            "The language of names must be a code like en-US or sr-RS.");
        settings.AnthropicApi ??= new AnthropicApiSettings();
        var api = settings.AnthropicApi;
        Require(api.DailyLimitUsd is >= 0 and <= 10_000 && api.MonthlyLimitUsd is >= 0 and <= 100_000,
            "The Anthropic API's limits must be between $0 and $10,000 a day and $100,000 a month.");
        Require(api.DailyLimitTokens is >= 0 and <= 10_000_000_000 && api.MonthlyLimitTokens is >= 0 and <= 100_000_000_000,
            "The Anthropic API's token limits must not be negative.");
        settings.Encode ??= new EncodeSettings();
        var encode = settings.Encode;
        Require(encode.Folder is null || Path.IsPathFullyQualified(encode.Folder), "The encode folder must be an absolute path.");
        Require(encode.TimeBudget is >= 0.25 and <= 20, "The time budget must be between 0.25 and 20 times the film length.");
        Require(encode.LeaveCoresFree is >= 0 and <= 16, "Cores left free must be between 0 and 16.");
        Require(encode.PartsAtOnce is >= 0 and <= PartPolicy.MostPartsAtOnceSetting,
            $"Parts at once must be between 0 (the app decides) and {PartPolicy.MostPartsAtOnceSetting}.");
        Require(encode.RequiredSavingPercent is >= 0 and <= 90, "The required saving must be between 0 and 90 %.");
        Require(encode.WeakestSampleMargin is >= 0 and <= 10, "The weakest sample may be 0 to 10 below the VMAF target.");
        Require(encode.BalancePerDoubling is >= 0 and <= 10, "The VMAF per doubling of the file must be between 0 (no balancing) and 10.");
        Require(encode.BalanceCeilingAbove is >= 0 and <= 5, "Balancing may go 0 to 5 above the VMAF target.");
        Require(encode.WindowStartHour is null or (>= 0 and <= 23) && encode.WindowEndHour is null or (>= 0 and <= 23), "Hours must be between 0 and 23.");
        encode.ExcludedAudioLanguages ??= [];
        encode.ExcludedSubtitleLanguages ??= [];
        encode.DefaultAudioLanguages ??= [];
        encode.DefaultSubtitleLanguages ??= [];
        Require(encode.ExcludedAudioLanguages.Concat(encode.ExcludedSubtitleLanguages).Concat(encode.DefaultAudioLanguages).Concat(encode.DefaultSubtitleLanguages).All(code => System.Text.RegularExpressions.Regex.IsMatch(code ?? string.Empty, "^[a-z]{2,3}$")),
            "Languages must be two- or three-letter codes such as eng or srp.");
    }

    private static bool IsModelAlias(string? alias) => alias is "sonnet" or "opus" or "haiku";

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new ArgumentException(message);
        }
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), JsonOptions);
                if (loaded is not null)
                {
                    Validate(loaded);
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or Domain.Common.DomainException or IOException)
        {
            _logger.LogError(ex, "Settings file {Path} is invalid; defaults are used", _path);
        }

        return new AppSettings();
    }
}
