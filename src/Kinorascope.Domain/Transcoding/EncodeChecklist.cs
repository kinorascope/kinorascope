namespace Kinorascope.Domain.Transcoding;

/// <summary>One step of an encode, in the order the steps run (the checklist of <em>Encode details</em>).</summary>
public enum EncodeStep
{
    /// <summary>Reading the film and planning the encode.</summary>
    Prepare = 0,

    /// <summary>Reading the HDR10+ metadata from the source (hdr10plus_tool).</summary>
    ReadHdr10Plus = 1,

    /// <summary>Reading the Dolby Vision profile 7 metadata from the source (dovi_tool).</summary>
    ReadDolbyVision = 2,

    /// <summary>Reading the source once: every stream's packets and the video's frame times.</summary>
    ReadSource = 3,

    /// <summary>The kept audio tracks, each into its own file and checked.</summary>
    Audio = 4,

    /// <summary>The kept subtitle tracks, each into its own file and checked.</summary>
    Subtitles = 5,

    /// <summary>A GoPro clip's telemetry and timecode into their own file.</summary>
    GoProTelemetry = 6,

    /// <summary>The video encoded in parts of five minutes.</summary>
    VideoInParts = 7,

    /// <summary>The video encoded in one piece.</summary>
    VideoInOnePiece = 8,

    /// <summary>The first of two passes (x265 analyses the film for a size or bitrate).</summary>
    VideoPass1 = 9,

    /// <summary>The second of two passes (the encode itself).</summary>
    VideoPass2 = 10,

    /// <summary>A GoPro clip's video copied unchanged.</summary>
    VideoCopy = 11,

    /// <summary>The parts joined into one video and every frame's time compared with the source.</summary>
    JoinParts = 12,

    /// <summary>The video encoded again in one piece after the parts could not be used.</summary>
    VideoAgainInOnePiece = 13,

    /// <summary>The converted Dolby Vision metadata added to the encoded video (dovi_tool).</summary>
    AddDolbyVision = 14,

    /// <summary>The video, the tracks, chapters, attachments and tags put together into the file (mkvmerge).</summary>
    PutTogether = 15,

    /// <summary>Verification: tracks, languages, codecs, HDR signalling and the frame count.</summary>
    VerifyStreams = 16,

    /// <summary>Verification: where the audio is stored beside its video, and its times against the source's.</summary>
    VerifyAudio = 17,

    /// <summary>Verification: the whole file decoded.</summary>
    VerifyDecode = 18,

    /// <summary>Verification: every picture compared with the original's.</summary>
    VerifyPictures = 19,

    /// <summary>Verification: the picture quality measured with VMAF.</summary>
    VerifyVmaf = 20,

    /// <summary>Verification: every frame of a copied video compared with the source's.</summary>
    VerifyCopiedPicture = 21,
}

/// <summary>Where a step of an encode is.</summary>
public enum EncodeStepState
{
    /// <summary>Still to come.</summary>
    Waiting = 0,

    /// <summary>Running now.</summary>
    Running = 1,

    /// <summary>Finished.</summary>
    Done = 2,

    /// <summary>Done by an earlier attempt of the same encode and used again.</summary>
    Kept = 3,

    /// <summary>Not needed for this film (no Dolby Vision, no subtitles, the video in one piece, …).</summary>
    Skipped = 4,

    /// <summary>Done, but its result was thrown away (the parts could not be used); a later step does it again.</summary>
    Discarded = 5,

    /// <summary>Failed — the encode stopped here, or the check did not pass.</summary>
    Failed = 6,

    /// <summary>Stopped by the user (or by closing the app) while it ran.</summary>
    Stopped = 7,
}

/// <summary>Why a step is skipped.</summary>
public enum EncodeSkipReason
{
    /// <summary>No reason given (the encode ended before the step).</summary>
    None = 0,

    /// <summary>The film does not need it (no HDR10+ or Dolby Vision profile 7 to keep).</summary>
    NotNeeded = 1,

    /// <summary>No track of the kind is kept.</summary>
    NoTrack = 2,

    /// <summary>The video is encoded in one piece (nothing to join).</summary>
    OnePiece = 3,

    /// <summary>VMAF is not defined for HDR (PQ) video.</summary>
    NotForHdr = 4,

    /// <summary>Turned off in the film's settings.</summary>
    TurnedOff = 5,

    /// <summary>The pictures are not the original's (VMAF would compare different pictures).</summary>
    PicturesDiffer = 6,

    /// <summary>The video is copied unchanged (its frames are compared instead).</summary>
    CopiedVideo = 7,

    /// <summary>A GoPro clip (its VMAF covers every picture).</summary>
    GoProClip = 8,
}

/// <summary>One line of an encode's checklist.</summary>
/// <param name="Step">The step.</param>
/// <param name="State">Where it is.</param>
public sealed record EncodeStepRow(EncodeStep Step, EncodeStepState State)
{
    /// <summary>Gets when the step started (running, done, discarded, failed or stopped).</summary>
    public DateTime? StartedUtc { get; init; }

    /// <summary>Gets how long the step took, once it ended.</summary>
    public TimeSpan? Took { get; init; }

    /// <summary>Gets the tracks of an audio / subtitle step or the parts of the video in parts (0 when not counted).</summary>
    public int Count { get; init; }

    /// <summary>Gets why the step is skipped.</summary>
    public EncodeSkipReason Skip { get; init; }

    /// <summary>
    /// Gets why the step was discarded or failed, or what it measured (the source's rhythm, every frame's time) — the encoder's own
    /// words — or <see langword="null"/>.
    /// </summary>
    public string? Note { get; init; }
}

/// <summary>
/// The checklist of one film's encode (pure): every step the film goes through in order — the ones it does not need marked
/// skipped with the reason — and, as the encoder reports, which step runs, which are done (with their time), kept from an earlier
/// attempt, discarded (the parts thrown away and the video encoded again in one piece) or failed. Not thread-safe: the queue runner
/// changes it under its own lock and publishes copies of <see cref="Rows"/>.
/// </summary>
public sealed class EncodeChecklist
{
    private readonly List<EncodeStepRow> _rows = [];

    private EncodeChecklist()
    {
    }

    /// <summary>Gets a copy of the rows, in order.</summary>
    public IReadOnlyList<EncodeStepRow> Rows => [.. _rows];

    /// <summary>Starts the checklist of a film: only the preparation, running, until the plan is known.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The checklist.</returns>
    public static EncodeChecklist Start(DateTime nowUtc)
    {
        var checklist = new EncodeChecklist();
        checklist._rows.Add(new EncodeStepRow(EncodeStep.Prepare, EncodeStepState.Running) { StartedUtc = nowUtc });
        return checklist;
    }

    /// <summary>Returns every step of a plan in order: the ones the film does not need are skipped with the reason.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The rows (waiting or skipped).</returns>
    public static IReadOnlyList<EncodeStepRow> Planned(TranscodePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var audio = plan.Tracks.Kept.Count(track => track.Track.Kind == TrackKind.Audio);
        var subtitles = plan.Tracks.Kept.Count(track => track.Track.Kind == TrackKind.Subtitle);
        var dolbyVision = plan.Hdr.Mode == HdrMode.ConvertDolbyVisionProfile7;
        var copy = plan.Settings.CopyVideo;
        var inParts = !copy && PartPolicy.OnePieceReason(plan) is null;
        var rows = new List<EncodeStepRow>
        {
            Needed(EncodeStep.ReadHdr10Plus, plan.Hdr.Mode == HdrMode.KeepHdr10Plus, EncodeSkipReason.NotNeeded),
            Needed(EncodeStep.ReadDolbyVision, dolbyVision, EncodeSkipReason.NotNeeded),
            Waiting(EncodeStep.ReadSource),
            Needed(EncodeStep.Audio, audio > 0, EncodeSkipReason.NoTrack) with { Count = audio },
            Needed(EncodeStep.Subtitles, subtitles > 0, EncodeSkipReason.NoTrack) with { Count = subtitles },
        };

        if (plan.GoPro is not null)
        {
            rows.Add(Waiting(EncodeStep.GoProTelemetry)); // a GoPro clip only: a film never has it, so it is not listed for one
        }

        if (copy)
        {
            rows.Add(Waiting(EncodeStep.VideoCopy));
        }
        else if (plan.IsTwoPass)
        {
            rows.Add(Waiting(EncodeStep.VideoPass1));
            rows.Add(Waiting(EncodeStep.VideoPass2));
        }
        else
        {
            rows.Add(Waiting(inParts ? EncodeStep.VideoInParts : EncodeStep.VideoInOnePiece));
        }

        rows.Add(Needed(EncodeStep.JoinParts, inParts, EncodeSkipReason.OnePiece));
        rows.Add(Needed(EncodeStep.AddDolbyVision, dolbyVision, EncodeSkipReason.NotNeeded));
        rows.Add(Waiting(EncodeStep.PutTogether));
        rows.Add(Waiting(EncodeStep.VerifyStreams));
        rows.Add(Needed(EncodeStep.VerifyAudio, audio > 0, EncodeSkipReason.NoTrack));
        rows.Add(Waiting(EncodeStep.VerifyDecode));
        rows.Add(copy ? Skipped(EncodeStep.VerifyPictures, EncodeSkipReason.CopiedVideo)
            : plan.GoPro is not null ? Skipped(EncodeStep.VerifyPictures, EncodeSkipReason.GoProClip)
            : Waiting(EncodeStep.VerifyPictures));
        rows.Add(copy ? Waiting(EncodeStep.VerifyCopiedPicture)
            : !plan.Settings.VerifyWithVmaf ? Skipped(EncodeStep.VerifyVmaf, EncodeSkipReason.TurnedOff)
            : plan.Hdr.IsHdr ? Skipped(EncodeStep.VerifyVmaf, EncodeSkipReason.NotForHdr)
            : Waiting(EncodeStep.VerifyVmaf));
        return rows;

        static EncodeStepRow Waiting(EncodeStep step) => new(step, EncodeStepState.Waiting);
        static EncodeStepRow Skipped(EncodeStep step, EncodeSkipReason reason) => new(step, EncodeStepState.Skipped) { Skip = reason };
        static EncodeStepRow Needed(EncodeStep step, bool needed, EncodeSkipReason otherwise) => needed ? Waiting(step) : Skipped(step, otherwise);
    }

    /// <summary>Ends the preparation and lists the plan's steps after it.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void Plan(TranscodePlan plan, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(plan);
        End(EncodeStepState.Done, nowUtc);
        _rows.RemoveAll(row => row.Step != EncodeStep.Prepare);
        _rows.AddRange(Planned(plan));
    }

    /// <summary>
    /// Applies what the encoder reported: the step runs (the one before it is done), was kept from an earlier attempt, is skipped or
    /// failed. A step the plan did not list (the video in one piece instead of in parts) takes the place of the waiting alternatives;
    /// <paramref name="discardedBecause"/> marks the video work so far as discarded first (the parts thrown away).
    /// </summary>
    /// <param name="step">The step reported.</param>
    /// <param name="state"><see cref="EncodeStepState.Running"/>, <see cref="EncodeStepState.Kept"/>, <see cref="EncodeStepState.Skipped"/> or <see cref="EncodeStepState.Failed"/>.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <param name="skip">Why a skipped step is skipped.</param>
    /// <param name="note">Why the video so far was discarded, or why a step failed (the encoder's words).</param>
    /// <param name="count">The parts of the video in parts (0 when not reported).</param>
    /// <param name="discardedBecause">Whether the video work so far was thrown away before this step (with <paramref name="note"/> as the reason).</param>
    public void Apply(EncodeStep step, EncodeStepState state, DateTime nowUtc, EncodeSkipReason skip = EncodeSkipReason.None, string? note = null, int count = 0,
        bool discardedBecause = false)
    {
        if (discardedBecause)
        {
            Discard(note, nowUtc);
        }

        var index = _rows.FindIndex(row => row.Step == step);
        if (index < 0)
        {
            index = Insert(step);
        }

        var row = _rows[index];
        if (count > 0 && row.Count != count)
        {
            row = _rows[index] = row with { Count = count };
        }

        if (state == EncodeStepState.Running && row.State == EncodeStepState.Running)
        {
            // The same step reports its progress — or what it measured (the source's rhythm, every frame's time).
            if (note is not null)
            {
                _rows[index] = row with { Note = note };
            }

            return;
        }

        // The step running before this one is done; a waiting one before it that never reported was not needed after all.
        for (var i = 0; i < _rows.Count; i++)
        {
            if (i != index && _rows[i].State == EncodeStepState.Running)
            {
                _rows[i] = Ended(_rows[i], EncodeStepState.Done, nowUtc);
            }
            else if (i < index && _rows[i].State == EncodeStepState.Waiting)
            {
                _rows[i] = _rows[i] with { State = EncodeStepState.Skipped };
            }
        }

        _rows[index] = state switch
        {
            EncodeStepState.Running => row with { State = EncodeStepState.Running, StartedUtc = nowUtc, Took = null, Note = note ?? row.Note },
            EncodeStepState.Failed => Ended(row.State == EncodeStepState.Running ? row : row with { StartedUtc = row.StartedUtc ?? nowUtc }, EncodeStepState.Failed, nowUtc) with { Note = note },
            EncodeStepState.Skipped => row with { State = EncodeStepState.Skipped, Skip = skip },
            _ => row with { State = state, Note = note ?? row.Note },
        };
    }

    /// <summary>
    /// Ends the film: the running step is done, failed or stopped; the steps never reached are skipped (a success) or stay waiting.
    /// A verification that did not pass marks its running step failed when no step failed already.
    /// </summary>
    /// <param name="outcome">How the film ended.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <param name="note">The error, or the first reason the encode is not verified.</param>
    public void Finish(EncodeStepState outcome, DateTime nowUtc, string? note = null)
    {
        var failed = outcome == EncodeStepState.Failed && _rows.Exists(row => row.State == EncodeStepState.Failed);
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (row.State == EncodeStepState.Running)
            {
                _rows[i] = Ended(row, failed ? EncodeStepState.Done : outcome, nowUtc) with { Note = outcome == EncodeStepState.Failed && !failed ? note : row.Note };
            }
            else if (row.State == EncodeStepState.Waiting && outcome != EncodeStepState.Failed && outcome != EncodeStepState.Stopped)
            {
                _rows[i] = row with { State = EncodeStepState.Skipped };
            }
        }

        if (outcome == EncodeStepState.Failed && !_rows.Exists(row => row.State == EncodeStepState.Failed) && _rows.FindLastIndex(row => row.StartedUtc is not null) is var last and >= 0)
        {
            _rows[last] = _rows[last] with { State = EncodeStepState.Failed, Note = note };
        }
    }

    private static EncodeStepRow Ended(EncodeStepRow row, EncodeStepState state, DateTime nowUtc) =>
        row with { State = state, Took = row.StartedUtc is { } started ? nowUtc - started : row.Took };

    private static bool IsVideo(EncodeStep step) => step is >= EncodeStep.VideoInParts and <= EncodeStep.VideoAgainInOnePiece;

    private void End(EncodeStepState state, DateTime nowUtc)
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            if (_rows[i].State == EncodeStepState.Running)
            {
                _rows[i] = Ended(_rows[i], state, nowUtc);
            }
        }
    }

    /// <summary>The video so far is thrown away: what ran of it is discarded (the reason on its last step), what waits of it is skipped.</summary>
    private void Discard(string? reason, DateTime nowUtc)
    {
        var last = -1;
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (!IsVideo(row.Step))
            {
                continue;
            }

            if (row.State == EncodeStepState.Running)
            {
                _rows[i] = Ended(row, EncodeStepState.Discarded, nowUtc);
                last = i;
            }
            else if (row.State is EncodeStepState.Done or EncodeStepState.Kept)
            {
                _rows[i] = row with { State = EncodeStepState.Discarded }; // its own time stays
                last = i;
            }
            else if (row.State == EncodeStepState.Waiting)
            {
                _rows[i] = row with { State = EncodeStepState.Skipped, Skip = EncodeSkipReason.OnePiece };
            }
        }

        if (last >= 0)
        {
            _rows[last] = _rows[last] with { Note = reason };
        }
    }

    /// <summary>
    /// Inserts a step the plan did not list in its place: a video step replaces the waiting video steps (the join is then skipped —
    /// the video is in one piece); the place is before the first row of a later step.
    /// </summary>
    private int Insert(EncodeStep step)
    {
        if (IsVideo(step))
        {
            _rows.RemoveAll(row => IsVideo(row.Step) && row.Step != EncodeStep.JoinParts && row.State == EncodeStepState.Waiting);
            var join = _rows.FindIndex(row => row.Step == EncodeStep.JoinParts && row.State == EncodeStepState.Waiting);
            if (join >= 0 && step != EncodeStep.VideoInParts)
            {
                _rows[join] = _rows[join] with { State = EncodeStepState.Skipped, Skip = EncodeSkipReason.OnePiece };
            }
        }

        var at = _rows.FindIndex(row => row.Step > step);
        at = at < 0 ? _rows.Count : at;
        _rows.Insert(at, new EncodeStepRow(step, EncodeStepState.Waiting));
        return at;
    }
}
