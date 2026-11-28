namespace Kinorascope.Domain.Transcoding;

/// <summary>What happens to one audio or subtitle track of the source.</summary>
/// <param name="Track">The source track.</param>
/// <param name="Action">Copy, convert or drop.</param>
/// <param name="Codec">Target codec of a converted track.</param>
/// <param name="Kbps">Bitrate of a converted track.</param>
/// <param name="Channels">Channels of a converted track (7.1 → 5.1).</param>
/// <param name="Title">Title written for a converted track, or <see langword="null"/> to keep the source title.</param>
/// <param name="Reason">Short English reason (shown in the advanced view and logged).</param>
public sealed record TrackPlan(
    SourceTrack Track,
    TrackAction Action,
    AudioCodec? Codec,
    int? Kbps,
    int? Channels,
    string? Title,
    string Reason)
{
    /// <summary>
    /// Gets a value indicating whether the output marks the track as the default of its kind — the one a player starts with; at most one
    /// kept track per kind (<see cref="TrackPlanPolicy.DefaultTrack"/>).
    /// </summary>
    public bool IsDefault { get; init; }
}

/// <summary>
/// What the plan does with one track of the source, kept with a queue entry so that its row tells what really happens to the sound and the
/// subtitles (<c>AC-3 5.1 copied</c>) without probing the source again — the row named only the rule's target before (<c>AC-3 640k</c>), also
/// for a film whose only track is copied.
/// </summary>
/// <param name="Index">The track's index in the source.</param>
/// <param name="Kind">Audio or subtitle.</param>
/// <param name="Codec">FFmpeg's codec id of the source track.</param>
/// <param name="Profile">FFmpeg's profile of the source track (DTS-HD MA, … Atmos).</param>
/// <param name="Channels">The source track's channels.</param>
/// <param name="Action">Copied, converted or left out.</param>
/// <param name="TargetCodec">The codec a converted track becomes.</param>
/// <param name="TargetChannels">The channels a converted track keeps.</param>
/// <param name="TargetKbps">The bitrate a converted track gets.</param>
public sealed record PlannedTrack(
    int Index,
    TrackKind Kind,
    string Codec,
    string? Profile,
    int Channels,
    TrackAction Action,
    AudioCodec? TargetCodec = null,
    int? TargetChannels = null,
    int? TargetKbps = null)
{
    /// <summary>Returns what a plan does with its track.</summary>
    /// <param name="plan">The track's plan.</param>
    /// <returns>The planned track.</returns>
    public static PlannedTrack Of(TrackPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var track = plan.Track;
        var converted = plan.Action == TrackAction.Convert;
        return new PlannedTrack(track.Index, track.Kind, track.Codec, track.Profile, track.Channels, plan.Action,
            converted ? plan.Codec : null, converted ? plan.Channels ?? track.Channels : null, converted ? plan.Kbps : null);
    }
}

/// <summary>The plan for every audio and subtitle track, with warnings for the user.</summary>
/// <param name="Tracks">One plan per source track, in source order.</param>
/// <param name="Warnings">Warnings (lost Atmos / DTS:X, a kept track despite the language ticks).</param>
public sealed record TrackPlanResult(IReadOnlyList<TrackPlan> Tracks, IReadOnlyList<string> Warnings)
{
    /// <summary>Gets the tracks that stay in the output.</summary>
    public IEnumerable<TrackPlan> Kept => Tracks.Where(plan => plan.Action != TrackAction.Drop);

    /// <summary>Gets a value indicating whether every audio track was unticked and one stays anyway (an encode needs sound).</summary>
    public bool KeptOneAudio { get; init; }
}

/// <summary>
/// Audio, subtitle and language rules: nothing is dropped by default; unticked languages are left out;
/// lossy audio up to the copy limit is copied, lossless and large tracks are converted (AC-3 640k 5.1 / 224k 2.0 by default); the
/// user's per-track choice wins (a ticked track stays even when its language is unticked, an unticked one is left out);
/// at least one audio track always stays; one kept track per kind is marked default.
/// </summary>
public static class TrackPlanPolicy
{
    private static readonly HashSet<string> CopyableLossyAudio = new(StringComparer.Ordinal)
    {
        "ac3", "eac3", "aac", "opus", "mp3", "mp2", "vorbis",
    };

    /// <summary>Plans every audio and subtitle track.</summary>
    /// <param name="source">The source.</param>
    /// <param name="settings">The settings.</param>
    /// <returns>The plan.</returns>
    public static TrackPlanResult Plan(TranscodeSource source, TranscodeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        var choices = settings.TrackChoices.GroupBy(choice => choice.Index).ToDictionary(group => group.Key, group => group.Last().Action);
        var excludedAudio = settings.ExcludedAudioLanguages.Select(LanguageCodes.Normalize).ToHashSet(StringComparer.Ordinal);
        var excludedSubtitles = settings.ExcludedSubtitleLanguages.Select(LanguageCodes.Normalize).ToHashSet(StringComparer.Ordinal);
        var warnings = new List<string>();
        var plans = new List<TrackPlan>();

        foreach (var track in source.Tracks)
        {
            var excluded = track.Kind == TrackKind.Audio ? excludedAudio : excludedSubtitles;
            TrackPlan plan;
            if (choices.TryGetValue(track.Index, out var chosen))
            {
                plan = chosen switch
                {
                    TrackAction.Drop => Drop(track, "left out by choice"),
                    TrackAction.Keep when track.Kind == TrackKind.Audio => Ticked(AutomaticAudio(track, settings)),
                    TrackAction.Keep => Copy(track, "ticked — kept"),
                    TrackAction.Convert when track.Kind == TrackKind.Audio => Convert(track, settings, "converted by choice"),
                    _ => Copy(track, "copied by choice"),
                };
            }
            else if (excluded.Contains(track.LanguageKey))
            {
                plan = Drop(track, $"language {track.LanguageKey} unticked");
            }
            else if (track.Kind == TrackKind.Audio)
            {
                plan = AutomaticAudio(track, settings);
            }
            else
            {
                plan = Copy(track, "kept");
            }

            plans.Add(plan);
        }

        var keptOneAudio = EnsureOneAudioTrack(source, settings, plans, warnings);
        MarkDefault(plans, TrackKind.Audio, DefaultTrack(plans, TrackKind.Audio, settings));
        MarkDefault(plans, TrackKind.Subtitle, DefaultTrack(plans, TrackKind.Subtitle, settings));
        foreach (var plan in plans)
        {
            if (ObjectAudioWarning(plan) is { } warning)
            {
                warnings.Add(warning);
            }
        }

        return new TrackPlanResult(plans, warnings) { KeptOneAudio = keptOneAudio };
    }

    /// <summary>
    /// Returns the warning of a converted track that loses its object audio (<c>Audio track 1 (E-AC-3 Atmos): Dolby Atmos is lost by the
    /// conversion to AC-3.</c>), otherwise <see langword="null"/> — the editor shows it in the track's own description instead.
    /// </summary>
    /// <param name="plan">The track plan.</param>
    /// <returns>The warning, or <see langword="null"/>.</returns>
    public static string? ObjectAudioWarning(TrackPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Action != TrackAction.Convert || !plan.Track.HasObjectAudio)
        {
            return null;
        }

        var track = plan.Track;
        var objects = CodecNames.Format(track.Codec, track.Profile).Objects ?? "Dolby Atmos / DTS:X";
        var target = plan.Codec is { } codec ? " to " + CodecNames.Audio(codec) : string.Empty;
        return $"Audio track {track.Index} ({CodecNames.Source(track.Codec, track.Profile)}): {objects} is lost by the conversion{target}.";
    }

    /// <summary>
    /// Chooses the kept track of a kind a player starts with (2026-11-23 — a concert film marked all three audio and
    /// all four subtitle tracks default): the film's own choice when that track is kept (for subtitles also "none"); otherwise the rule —
    /// no subtitle by default, or the first preferred language with a kept track (its full, not forced, track first, then the one the
    /// source marks); otherwise the first kept track the source marks; audio always has one (the first kept), subtitles may have none.
    /// </summary>
    /// <param name="plans">Every track's plan (whether each is kept is already decided).</param>
    /// <param name="kind">Audio or subtitles.</param>
    /// <param name="settings">The settings (the film's choice and the rule).</param>
    /// <param name="ignoreChoice">Whether to leave the film's own choice out — what <em>Automatic</em> gives in the editor.</param>
    /// <returns>The track's stream index, or <see langword="null"/> when no track of the kind is marked.</returns>
    public static int? DefaultTrack(IEnumerable<TrackPlan> plans, TrackKind kind, TranscodeSettings settings, bool ignoreChoice = false)
    {
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(settings);
        var kept = plans.Where(plan => plan.Track.Kind == kind && plan.Action != TrackAction.Drop).Select(plan => plan.Track).ToList();
        if (kept.Count == 0)
        {
            return null;
        }

        var audio = kind == TrackKind.Audio;
        var chosen = ignoreChoice ? null : audio ? settings.DefaultAudioTrack : settings.DefaultSubtitleTrack;
        if (!audio && chosen == TranscodeSettings.NoTrack)
        {
            return null;
        }

        if (chosen is { } index && kept.Any(track => track.Index == index))
        {
            return index;
        }

        if (!audio && settings.NoDefaultSubtitle)
        {
            return null;
        }

        foreach (var language in (audio ? settings.DefaultAudioLanguages : settings.DefaultSubtitleLanguages).Select(LanguageCodes.Normalize))
        {
            var spoken = kept.Where(track => track.LanguageKey == language).ToList();
            if (spoken.Count > 0)
            {
                return (spoken.FirstOrDefault(track => !track.IsForced && track.IsDefault) ?? spoken.FirstOrDefault(track => !track.IsForced) ?? spoken[0]).Index;
            }
        }

        return kept.FirstOrDefault(track => track.IsDefault)?.Index ?? (audio ? kept[0].Index : null);
    }

    /// <summary>Returns the distinct language keys of the source's tracks of one kind, in order of appearance.</summary>
    /// <param name="source">The source.</param>
    /// <param name="kind">Audio or subtitles.</param>
    /// <returns>Language keys (<c>und</c> for untagged tracks).</returns>
    public static IReadOnlyList<string> Languages(TranscodeSource source, TrackKind kind)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Tracks.Where(track => track.Kind == kind).Select(track => track.LanguageKey).Distinct(StringComparer.Ordinal).ToList();
    }

    private static TrackPlan AutomaticAudio(SourceTrack track, TranscodeSettings settings)
    {
        if (settings.Audio == AudioHandling.KeepAll)
        {
            return Copy(track, "copied (keep all)");
        }

        if (track.IsLossless)
        {
            return Convert(track, settings, "lossless — converted");
        }

        if (!CopyableLossyAudio.Contains(track.Codec))
        {
            return Convert(track, settings, $"{track.Codec} — converted");
        }

        return track.Bitrate is { } bitrate && bitrate > settings.CopyLimitKbps * 1000L
            ? Convert(track, settings, $"{bitrate / 1000} kbit/s above the copy limit — converted")
            : Copy(track, "lossy, within the copy limit — copied");
    }

    private static bool EnsureOneAudioTrack(TranscodeSource source, TranscodeSettings settings, List<TrackPlan> plans, List<string> warnings)
    {
        var audio = plans.Where(plan => plan.Track.Kind == TrackKind.Audio).ToList();
        if (audio.Count == 0 || audio.Any(plan => plan.Action != TrackAction.Drop))
        {
            return false;
        }

        var keep = source.Audio.FirstOrDefault(track => track.IsDefault) ?? source.Audio.First();
        var index = plans.FindIndex(plan => plan.Track.Index == keep.Index);
        plans[index] = AutomaticAudio(keep, settings) with { Reason = "kept — at least one audio track must stay" };
        warnings.Add($"Every audio track was unticked; audio track {keep.Index} ({keep.LanguageKey}) is kept.");
        return true;
    }

    private static void MarkDefault(List<TrackPlan> plans, TrackKind kind, int? index)
    {
        for (var i = 0; i < plans.Count; i++)
        {
            if (plans[i].Track.Kind == kind)
            {
                plans[i] = plans[i] with { IsDefault = plans[i].Action != TrackAction.Drop && plans[i].Track.Index == index };
            }
        }
    }

    private static TrackPlan Ticked(TrackPlan plan) => plan with { Reason = "ticked — " + plan.Reason };

    private static TrackPlan Copy(SourceTrack track, string reason) => new(track, TrackAction.Copy, null, null, null, null, reason);

    private static TrackPlan Drop(SourceTrack track, string reason) => new(track, TrackAction.Drop, null, null, null, null, reason);

    private static TrackPlan Convert(SourceTrack track, TranscodeSettings settings, string reason)
    {
        var channels = Math.Clamp(track.Channels, 1, 6);
        var kbps = channels >= 3 ? settings.SurroundKbps : settings.StereoKbps;
        return new TrackPlan(track, TrackAction.Convert, settings.AudioCodec, kbps, channels, ConvertedTitle(track, settings.AudioCodec, channels), reason);
    }

    private static string? ConvertedTitle(SourceTrack track, AudioCodec codec, int channels)
    {
        // A title that names the source format ("DTS-HD MA 5.1", "TrueHD Atmos") would now be wrong — replace it; keep others
        // ("Commentary", "Director's comments").
        var title = track.Title;
        var namesFormat = title is not null &&
                          new[] { "DTS", "TrueHD", "Atmos", "FLAC", "PCM", "LPCM", "Lossless", "MA ", "Dolby", "AC3", "AC-3", "AAC" }
                              .Any(word => title.Contains(word, StringComparison.OrdinalIgnoreCase));
        if (title is not null && !namesFormat)
        {
            return null;
        }

        return $"{CodecNames.Audio(codec)} {CodecNames.Layout(channels)}";
    }
}
