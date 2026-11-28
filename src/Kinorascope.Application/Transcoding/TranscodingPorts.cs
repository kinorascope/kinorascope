using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>Reads everything the encoder needs from a source file (FFprobe; the file is only read — Rule #1).</summary>
public interface ITranscodeSourceProbe
{
    /// <summary>Probes a source.</summary>
    /// <param name="path">Absolute path.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The source, or why it cannot be read.</returns>
    Task<Result<TranscodeSource>> ProbeAsync(string path, CancellationToken cancellationToken);
}

/// <summary>Live progress of an encode.</summary>
/// <param name="Pass">Current pass (1 or 2; 1 for single-pass encodes).</param>
/// <param name="Passes">Number of passes.</param>
/// <param name="Stage">Short English name of the current step (e.g. "Encoding the video in parts", "Verifying (decode test)").</param>
/// <param name="Frame">Frames encoded in the current pass.</param>
/// <param name="Fps">Current speed in frames per second.</param>
/// <param name="Position">Position reached in the film.</param>
/// <param name="OutputBytes">Bytes written so far.</param>
public sealed record TranscodeProgress(int Pass, int Passes, string Stage, long Frame, double Fps, TimeSpan Position, long OutputBytes)
{
    /// <summary>Gets the current part of an encode in parts (1-based; the first of the parts running at once), or 0 in one piece.</summary>
    public int Part { get; init; }

    /// <summary>Gets the number of parts (0 for an encode in one piece).</summary>
    public int Parts { get; init; }

    /// <summary>
    /// Gets every part of an encode in parts with how far it is (finished, running — several at once — or waiting), in
    /// part order; empty when not encoding in parts. <em>Encode details</em> draws the film's bar by parts and a bar per running part.
    /// </summary>
    public IReadOnlyList<PartProgress> PartStates { get; init; } = [];

    /// <summary>Gets the numbers of the parts being encoded right now, ascending.</summary>
    public IReadOnlyList<int> RunningParts => PartProgress.Running(PartStates);

    /// <summary>Gets the frames of the whole film done so far (finished parts + the running ones), when encoding in parts.</summary>
    public long FramesDone { get; init; }

    /// <summary>Gets the frames of the whole film (estimate), when encoding in parts.</summary>
    public long TotalFrames { get; init; }

    /// <summary>Gets the encoder's current quantizer (x265 QP), when reported.</summary>
    public double? Quantizer { get; init; }

    /// <summary>Gets the average bitrate of the current run so far, when reported.</summary>
    public double? BitrateKbps { get; init; }

    /// <summary>Gets the speed as a multiple of real time, when reported.</summary>
    public double? Speed { get; init; }

    /// <summary>Gets the step of the encode this report belongs to (the checklist of <em>Encode details</em>), or <see langword="null"/> (test segments).</summary>
    public EncodeStep? Step { get; init; }

    /// <summary>
    /// Gets what the report says of <see cref="Step"/>: running (every progress report), kept from an earlier attempt, skipped (with
    /// <see cref="SkipReason"/>) or failed (with <see cref="StepNote"/>).
    /// </summary>
    public EncodeStepState StepState { get; init; } = EncodeStepState.Running;

    /// <summary>Gets why a skipped step is skipped.</summary>
    public EncodeSkipReason SkipReason { get; init; }

    /// <summary>Gets why the step failed, or why the video so far was thrown away before it (the encoder's words).</summary>
    public string? StepNote { get; init; }

    /// <summary>Gets a value indicating whether the video so far was thrown away before this step (the parts discarded — <see cref="StepNote"/> says why).</summary>
    public bool VideoDiscarded { get; init; }
}

/// <summary>Where a part of an encode in parts is.</summary>
public enum PartRunState
{
    /// <summary>Not started yet.</summary>
    Waiting = 0,

    /// <summary>Being encoded now.</summary>
    Running = 1,

    /// <summary>Encoded, counted and kept.</summary>
    Finished = 2,
}

/// <summary>One part of an encode in parts and how far it is.</summary>
/// <param name="Number">Part number (1-based).</param>
/// <param name="Frames">Frames of the part.</param>
/// <param name="FramesDone">Frames encoded so far (all of them when finished, none while waiting).</param>
/// <param name="State">Where the part is.</param>
/// <param name="Fps">Its own speed while running (0 otherwise).</param>
public sealed record PartProgress(int Number, long Frames, long FramesDone, PartRunState State, double Fps)
{
    /// <summary>Gets the part's share done (0–1).</summary>
    public double Share => State == PartRunState.Finished ? 1 : Frames > 0 ? Math.Clamp((double)FramesDone / Frames, 0, 1) : 0;

    /// <summary>Returns the numbers of the running parts, ascending.</summary>
    /// <param name="parts">The parts.</param>
    /// <returns>Part numbers.</returns>
    public static IReadOnlyList<int> Running(IEnumerable<PartProgress>? parts) =>
        parts is null ? [] : [.. parts.Where(part => part.State == PartRunState.Running).Select(part => part.Number).Order()];
}

/// <summary>
/// Resource use of the running tool process (encode monitor) — or of all of them added up when parts of a film run at once
/// (<see cref="ProcessIds"/>; the times, bytes, memory and threads are sums).
/// </summary>
/// <param name="ProcessId">Process id (the first one).</param>
/// <param name="Name">Executable name.</param>
/// <param name="CpuTime">Processor time so far.</param>
/// <param name="WorkingSetBytes">Memory in use.</param>
/// <param name="ReadBytes">Bytes read so far.</param>
/// <param name="WriteBytes">Bytes written so far.</param>
/// <param name="Threads">Thread count.</param>
/// <param name="Priority">Priority class (e.g. <c>BelowNormal</c>).</param>
/// <param name="HighQos">Whether it runs with High QoS (not throttled to efficiency cores).</param>
/// <param name="Processors">Logical processors it may use.</param>
/// <param name="IsSuspended">Whether it is suspended (paused).</param>
/// <param name="SampledUtc">When the sample was taken.</param>
public sealed record EncoderProcessSample(
    int ProcessId,
    string Name,
    TimeSpan CpuTime,
    long WorkingSetBytes,
    long ReadBytes,
    long WriteBytes,
    int Threads,
    string Priority,
    bool HighQos,
    int Processors,
    bool IsSuspended,
    DateTime SampledUtc)
{
    /// <summary>Gets the ids of the processes added up (empty or one id for a single process).</summary>
    public IReadOnlyList<int> ProcessIds { get; init; } = [];

    /// <summary>Gets the number of processes added up.</summary>
    public int Count => Math.Max(1, ProcessIds.Count);

    /// <summary>Returns whether another sample measured the same processes (a rate between the two is meaningful).</summary>
    /// <param name="other">The other sample.</param>
    /// <returns><see langword="true"/> when both cover exactly the same processes.</returns>
    public bool CoversSameProcesses(EncoderProcessSample other)
    {
        ArgumentNullException.ThrowIfNull(other);
        IEnumerable<int> Ids(EncoderProcessSample sample) => sample.ProcessIds.Count > 0 ? sample.ProcessIds : [sample.ProcessId];
        return Ids(this).Order().SequenceEqual(Ids(other).Order());
    }
}

/// <summary>
/// The tool's processor and disk rates between two samples of the same processes: the encode monitor's CPU and disk
/// figures, measured on their own clock once a second.
/// </summary>
/// <param name="CpuPercent">Processor use in percent of the whole processor (every logical processor).</param>
/// <param name="ReadMegabytesPerSecond">Read rate.</param>
/// <param name="WriteMegabytesPerSecond">Write rate.</param>
public sealed record ProcessRates(double CpuPercent, double ReadMegabytesPerSecond, double WriteMegabytesPerSecond)
{
    /// <summary>The shortest time between two samples that gives a rate (the processor time is counted in clock ticks).</summary>
    public static readonly TimeSpan ShortestInterval = TimeSpan.FromSeconds(0.2);

    /// <summary>Returns the rates between two samples.</summary>
    /// <param name="previous">The earlier sample, or <see langword="null"/>.</param>
    /// <param name="sample">The later sample.</param>
    /// <param name="logicalProcessors">The machine's logical processors.</param>
    /// <returns>
    /// The rates, or <see langword="null"/> without an earlier sample, when the samples cover other processes (a part ended,
    /// the next stage started) or lie closer than <see cref="ShortestInterval"/>.
    /// </returns>
    public static ProcessRates? Between(EncoderProcessSample? previous, EncoderProcessSample sample, int logicalProcessors)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (previous is null || !previous.CoversSameProcesses(sample))
        {
            return null;
        }

        var seconds = (sample.SampledUtc - previous.SampledUtc).TotalSeconds;
        if (seconds < ShortestInterval.TotalSeconds)
        {
            return null;
        }

        return new ProcessRates(
            Math.Clamp(100 * (sample.CpuTime - previous.CpuTime).TotalSeconds / (seconds * Math.Max(1, logicalProcessors)), 0, 100),
            Math.Max(0, (sample.ReadBytes - previous.ReadBytes) / 1e6 / seconds),
            Math.Max(0, (sample.WriteBytes - previous.WriteBytes) / 1e6 / seconds));
    }
}

/// <summary>What is kept of an interrupted encode in parts: it continues from here.</summary>
/// <param name="PartsDone">Finished parts.</param>
/// <param name="Parts">All parts.</param>
/// <param name="FramesDone">Frames in the finished parts.</param>
/// <param name="TotalFrames">Frames of the film (estimate).</param>
/// <param name="EncodeTime">Encode time spent on the finished parts.</param>
/// <param name="Bytes">Size of the finished parts.</param>
public sealed record TranscodeResumeState(int PartsDone, int Parts, long FramesDone, long TotalFrames, TimeSpan EncodeTime, long Bytes)
{
    /// <summary>Gets the share of the film already encoded (0–100).</summary>
    public double Percent => TotalFrames > 0 ? Math.Clamp(100.0 * FramesDone / TotalFrames, 0, 100) : 0;
}

/// <summary>Where an encode writes (all inside the encode folder or the data folder — guarded).</summary>
/// <param name="OutputPath">Final output path (encode folder).</param>
/// <param name="PartialPath">Path written while the encode runs.</param>
/// <param name="WorkFolder">Folder for this encode's temporary files (data folder <c>temp</c>).</param>
/// <param name="LogPath">Log file of this encode (data folder).</param>
public sealed record TranscodeTargets(string OutputPath, string PartialPath, string WorkFolder, string LogPath);

/// <summary>Outcome of the encoder run (before the verification).</summary>
/// <param name="Succeeded">Whether the encode finished and the output exists at <see cref="TranscodeTargets.OutputPath"/>.</param>
/// <param name="Error">What went wrong, when it failed.</param>
/// <param name="Command">The command line(s) that ran.</param>
/// <param name="AverageFps">Average video encode speed.</param>
/// <param name="Elapsed">Wall-clock time.</param>
/// <param name="Notes">Notes from the run (e.g. tools that reported a mismatch).</param>
public sealed record TranscodeRunOutcome(bool Succeeded, string? Error, string Command, double AverageFps, TimeSpan Elapsed, IReadOnlyList<string> Notes)
{
    /// <summary>
    /// Gets why the finished output did not pass the encode's own checks (the joined parts differ from the source): the film was finished
    /// from its parts all the same — nothing thrown away — and the runner marks it not verified for the user to keep or encode again.
    /// </summary>
    public IReadOnlyList<string> NotVerified { get; init; } = [];
}

/// <summary>Controls a running encode.</summary>
public interface ITranscodeRun
{
    /// <summary>Gets the task that completes when the run ends (cancellation ends it with a failed outcome).</summary>
    Task<TranscodeRunOutcome> Completion { get; }

    /// <summary>Suspends the encoder process (every one, when parts run at once).</summary>
    void Pause();

    /// <summary>Resumes the encoder process (every one).</summary>
    void Resume();

    /// <summary>Samples the resource use of the tool running now (added up over the parts running at once).</summary>
    /// <returns>The sample, or <see langword="null"/> between steps.</returns>
    EncoderProcessSample? SampleProcess();
}

/// <summary>Runs a full encode (FFmpeg + helper tools). One encode at a time; below-normal priority with High QoS.</summary>
public interface ITranscoder
{
    /// <summary>Returns the command line(s) of a plan for the preview and the history (nothing runs).</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="targets">Where it would write.</param>
    /// <returns>One line per step.</returns>
    IReadOnlyList<string> Describe(TranscodePlan plan, TranscodeTargets targets);

    /// <summary>Starts an encode.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="targets">Where to write.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">
    /// Cancellation token: kills the process tree and removes the unfinished <c>.partial.mkv</c>; the finished parts of an encode in
    /// parts stay in the work folder (the encode continues from them next time) until <see cref="DiscardProgress"/>.
    /// </param>
    /// <returns>The run.</returns>
    ITranscodeRun Start(TranscodePlan plan, TranscodeTargets targets, IProgress<TranscodeProgress> progress, CancellationToken cancellationToken);

    /// <summary>Reads what is kept of an interrupted encode in parts (no process runs).</summary>
    /// <param name="workFolder">The encode's work folder.</param>
    /// <returns>The state, or <see langword="null"/> when nothing is kept.</returns>
    TranscodeResumeState? GetResumeState(string workFolder);

    /// <summary>Removes the kept parts and temporary files of an encode (the app's own files: after a cancel or a removal).</summary>
    /// <param name="workFolder">The encode's work folder.</param>
    void DiscardProgress(string workFolder);

    /// <summary>
    /// Marks a finished output that did not pass the check in its file name. Never overwrites a file; the name of an earlier
    /// attempt stays taken.
    /// </summary>
    /// <param name="outputPath">The finished output.</param>
    /// <returns>The path it has now — the same one when it could not be renamed.</returns>
    string MarkNotVerified(string outputPath);

    /// <summary>
    /// Gives an output the user keeps although it did not pass the check its plain name again. Never overwrites a file: a file of the plain
    /// name already there (a later encode of the film) refuses it.
    /// </summary>
    /// <param name="markedPath">The marked output.</param>
    /// <returns>The plain path, or why it could not be renamed.</returns>
    Result<string> UnmarkNotVerified(string markedPath);
}

/// <summary>Result of the verification after an encode.</summary>
/// <param name="Checks">One line per passed check.</param>
/// <param name="Warnings">One line per failed check.</param>
/// <param name="VmafMean">Mean VMAF over the samples, when measured.</param>
/// <param name="VmafMinimum">Lowest sample VMAF, when measured.</param>
public sealed record TranscodeVerification(IReadOnlyList<string> Checks, IReadOnlyList<string> Warnings, double? VmafMean, double? VmafMinimum)
{
    /// <summary>
    /// Gets why the output must not replace its original (also among <see cref="Warnings"/>): its pictures do not match the
    /// original's, or that could not be checked.
    /// </summary>
    public IReadOnlyList<string> NotVerified { get; init; } = [];
}

/// <summary>Verifies an output against its source: duration, streams, languages, chapters, attachments, frame count, HDR, decode, VMAF.</summary>
public interface ITranscodeVerifier
{
    /// <summary>Verifies an output.</summary>
    /// <param name="plan">The plan the output was made from.</param>
    /// <param name="outputPath">The output.</param>
    /// <param name="workFolder">Folder for temporary files.</param>
    /// <param name="progress">Progress receiver (stage "Verifying").</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verification.</returns>
    Task<TranscodeVerification> VerifyAsync(TranscodePlan plan, string outputPath, string workFolder, IProgress<TranscodeProgress> progress, CancellationToken cancellationToken);
}

/// <summary>A helper tool the encoder can use.</summary>
public enum HelperTool
{
    /// <summary>ffmpeg.exe / ffprobe.exe.</summary>
    Ffmpeg = 0,

    /// <summary>mkvmerge.exe / mkvpropedit.exe (MKVToolNix).</summary>
    MkvToolNix = 1,

    /// <summary>dovi_tool.exe (Dolby Vision RPUs).</summary>
    DoviTool = 2,

    /// <summary>hdr10plus_tool.exe (HDR10+ metadata).</summary>
    Hdr10PlusTool = 3,
}

/// <summary>Where a helper tool was found.</summary>
/// <param name="Tool">The tool.</param>
/// <param name="Path">Path of the main executable, or <see langword="null"/> when missing.</param>
/// <param name="Version">Version reported by the tool, when found.</param>
/// <param name="Source">How it was found ("Settings", "Tools folder", "PATH", "Installed").</param>
public sealed record HelperToolStatus(HelperTool Tool, string? Path, string? Version, string? Source)
{
    /// <summary>Gets a value indicating whether the tool is available.</summary>
    public bool IsAvailable => Path is not null;
}

/// <summary>A downloadable release of a helper tool from its official source.</summary>
/// <param name="Tool">The tool.</param>
/// <param name="Version">Version.</param>
/// <param name="Url">Download URL (HTTPS, official host).</param>
/// <param name="SizeBytes">Download size, when known.</param>
/// <param name="Sha256">Publisher's SHA-256, when published.</param>
/// <param name="Source">Human-readable source (e.g. "github.com/quietvoid/dovi_tool").</param>
public sealed record HelperToolRelease(HelperTool Tool, string Version, Uri Url, long? SizeBytes, string? Sha256, string Source);

/// <summary>What a look-up at a tool's official source found (network, nothing downloaded).</summary>
/// <param name="Tool">The tool.</param>
/// <param name="Release">
/// The release the app offers to download — for FFmpeg the newest release of the major version this version of the app was tested
/// with — or <see langword="null"/> when the source has none the app can take.
/// </param>
/// <param name="NewerUntested">
/// A newer major version this version of the app was not tested with (FFmpeg), downloaded only when the user asks for it; otherwise
/// <see langword="null"/>.
/// </param>
/// <param name="ManualDownloadPage">
/// The publisher's download page to open when the app cannot download the tool itself (MKVToolNix without its zip or its checksum);
/// otherwise <see langword="null"/>.
/// </param>
public sealed record HelperToolLookup(HelperTool Tool, HelperToolRelease? Release, HelperToolRelease? NewerUntested = null, Uri? ManualDownloadPage = null);

/// <summary>Finds, checks and — on the user's click only — downloads the helper tools.</summary>
public interface IHelperToolCatalog
{
    /// <summary>Finds every tool (no network).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Status per tool.</returns>
    Task<IReadOnlyList<HelperToolStatus>> FindAllAsync(CancellationToken cancellationToken);

    /// <summary>What the found tools and the FFmpeg build can do for HDR10+ / Dolby Vision.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The capabilities.</returns>
    Task<HdrCapabilities> GetHdrCapabilitiesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Looks up what to download at the official source (network, nothing downloaded): the release to offer (for FFmpeg the newest of
    /// the tested major version), a newer untested major version, or the publisher's download page when the app cannot download it.
    /// </summary>
    /// <param name="tool">The tool.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was found, or why the source could not be read.</returns>
    Task<Result<HelperToolLookup>> LookUpAsync(HelperTool tool, CancellationToken cancellationToken);

    /// <summary>Downloads a release, checks its checksum and unpacks it into the app's tools folder.</summary>
    /// <param name="release">The release (from <see cref="LookUpAsync"/>).</param>
    /// <param name="progress">Downloaded bytes.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The installed tool, or why it failed.</returns>
    Task<Result<HelperToolStatus>> InstallAsync(HelperToolRelease release, IProgress<long>? progress, CancellationToken cancellationToken);
}

/// <summary>Stores queue entries and the encode history.</summary>
public interface ITranscodeEntryRepository
{
    /// <summary>Loads an entry.</summary>
    /// <param name="id">The entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    Task<TranscodeEntry?> GetAsync(TranscodeEntryId id, CancellationToken cancellationToken);

    /// <summary>Loads the waiting, running and paused entries in queue order.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries.</returns>
    Task<IReadOnlyList<TranscodeEntry>> GetOpenAsync(CancellationToken cancellationToken);

    /// <summary>Loads finished entries, newest first.</summary>
    /// <param name="mediaItemId">Only this item's history, or <see langword="null"/> for all.</param>
    /// <param name="limit">Maximum number of entries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries.</returns>
    Task<IReadOnlyList<TranscodeEntry>> GetFinishedAsync(MediaItemId? mediaItemId, int limit, CancellationToken cancellationToken);

    /// <summary>Returns the highest queue position in use (0 when empty).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The position.</returns>
    Task<int> GetLastPositionAsync(CancellationToken cancellationToken);

    /// <summary>Adds an entry.</summary>
    /// <param name="entry">The entry.</param>
    void Add(TranscodeEntry entry);

    /// <summary>Removes a waiting entry (the user's action; finished entries stay in the history).</summary>
    /// <param name="entry">The entry.</param>
    void Remove(TranscodeEntry entry);
}

/// <summary>A test segment request: a range of the source and where its files go.</summary>
/// <param name="Start">Start in the source.</param>
/// <param name="Length">Length (5–60 s).</param>
/// <param name="WorkFolder">Folder of this entry's segment files (data folder <c>temp</c>).</param>
public sealed record SegmentRequest(TimeSpan Start, TimeSpan Length, string WorkFolder);

/// <summary>One test encode of a segment ("try") with its measurements.</summary>
/// <param name="Number">Try number (1, 2, …).</param>
/// <param name="Settings">The settings of the try.</param>
/// <param name="Start">Segment start (the copy-cut starts at the keyframe at or before it).</param>
/// <param name="Length">Length of what was encoded (frames ÷ frame rate; the copy-cut may start before the chosen time).</param>
/// <param name="ReferenceBytes">Size of the copy-cut original segment.</param>
/// <param name="EncodedBytes">Size of the encoded segment.</param>
/// <param name="EncodeTime">Encode time (all passes).</param>
/// <param name="Fps">Encode speed.</param>
/// <param name="FrameCount">Frames in the segment.</param>
/// <param name="VmafMean">Mean VMAF (approximate on tonemapped frames for HDR), when measured.</param>
/// <param name="VmafLow">1 % low VMAF.</param>
/// <param name="FrameVmaf">VMAF per frame (for the graph and the worst frames).</param>
/// <param name="ReferencePath">The copy-cut original segment.</param>
/// <param name="EncodedPath">The encoded segment.</param>
/// <param name="IsHdr">Whether the frames are HDR (shown tonemapped).</param>
public sealed record SegmentTry(
    int Number,
    TranscodeSettings Settings,
    TimeSpan Start,
    TimeSpan Length,
    long ReferenceBytes,
    long EncodedBytes,
    TimeSpan EncodeTime,
    double Fps,
    int FrameCount,
    double? VmafMean,
    double? VmafLow,
    IReadOnlyList<double> FrameVmaf,
    string ReferencePath,
    string EncodedPath,
    bool IsHdr)
{
    /// <summary>Gets the bytes of the film's whole video (<see cref="FileSizePolicy.SourceVideoBytes"/>), or 0 when unknown.</summary>
    public long FilmVideoBytes { get; init; }

    /// <summary>Gets the film's length, or zero when unknown.</summary>
    public TimeSpan FilmLength { get; init; }

    /// <summary>
    /// Gets the measurement used for the estimate of the whole film: the share of the original's bytes the encode keeps in the segment, times
    /// the film's video (<see cref="FileSizePolicy.FilmBytesPerSecond"/>) — a segment in a busy scene no longer makes the whole film too big.
    /// </summary>
    public SegmentMeasurement Measurement =>
        new(Fps, FileSizePolicy.FilmBytesPerSecond(EncodedBytes, Length.TotalSeconds, ReferenceBytes, FilmVideoBytes, FilmLength), Settings.Preset);

    /// <summary>
    /// Gets the share of the processors (0–1) the encode and the VMAF measurement kept busy while they ran, or <see langword="null"/>
    /// when it is unknown — <i>Analyse &amp; suggest</i> decides by it how many samples run at once.
    /// </summary>
    public double? ProcessorShare { get; init; }
}

/// <summary>A measured sample of <i>Analyse &amp; suggest</i>, kept so that a stopped analysis continues where it stopped.</summary>
/// <param name="Key">What was measured (<see cref="ISegmentEncoder.SampleKey"/>).</param>
/// <param name="Vmaf">Mean VMAF, when measured.</param>
/// <param name="EncodedBytes">Size of the encoded sample.</param>
/// <param name="Seconds">Length of what was encoded.</param>
/// <param name="Frames">Frames encoded.</param>
/// <param name="EncodeSeconds">Encode time as if the sample had run alone (<see cref="PartPolicy.AloneSeconds"/>).</param>
/// <param name="MeasuredUtc">When it was measured.</param>
public sealed record MeasuredSample(string Key, double? Vmaf, long EncodedBytes, double Seconds, long Frames, double EncodeSeconds, DateTime MeasuredUtc);

/// <summary>
/// The samples <i>Analyse &amp; suggest</i> measured for a film: a stopped or interrupted analysis
/// continues with the first sample not measured yet. They live in the film's segment folder (data folder <c>temp</c>) and go with it.
/// </summary>
public interface ISuggestSampleStore
{
    /// <summary>Reads the measured samples of a folder.</summary>
    /// <param name="folder">The film's analysis folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The samples by key (empty when there are none or the file cannot be read).</returns>
    Task<IReadOnlyDictionary<string, MeasuredSample>> LoadAsync(string folder, CancellationToken cancellationToken);

    /// <summary>Writes the measured samples of a folder (replaces the file at once).</summary>
    /// <param name="folder">The film's analysis folder.</param>
    /// <param name="samples">All samples to keep.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task SaveAsync(string folder, IReadOnlyCollection<MeasuredSample> samples, CancellationToken cancellationToken);
}

/// <summary>The same frame of the original and the encoded segment (PNG files, tonemapped for HDR).</summary>
/// <param name="ReferenceImage">Original frame.</param>
/// <param name="EncodedImage">Encoded frame.</param>
/// <param name="DifferenceImage">Amplified difference (×4 luma), when requested.</param>
public sealed record CompareFrames(string ReferenceImage, string EncodedImage, string? DifferenceImage);

/// <summary>
/// A finished encode opened for comparison with its original: both whole files, the same frame taken from each by its
/// number. Both files are only read.
/// </summary>
/// <param name="Title">Film title.</param>
/// <param name="ReferencePath">The original.</param>
/// <param name="EncodedPath">The encode.</param>
/// <param name="ReferenceTiming">Exact timing of the original's video, when known (frame-exact seek).</param>
/// <param name="EncodedTiming">Exact timing of the encode's video, when known.</param>
/// <param name="FrameRate">Frame rate (for the time shown).</param>
/// <param name="FrameCount">Frames of the film.</param>
/// <param name="ReferenceIsHdr">Whether the original is HDR (its frames are tonemapped for display).</param>
/// <param name="EncodedIsHdr">Whether the encode is HDR.</param>
/// <param name="WorkFolder">Folder for the extracted frames (data folder <c>temp</c>).</param>
public sealed record FilmCompare(
    string Title,
    string ReferencePath,
    string EncodedPath,
    VideoTiming? ReferenceTiming,
    VideoTiming? EncodedTiming,
    double FrameRate,
    long FrameCount,
    bool ReferenceIsHdr,
    bool EncodedIsHdr,
    string WorkFolder)
{
    /// <summary>Gets a value indicating whether a frame of either file is tonemapped for display.</summary>
    public bool IsHdr => ReferenceIsHdr || EncodedIsHdr;

    /// <summary>Gets a value indicating whether frames are paired exactly (both files have a constant, known frame rate).</summary>
    public bool IsFrameExact => ReferenceTiming is { IsConstant: true, RateNumerator: > 0 } && EncodedTiming is { IsConstant: true, RateNumerator: > 0 };

    /// <summary>Returns the time of a frame from the start of the film.</summary>
    /// <param name="frame">0-based frame number.</param>
    /// <returns>The time.</returns>
    public TimeSpan TimeOf(long frame) =>
        TimeSpan.FromSeconds(ReferenceTiming is { RateNumerator: > 0 } timing ? timing.SecondsOf(frame) : frame / (FrameRate > 0 ? FrameRate : 24));
}

/// <summary>Encodes test segments and extracts frames for the compare view.</summary>
public interface ISegmentEncoder
{
    /// <summary>Cuts the segment (copy), encodes it with the plan's video settings and measures it.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="request">The segment.</param>
    /// <param name="number">Try number.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The try, or why it failed.</returns>
    Task<Result<SegmentTry>> EncodeAsync(TranscodePlan plan, SegmentRequest request, int number, IProgress<TranscodeProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the bytes of the original's video in a segment — the same copy-cut <see cref="EncodeAsync"/> encodes (cut when it is not
    /// there yet). <i>Analyse &amp; suggest</i> projects the film's size from the share of them each probe keeps.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="request">The segment.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The bytes, or why the segment could not be cut.</returns>
    Task<Result<long>> ReferenceBytesAsync(TranscodePlan plan, SegmentRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Returns what a segment encode measures as a short key: the same key means the same piece of the same source encoded with the
    /// same command and measured the same way (a measured sample is used again — <see cref="ISuggestSampleStore"/>).
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="request">The segment.</param>
    /// <returns>The key.</returns>
    string SampleKey(TranscodePlan plan, SegmentRequest request);

    /// <summary>Extracts one frame of the original and the encoded segment.</summary>
    /// <param name="segmentTry">The try.</param>
    /// <param name="frameIndex">0-based frame number in the segment.</param>
    /// <param name="withDifference">Also build the difference image.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The images, or why they could not be made.</returns>
    Task<Result<CompareFrames>> ExtractFramesAsync(SegmentTry segmentTry, int frameIndex, bool withDifference, CancellationToken cancellationToken);

    /// <summary>
    /// Extracts the same frame of a finished encode and its original: each file is seeked to its own frame time, so both
    /// images show the same picture. Older frames of the compare folder are removed first (only the current frame is kept).
    /// </summary>
    /// <param name="film">The opened compare.</param>
    /// <param name="frameIndex">0-based frame number of the film.</param>
    /// <param name="withDifference">Also build the difference image.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The images, or why they could not be made.</returns>
    Task<Result<CompareFrames>> ExtractFilmFramesAsync(FilmCompare film, long frameIndex, bool withDifference, CancellationToken cancellationToken);
}

/// <summary>Persistence of the films left out of the encode candidates (<see cref="EncodeExclusion"/>).</summary>
public interface IEncodeExclusionRepository
{
    /// <summary>Loads every exclusion, the newest first.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The exclusions.</returns>
    Task<IReadOnlyList<EncodeExclusion>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Adds an exclusion.</summary>
    /// <param name="exclusion">The exclusion.</param>
    void Add(EncodeExclusion exclusion);

    /// <summary>Removes an exclusion (the film is a candidate again).</summary>
    /// <param name="exclusion">The exclusion.</param>
    void Remove(EncodeExclusion exclusion);
}

/// <summary>
/// The data folder's <c>temp</c>: what is in it, and removing the app's own items there — never anything outside it.
/// </summary>
public interface ITempFileStore
{
    /// <summary>Lists every folder (and loose file) of <c>temp</c> with what it holds, its size and its latest write.</summary>
    /// <returns>The items: <c>encode\{entry}</c>, <c>encode\{entry}-verify</c>, <c>segments\{entry}</c>, <c>compare\{entry}</c> and the rest.</returns>
    IReadOnlyList<TempItem> List();

    /// <summary>Removes one item.</summary>
    /// <param name="item">The item (its path must lie inside <c>temp</c>).</param>
    /// <returns>The bytes freed.</returns>
    long Remove(TempItem item);
}
