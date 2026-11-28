using System.Globalization;

namespace Kinorascope.Domain.Transcoding;

/// <summary>What a queue entry's source is: a film or episode, or a GoPro clip with its own settings and analysis.</summary>
public enum EncodeSourceKind
{
    /// <summary>A film, an episode or any other video.</summary>
    Film = 0,

    /// <summary>A GoPro clip (recognised by its telemetry track).</summary>
    GoPro = 1,
}

/// <summary>Where the recording date of a GoPro clip comes from.</summary>
public enum ShootDateSource
{
    /// <summary>The GPS time in the telemetry.</summary>
    Gps = 0,

    /// <summary>The camera's clock.</summary>
    Camera = 1,

    /// <summary>The date at the start of the clip's folder name (the day only).</summary>
    Folder = 2,
}

/// <summary>The camera that recorded a GoPro clip, from the settings it wrote into the file (no serial numbers).</summary>
/// <param name="Model">Model, e.g. <c>HERO11 Black</c>.</param>
/// <param name="Firmware">Firmware, e.g. <c>H22.01.02.32.00</c>.</param>
/// <param name="Lens">Lens (digital lens), e.g. <c>Linear</c>.</param>
/// <param name="HyperSmooth">Whether HyperSmooth stabilisation was on.</param>
/// <param name="Protune">Whether Protune was on.</param>
/// <param name="Color">Protune colour, e.g. <c>NATURAL</c>.</param>
/// <param name="Sharpness">Protune sharpness, e.g. <c>HIGH</c>.</param>
/// <param name="WhiteBalance">Protune white balance, e.g. <c>AUTO</c>.</param>
/// <param name="BitRate">Bit rate setting, e.g. <c>STANDARD</c>.</param>
public sealed record GoProCamera(
    string? Model,
    string? Firmware,
    string? Lens = null,
    bool? HyperSmooth = null,
    bool? Protune = null,
    string? Color = null,
    string? Sharpness = null,
    string? WhiteBalance = null,
    string? BitRate = null);

/// <summary>What a GoPro clip carries besides its picture and sound (probed with the source).</summary>
/// <param name="TelemetryIndex">Absolute index of the telemetry track (GPMF, <c>gpmd</c>).</param>
/// <param name="TimecodeIndex">Absolute index of the timecode track (<c>tmcd</c>), if any.</param>
/// <param name="CameraTimeUtc">The camera clock's time of the recording (the file's creation time), if written.</param>
/// <param name="Timecode">The start timecode, e.g. <c>22:07:01:17</c>.</param>
/// <param name="GpsTimeUtc">The start of the recording by the GPS time in the telemetry, when the receiver had the time.</param>
/// <param name="TimeZoneMinutes">The camera's time zone in minutes east of UTC, if written.</param>
/// <param name="Camera">The camera and its settings, if written.</param>
/// <param name="HiLights">The HiLight marks set while recording (FFmpeg reads them as chapters; mkvmerge does not), if any.</param>
public sealed record GoProRecording(
    int TelemetryIndex,
    int? TimecodeIndex,
    DateTime? CameraTimeUtc,
    string? Timecode = null,
    DateTime? GpsTimeUtc = null,
    int? TimeZoneMinutes = null,
    GoProCamera? Camera = null,
    IReadOnlyList<TimeSpan>? HiLights = null);

/// <summary>The recording date written into a GoPro encode.</summary>
/// <param name="MomentUtc">The moment (UTC), or <see langword="null"/> when only the day is known.</param>
/// <param name="Day">The day (in the camera's time zone when known).</param>
/// <param name="Source">Where it comes from.</param>
public sealed record ShootDate(DateTime? MomentUtc, DateOnly Day, ShootDateSource Source)
{
    /// <summary>Gets the value of the Matroska tag <c>DATE_RECORDED</c> (UTC, or the day alone).</summary>
    public string TagValue => MomentUtc is { } moment
        ? moment.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        : Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Gets the date of the file (mkvmerge <c>--date</c>): the moment, or noon UTC of the day (that day in every nearby time zone).</summary>
    public DateTime FileDateUtc => MomentUtc ?? Day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
}

/// <summary>
/// What a GoPro encode keeps from its source: the telemetry and timecode as an attachment, the date and the camera as tags, the
/// HiLight marks as chapters.
/// </summary>
/// <param name="TelemetryIndex">Absolute index of the telemetry track.</param>
/// <param name="TimecodeIndex">Absolute index of the timecode track, if any.</param>
/// <param name="Date">The recording date, if any.</param>
/// <param name="Tags">The global tags (name, value) in order.</param>
/// <param name="HiLights">The HiLight marks (chapter starts), if any.</param>
public sealed record GoProOutput(int TelemetryIndex, int? TimecodeIndex, ShootDate? Date, IReadOnlyList<KeyValuePair<string, string>> Tags, IReadOnlyList<TimeSpan>? HiLights = null)
{
    /// <summary>Gets a value indicating whether the encode gets the HiLight marks as chapters.</summary>
    public bool HasHiLights => HiLights is { Count: > 0 };
}

/// <summary>
/// The rules of GoPro clips: separate from the films — their own settings, CRF ranges and analysis (a short
/// clip is measured whole), their own learning; the encode keeps the telemetry, the recording date and the camera. Pure.
/// </summary>
public static class GoProPolicy
{
    /// <summary>The days after the date in the folder name that still belong to the trip.</summary>
    public const int TripDays = 30;

    /// <summary>The name of the telemetry attachment in the encode.</summary>
    public const string TelemetryAttachmentName = "GoPro telemetry.mov";

    /// <summary>The description of the telemetry attachment.</summary>
    public const string TelemetryAttachmentDescription = "GoPro telemetry (GPMF) and timecode of the original";

    /// <summary>The longest clip <i>Analyse &amp; suggest</i> measures whole (one sample = the clip —: half the clips are under 25 s).</summary>
    public static readonly TimeSpan WholeClipLength = TimeSpan.FromSeconds(60);

    /// <summary>The GPS receiver's own start time: a camera without the satellites' time reports this day (measured on HERO11 Black).</summary>
    private static readonly DateTime ReceiverStartUtc = new(2021, 3, 8, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Gets the x265 range of GoPro clips (sharp, clean 4K: VMAF 95 at CRF ≈ 28 on a walk, ≈ 41 in a forest).</summary>
    public static CrfRange X265Range { get; } = new(18, 45, 3, CrfSearchPolicy.DefaultGrowthPerStep)
    {
        Curve = new CurveAim(CurveSlope * QualityPolicy.Av1StepsPerX265Step, Math.Round(CurveMaximumStep / QualityPolicy.Av1StepsPerX265Step), CurveNear),
    };

    /// <summary>Gets the SVT-AV1 range of GoPro clips (≈ 52 on a walk, beyond 58 in a forest, ≈ 35 at night or in a dim church — up to the encoder's 63).</summary>
    public static CrfRange Av1Range { get; } = new(20, TranscodeSettings.MaximumAv1Quality, 5, 1.06) { Curve = new CurveAim(CurveSlope, CurveMaximumStep, CurveNear) };

    /// <summary>
    /// The slope of <c>ln(100 − VMAF)</c> per AV1 CRF step the search jumps by from a first probe far from the target (night and water clips measured
    /// VMAF 66–87 at the trip's CRF 62; the search crept down by at most 5 and stopped after six probes; replayed on two trips 0.065–0.155
    /// cost the same, 0.08 the least).
    /// </summary>
    private const double CurveSlope = 0.08;

    /// <summary>The longest AV1 step of the search (night clips needed CRF 34–37 from a start of 62).</summary>
    private const double CurveMaximumStep = 15;

    /// <summary>How far from the target (VMAF) a probe still takes the short step from the trip's answer.</summary>
    private const double CurveNear = 3;

    /// <summary>Returns an encoder's CRF range for GoPro clips.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The range.</returns>
    public static CrfRange RangeFor(VideoEncoder encoder) => encoder == VideoEncoder.SvtAv1 ? Av1Range : X265Range;

    /// <summary>
    /// The first step of a search that starts at the trip's answer (from a start near the answer the films' AV1 step of 5 fell to VMAF 73–85 on
    /// six of nineteen clips; later steps aim by the measured VMAFs as before).
    /// </summary>
    public const double FirstStepFromTrip = 2;

    /// <summary>
    /// Returns whether <i>Analyse &amp; suggest</i> measures a clip whole (one sample from the start to the end — not in parts at once: on two
    /// clips three parts at once were only 6–11 % faster, the AV1 encoder of a 4K clip keeps the processor busy alone): a clip
    /// up to <see cref="WholeClipLength"/>, or one no longer than its samples would be together (the thorough six samples of 20 s
    /// overlapped on clips of 64 and 87 s — 120 s measured per CRF, about twice the clip).
    /// </summary>
    /// <param name="duration">The clip's length.</param>
    /// <param name="sampled">The samples' length together (count × length), or zero.</param>
    /// <returns><see langword="true"/> to measure the clip whole.</returns>
    public static bool MeasuresWhole(TimeSpan duration, TimeSpan sampled = default) =>
        duration > TimeSpan.Zero && (duration <= WholeClipLength || duration <= sampled);

    /// <summary>
    /// Returns where the search of a clip starts: the median of the answers that reached the target (the last answer
    /// alone followed a waterfall that did not pay off: the next clip started at AV1 42 and measured three files bigger than the original),
    /// in the encoder of the newest answer.
    /// </summary>
    /// <param name="answers">The answers that reached the target, newest first (the same trip's, otherwise every clip's).</param>
    /// <returns>The start, or <see langword="null"/> without an answer.</returns>
    public static SuggestPoint? TripStart(IReadOnlyList<SuggestPoint> answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        if (answers.Count == 0)
        {
            return null;
        }

        var encoder = answers[0].Encoder;
        var crfs = answers.Select(answer => answer.Encoder == encoder ? answer.Crf : QualityPolicy.Convert(answer.Crf, answer.Encoder, encoder)).Order().ToList();
        var middle = crfs.Count / 2;
        var median = crfs.Count % 2 == 1 ? crfs[middle] : (crfs[middle - 1] + crfs[middle]) / 2;
        return new SuggestPoint(encoder, Math.Round(median, MidpointRounding.AwayFromZero));
    }

    /// <summary>Returns whether a GPS time is the receiver's own start time (no time from the satellites yet).</summary>
    /// <param name="gpsUtc">The GPS time.</param>
    /// <returns><see langword="true"/> when it cannot be the real time.</returns>
    public static bool IsReceiverStart(DateTime gpsUtc) => gpsUtc < ReceiverStartUtc;

    /// <summary>Returns the date at the start of the clip's folder name (<c>2026-03-13 Lake trip</c> → 13 March 2026).</summary>
    /// <param name="sourcePath">The clip's path.</param>
    /// <returns>The day, or <see langword="null"/>.</returns>
    public static DateOnly? FolderDate(string sourcePath)
    {
        var folder = Path.GetFileName(Path.GetDirectoryName(sourcePath) ?? string.Empty);
        return folder.Length >= 10 &&
               DateOnly.TryParseExact(folder[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;
    }

    /// <summary>
    /// Returns the recording date: the GPS time when the
    /// receiver had it, otherwise the camera's clock when it falls in the trip (from the folder's date to <see cref="TripDays"/> days
    /// later), otherwise the folder's day alone; without a folder date the GPS time, then the camera's clock as it is.
    /// </summary>
    /// <param name="recording">The recording.</param>
    /// <param name="sourcePath">The clip's path (its folder's name).</param>
    /// <returns>The date, or <see langword="null"/> when nothing tells it.</returns>
    public static ShootDate? ShootDate(GoProRecording recording, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var trip = FolderDate(sourcePath);
        if (recording.GpsTimeUtc is { } gps && !IsReceiverStart(gps) && InTrip(gps))
        {
            return new ShootDate(gps, LocalDay(gps), ShootDateSource.Gps);
        }

        if (recording.CameraTimeUtc is { } camera && InTrip(camera))
        {
            return new ShootDate(camera, LocalDay(camera), ShootDateSource.Camera);
        }

        return trip is { } day ? new ShootDate(null, day, ShootDateSource.Folder) : null;

        DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(recording.TimeZoneMinutes is { } zone ? utc.AddMinutes(zone) : utc);

        bool InTrip(DateTime utc) => trip is not { } first || (LocalDay(utc) >= first && LocalDay(utc) <= first.AddDays(TripDays));
    }

    /// <summary>Returns what the encode of a GoPro clip keeps: the tracks of the attachment, the date and the global tags.</summary>
    /// <param name="recording">The recording.</param>
    /// <param name="sourcePath">The clip's path.</param>
    /// <returns>The output.</returns>
    public static GoProOutput Output(GoProRecording recording, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var date = ShootDate(recording, sourcePath);
        return new GoProOutput(recording.TelemetryIndex, recording.TimecodeIndex, date, Tags(recording, date), recording.HiLights);
    }

    /// <summary>Returns the global tags of a GoPro encode: the recording date and where it comes from, the camera, its settings, the timecode.</summary>
    /// <param name="recording">The recording.</param>
    /// <param name="date">The recording date, if any.</param>
    /// <returns>The tags (name, value).</returns>
    public static IReadOnlyList<KeyValuePair<string, string>> Tags(GoProRecording recording, ShootDate? date)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var tags = new List<KeyValuePair<string, string>>();
        if (date is not null)
        {
            tags.Add(new("DATE_RECORDED", date.TagValue));
            tags.Add(new("DATE_RECORDED_FROM", date.Source switch
            {
                ShootDateSource.Gps => "GPS",
                ShootDateSource.Camera => "camera clock",
                _ => "folder name (the camera clock did not match)",
            }));
        }

        if (recording.Camera is { } camera)
        {
            if (camera.Model is { Length: > 0 } model)
            {
                tags.Add(new("CAMERA", model.StartsWith("GoPro", StringComparison.OrdinalIgnoreCase) ? model : "GoPro " + model));
            }

            if (camera.Firmware is { Length: > 0 } firmware)
            {
                tags.Add(new("CAMERA_FIRMWARE", firmware));
            }

            if (Settings(camera) is { Length: > 0 } settings)
            {
                tags.Add(new("CAMERA_SETTINGS", settings));
            }
        }

        if (recording.Timecode is { Length: > 0 } timecode)
        {
            tags.Add(new("TIMECODE", timecode));
        }

        return tags;
    }

    /// <summary>Returns the camera's settings in words, e.g. <c>lens Linear · HyperSmooth on · Protune on (colour Natural, …) · bit rate Standard</c>.</summary>
    /// <param name="camera">The camera.</param>
    /// <returns>The text (empty when nothing is known).</returns>
    public static string Settings(GoProCamera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var parts = new List<string>();
        if (camera.Lens is { Length: > 0 } lens)
        {
            parts.Add("lens " + lens);
        }

        if (camera.HyperSmooth is { } hyperSmooth)
        {
            parts.Add(hyperSmooth ? "HyperSmooth on" : "HyperSmooth off");
        }

        if (camera.Protune is { } protune)
        {
            var details = new[] { ("colour", camera.Color), ("sharpness", camera.Sharpness), ("white balance", camera.WhiteBalance) }
                .Where(detail => !string.IsNullOrWhiteSpace(detail.Item2))
                .Select(detail => $"{detail.Item1} {Word(detail.Item2!)}")
                .ToList();
            parts.Add(protune ? "Protune on" + (details.Count > 0 ? $" ({string.Join(", ", details)})" : string.Empty) : "Protune off");
        }

        if (camera.BitRate is { Length: > 0 } bitRate)
        {
            parts.Add("bit rate " + Word(bitRate));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Returns the name of a GoPro digital lens from its letter in the file.</summary>
    /// <param name="letter">The letter (<c>W</c>, <c>L</c>, <c>S</c>, <c>H</c>, <c>X</c>, <c>N</c>).</param>
    /// <returns>The name, or the letter itself when unknown.</returns>
    public static string LensName(string letter) => letter.Trim().ToUpperInvariant() switch
    {
        "W" => "Wide",
        "L" => "Linear",
        "S" => "SuperView",
        "H" => "HyperView",
        "X" => "Max SuperView",
        "N" => "Narrow",
        var other => other,
    };

    /// <summary>Returns a camera value in sentence case (<c>NATURAL</c> → <c>Natural</c>).</summary>
    private static string Word(string value)
    {
        var text = value.Trim();
        return text.Length <= 1 ? text : char.ToUpperInvariant(text[0]) + text[1..].ToLowerInvariant();
    }
}
