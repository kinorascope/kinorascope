using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Analyse &amp; suggest for several films: the analysis line, the stored suggestions and accepting them.</summary>
public sealed partial class TranscodeHandlerTests
{
    [Fact]
    public async Task Ticked_films_are_analysed_one_after_another_and_each_suggestion_waits_until_it_is_accepted()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        var first = _entries.Entries[0];
        var second = _entries.Entries[1];
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        runner.Enqueue([new SuggestRequest(first.Id, first.Title, null, 95, false), new SuggestRequest(second.Id, second.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        // VMAF falls 0.8 per CRF step from 100 at CRF 14 in the fake: CRF 20 is the highest that reaches 95.
        foreach (var entry in new[] { first, second })
        {
            var suggestion = entry.Suggestion.ShouldNotBeNull();
            suggestion.Best.Crf.ShouldBe(20);
            suggestion.Best.Vmaf.ShouldBe(95.2, 0.01);
            suggestion.ReachedTarget.ShouldBeTrue();
            suggestion.VmafTarget.ShouldBe(95);
            suggestion.Results.ShouldContain(probe => suggestion.IsBest(probe));
            entry.SuggestionStatus.ShouldBe(SuggestionStatus.Open);
            entry.Settings.Quality.ShouldBe(21);
        }

        _segments.Sources.Distinct().ShouldBe([first.SourcePath, second.SourcePath]);
        _gate.TranscodeHolds.ShouldBe(1);
        runner.Snapshot.Done.ShouldBe(2);

        // The second film's preset changed after its analysis: only the first one is accepted.
        await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(second.Id, second.Settings with { Preset = X265Preset.Medium }), Ct);
        second.SuggestionStatus.ShouldBe(SuggestionStatus.Outdated);

        var accepted = await Handler<AcceptSuggestionsHandler>().HandleAsync(new AcceptSuggestionsCommand([first.Id, second.Id]), Ct);

        accepted.Accepted.ShouldBe([first.Id]);
        accepted.Problems.ShouldHaveSingleItem().ShouldContain("analyse it again");
        first.Settings.Quality.ShouldBe(20);
        first.Settings.Goal.ShouldBe(TranscodeGoal.QualityTarget);
        first.Settings.Audio.ShouldBe(AudioHandling.ConvertLarge);
        first.SuggestionStatus.ShouldBe(SuggestionStatus.Accepted);
        second.Settings.Quality.ShouldBe(21);
    }

    [Fact]
    public void The_time_left_for_all_stays_known_while_the_film_in_progress_has_no_estimate_yet()
    {
        // Three clips took 10, 12 and 14 minutes (average 12); 25 wait.
        IReadOnlyList<TimeSpan> durations = [TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(12), TimeSpan.FromMinutes(14)];

        // The clip just started, no sample measured (a clip measured whole: its whole first probe): its own time is unknown, the line's is
        // what is left of an average clip (12 − 2 min) and 25 × 12 min.
        var started = TranscodeSuggestRunner.LineTime(Progress(TimeSpan.FromMinutes(2), null), TimeSpan.FromMinutes(2), durations, 25);
        started.Current.ShouldBeNull();
        started.All.ShouldBe(TimeSpan.FromMinutes(10 + (25 * 12)));

        // Before its first progress at all — the same.
        TranscodeSuggestRunner.LineTime(null, TimeSpan.Zero, durations, 25).All.ShouldBe(TimeSpan.FromMinutes(12 + (25 * 12)));

        // A clip already longer than the average counts as nearly done.
        TranscodeSuggestRunner.LineTime(null, TimeSpan.FromMinutes(20), durations, 25).All.ShouldBe(TimeSpan.FromMinutes(25 * 12));

        // Once measured, its own estimate counts.
        var measured = TranscodeSuggestRunner.LineTime(Progress(TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(5)), TimeSpan.FromMinutes(3), durations, 25);
        measured.Current.ShouldBe(TimeSpan.FromMinutes(5));
        measured.All.ShouldBe(TimeSpan.FromMinutes(5 + (25 * 12)));

        // Waiting for an encode (nothing runs): the waiting clips at the average.
        TranscodeSuggestRunner.LineTime(null, null, durations, 25).All.ShouldBe(TimeSpan.FromMinutes(25 * 12));

        // The first clip of the line: only its own estimate is known — the waiting ones are counted like it.
        var first = TranscodeSuggestRunner.LineTime(Progress(TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(6)), TimeSpan.FromMinutes(4), [], 2);
        first.All.ShouldBe(TimeSpan.FromMinutes(6 + (2 * 10)));
        TranscodeSuggestRunner.LineTime(Progress(TimeSpan.FromMinutes(1), null), TimeSpan.FromMinutes(1), [], 2).All.ShouldBeNull();

        static SuggestProgress Progress(TimeSpan elapsed, TimeSpan? remaining) =>
            new(50, X265Preset.Slow, 1, 4, 8, 1, 4, null, null, elapsed, remaining, remaining, null, false, VideoEncoder.SvtAv1);
    }

    [Fact]
    public async Task When_the_target_needs_a_too_big_file_the_best_quality_that_fits_is_suggested_and_never_a_lower_crf_tried()
    {
        // The fake film (6 GB, 2 h) reaches VMAF 95 only at CRF 20 (about 4.4 GB); 30 % saving allows at most 4.2 GB.
        _settings.Current.Encode.RequiredSavingPercent = 30;
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        var entry = _entries.Entries[0];
        await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(entry.Id, entry.Settings with { Quality = 23 }), Ct);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        var suggestion = entry.Suggestion.ShouldNotBeNull();
        suggestion.SizeLimitBytes.ShouldBe(4_200_000_000);
        suggestion.Results.ShouldAllBe(result => result.Probe.Crf >= suggestion.Best.Crf);
        suggestion.Best.Crf.ShouldBeGreaterThan(20);
        (suggestion.ReachedTarget, suggestion.FitsSizeLimit, suggestion.MissedBecauseOfSize, suggestion.IsRecommended).ShouldBe((false, true, true, false));

        // The best smaller file is accepted only on request (per film); Accept all on the page leaves it out.
        var accepted = await Handler<AcceptSuggestionsHandler>().HandleAsync(new AcceptSuggestionsCommand([entry.Id]), Ct);
        accepted.Accepted.ShouldBe([entry.Id]);
        entry.Settings.Quality.ShouldBe(suggestion.Best.Crf);
    }

    [Fact]
    public async Task A_film_that_does_not_get_small_enough_even_at_its_own_crf_does_not_pay_off()
    {
        _settings.Current.Encode.RequiredSavingPercent = 50;
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        var entry = _entries.Entries[0];
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        // CRF 21 is already over 3 GB and misses the target: nothing lower is tried.
        var suggestion = entry.Suggestion.ShouldNotBeNull();
        suggestion.Results.Select(result => result.Probe.Crf).ShouldBe([21]);
        (suggestion.FitsSizeLimit, suggestion.IsRecommended).ShouldBe((false, false));

        var accepted = await Handler<AcceptSuggestionsHandler>().HandleAsync(new AcceptSuggestionsCommand([entry.Id]), Ct);
        accepted.Accepted.ShouldBeEmpty();
        accepted.Problems.ShouldHaveSingleItem().ShouldContain("does not pay off");
    }

    [Fact]
    public async Task The_films_size_is_the_share_of_the_originals_bytes_its_samples_keep_so_samples_in_busy_scenes_no_longer_make_it_too_big()
    {
        // As above, at the film's average the target needs CRF 20 (about 4.4 GB) and 30 % saving allows 4.2 GB. Here the original holds
        // 25 % more bytes per second in the samples than in the whole film: the encode keeps the same share of the film, a fifth less video.
        _settings.Current.Encode.RequiredSavingPercent = 30;
        _segments.ReferenceDensity = 1.25;
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        var (first, second) = (_entries.Entries[0], _entries.Entries[1]);
        await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(first.Id, first.Settings with { Quality = 23 }), Ct);
        await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(second.Id, second.Settings with { Quality = 23 }), Ct);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        runner.Enqueue([new SuggestRequest(first.Id, first.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        var suggestion = first.Suggestion.ShouldNotBeNull();
        suggestion.Best.Crf.ShouldBe(20);
        (suggestion.ReachedTarget, suggestion.FitsSizeLimit, suggestion.IsRecommended).ShouldBe((true, true, true));

        // The fake encodes 5 MB of a 10 s sample at CRF 20: 500,000 bytes per second of sample, 400,000 per second of the film.
        suggestion.Results.Single(result => result.Probe.Crf == 20).Probe.BytesPerSecond.ShouldBe(400_000, 1);

        // When the original's segment cannot be cut, the samples' own rate projects the film as before — too big for the target.
        _segments.CutFails = true;
        runner.Enqueue([new SuggestRequest(second.Id, second.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        var plain = second.Suggestion.ShouldNotBeNull();
        suggestion.Results.First(result => result.Probe.Crf == 23).Probe.BytesPerSecond
            .ShouldBe(plain.Results.First(result => result.Probe.Crf == 23).Probe.BytesPerSecond / 1.25, 1);
        plain.Best.Crf.ShouldBeGreaterThan(20);
        (plain.ReachedTarget, plain.FitsSizeLimit, plain.MissedBecauseOfSize).ShouldBe((false, true, true));
    }

    [Fact]
    public async Task The_editors_request_goes_first_a_cancelled_film_is_skipped_and_an_encoding_one_fails()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        var c = Film("C (2003)", "C", 2003);
        var d = Film("D (2004)", "D", 2004);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id, c.Id, d.Id], []), Ct);
        var (ea, eb, ec, ed) = (_entries.Entries[0], _entries.Entries[1], _entries.Entries[2], _entries.Entries[3]);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();
        _segments.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = _gate.TranscodeReleased;

        runner.Enqueue([.. new[] { ea, eb, ec }.Select(entry => new SuggestRequest(entry.Id, entry.Title, null, 95, false))]);
        await ReachedAsync(_segments.Held.Task);
        runner.Snapshot.Current.ShouldNotBeNull().Id.ShouldBe(ea.Id);
        runner.Enqueue([new SuggestRequest(ed.Id, ed.Title, ed.Settings with { Preset = X265Preset.Medium }, 93, false)], first: true);
        runner.Cancel(eb.Id);
        ec.Start("log", _clock.UtcNow);

        var waiting = runner.Snapshot.States.Where(state => state.Stage == SuggestRunStage.Waiting).ToList();
        waiting.Select(state => state.Id).ShouldBe([ed.Id, ec.Id]);
        waiting.Select(state => state.Place).ShouldBe([1, 2]);

        // The analysis reports its sample right after the encoder took it, and the line has no event for that: wait for the report,
        // which the held sample keeps as it is (no other report comes before the hold opens).
        await WaitUntilAsync(() => runner.Snapshot.Current?.Progress is not null);
        runner.Snapshot.Current!.Progress.ShouldNotBeNull().Sample.ShouldBe(1);

        _segments.Hold.SetResult();
        await ReachedAsync(ended);

        ea.Suggestion.ShouldNotBeNull();
        eb.Suggestion.ShouldBeNull();
        ec.Suggestion.ShouldBeNull();
        runner.Snapshot.Of(ec.Id).ShouldNotBeNull().Error.ShouldNotBeNull().ShouldContain("no longer waiting");

        // The editor's request measured its own (not applied) settings: the stored suggestion is outdated for the entry.
        var editor = ed.Suggestion.ShouldNotBeNull();
        editor.Settings.Preset.ShouldBe(X265Preset.Medium);
        editor.VmafTarget.ShouldBe(93);
        ed.SuggestionStatus.ShouldBe(SuggestionStatus.Outdated);
        _segments.Sources.Distinct().ShouldBe([ea.SourcePath, ed.SourcePath]);
    }

    [Fact]
    public async Task Stopping_the_analysis_line_keeps_the_suggestions_already_stored()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        var (ea, eb) = (_entries.Entries[0], _entries.Entries[1]);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();
        runner.Enqueue([new SuggestRequest(ea.Id, ea.Title, null, 95, false)]);
        await WaitUntilAsync(() => ea.Suggestion is not null && !runner.Snapshot.IsRunning);

        _segments.Hold = new TaskCompletionSource();
        runner.Enqueue([new SuggestRequest(eb.Id, eb.Title, null, 95, true), new SuggestRequest(ea.Id, ea.Title, null, 97, false)]);
        await WaitUntilAsync(() => runner.Snapshot.Current?.Id == eb.Id);
        runner.CancelAll();
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        eb.Suggestion.ShouldBeNull();
        ea.Suggestion.ShouldNotBeNull().VmafTarget.ShouldBe(95);
        runner.Snapshot.States.ShouldBeEmpty();
    }

    [Fact]
    public async Task Stopping_and_keeping_what_was_measured_makes_the_suggestion_from_its_probes_and_replaces_the_earlier_one()
    {
        // An episode of a nature series: after a quick analysis, a thorough one with both encoders and the speed comparison was
        // stopped while AV1 measured its first probe — x265's finished search is the new suggestion, nothing more is measured.
        _settings.Current.Encode.SuggestEncoders = SuggestEncoders.Both;
        var entry = await QueuedAsync("A (2001)", "A", 2001);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();
        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        var earlier = entry.Suggestion.ShouldNotBeNull();
        earlier.TriedEncoders.Count.ShouldBe(2);

        var before = _segments.Calls;
        _segments.OnCall = call =>
        {
            if (call > before && _segments.Encoders[call - 1] == VideoEncoder.SvtAv1)
            {
                runner.Cancel(entry.Id, keepMeasured: true);
            }
        };
        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, true, CompareSpeeds: true)], first: true);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        _segments.OnCall = null;

        var kept = entry.Suggestion.ShouldNotBeNull();
        (kept.Stopped, kept.Thorough, earlier.Stopped).ShouldBe((true, true, false));
        kept.TriedEncoders.ShouldBe([VideoEncoder.X265]);
        kept.Results.ShouldAllBe(result => result.Encoder == VideoEncoder.X265 && !result.IsSpeedComparison);
        (kept.Best.Crf, kept.ReachedTarget, entry.SuggestionStatus).ShouldBe((20, true, SuggestionStatus.Open));

        // One AV1 sample started — the one stopped — and nothing after it; the line ended without a failure.
        var thorough = _segments.Encoders.Skip(before).ToList();
        (thorough.Count(encoder => encoder == VideoEncoder.SvtAv1), thorough[^1]).ShouldBe((1, VideoEncoder.SvtAv1));
        thorough.Count.ShouldBe((kept.Results.Count * 6) + 1);
        runner.Snapshot.States.ShouldBeEmpty();
    }

    [Fact]
    public async Task Stopping_and_keeping_before_the_first_probe_keeps_the_earlier_analysis()
    {
        var entry = await QueuedAsync("A (2001)", "A", 2001);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();
        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        var earlier = entry.Suggestion.ShouldNotBeNull();

        var before = _segments.Calls;
        _segments.OnCall = call =>
        {
            if (call == before + 1)
            {
                runner.Cancel(entry.Id, keepMeasured: true);
            }
        };
        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, true)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        _segments.OnCall = null;

        entry.Suggestion.ShouldBeSameAs(earlier);
        runner.Snapshot.States.ShouldBeEmpty();
        _segments.Calls.ShouldBe(before + 1);
    }

    [Fact]
    public async Task Stopping_the_line_keeps_what_the_film_in_progress_measured_only_for_the_film_asked_about()
    {
        var a = await QueuedAsync("A (2001)", "A", 2001);
        var b = await QueuedAsync("B (2002)", "B", 2002);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        // A has no earlier analysis: stopped during its second probe, its first probe is its suggestion; B waited and is not analysed.
        var before = _segments.Calls;
        _segments.OnCall = call =>
        {
            if (call == before + 6)
            {
                runner.CancelAll(a.Id);
            }
        };
        runner.Enqueue([new SuggestRequest(a.Id, a.Title, null, 95, false), new SuggestRequest(b.Id, b.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        var kept = a.Suggestion.ShouldNotBeNull();
        (kept.Stopped, kept.Results.Count, kept.Best.Crf).ShouldBe((true, 1, 21));
        b.Suggestion.ShouldBeNull();

        // The user was asked about A, but the line had moved on to B: B's probes are not kept.
        before = _segments.Calls;
        _segments.OnCall = call =>
        {
            if (call == before + 6)
            {
                runner.CancelAll(a.Id);
            }
        };
        runner.Enqueue([new SuggestRequest(b.Id, b.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        _segments.OnCall = null;

        b.Suggestion.ShouldBeNull();
        runner.Snapshot.States.ShouldBeEmpty();
    }

    [Fact]
    public void A_stop_keeps_what_was_measured_asks_only_when_the_film_has_an_earlier_analysis_and_has_nothing_to_keep_before_the_first_probe()
    {
        var id = TranscodeEntryId.New();
        var request = new SuggestRequest(id, "A", null, 95, true);
        var probe = new SuggestProbe(new CrfProbe(21, 98.3, 95, 1_335_000, 4.3), X265Preset.Slow, false, 4_440_000_000, TimeSpan.FromHours(3), true);
        SuggestRunState State(SuggestRunStage stage, params SuggestProbe[] probes) => new(id, "A", stage, 0, null, probes, null, request);

        SuggestStopPolicy.Decide(null, true).ShouldBe(SuggestStopChoice.Discard);
        SuggestStopPolicy.Decide(State(SuggestRunStage.Waiting), true).ShouldBe(SuggestStopChoice.Discard);
        SuggestStopPolicy.Decide(State(SuggestRunStage.Running), true).ShouldBe(SuggestStopChoice.Discard);
        SuggestStopPolicy.Decide(State(SuggestRunStage.Running, probe), false).ShouldBe(SuggestStopChoice.Keep);
        SuggestStopPolicy.Decide(State(SuggestRunStage.Running, probe), true).ShouldBe(SuggestStopChoice.Ask);
    }

    [Fact]
    public async Task One_after_the_other_the_analysis_waits_for_the_film_being_encoded_and_the_next_film_waits_for_the_analysis()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        var c = Film("C (2003)", "C", 2003);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id, c.Id], []), Ct);
        var (ea, eb, ec) = (_entries.Entries[0], _entries.Entries[1], _entries.Entries[2]);
        var queue = _services.GetRequiredService<TranscodeQueueRunner>();
        var analysis = _services.GetRequiredService<TranscodeSuggestRunner>();
        _services.GetRequiredService<TranscodeWorkCoordinator>().Mode = HeavyWorkMode.OneAfterTheOther;
        var queueWaited = false;
        queue.Changed += (_, snapshot) => queueWaited |= snapshot.Stage == TranscodeQueueRunner.WaitingForAnalysisStage;
        var encodesBeforeTheSuggestion = -1;
        analysis.SuggestionRecorded += (_, _) => encodesBeforeTheSuggestion = _transcoder.Started;
        _transcoder.Hold = new TaskCompletionSource();

        queue.Start();
        await WaitUntilAsync(() => ea.State == TranscodeState.Running);
        analysis.Enqueue([new SuggestRequest(ec.Id, ec.Title, null, 95, false)]);
        await WaitUntilAsync(() => analysis.Snapshot.WaitsForEncode);
        await Task.Delay(300, Ct);
        _segments.Sources.ShouldBeEmpty();

        // A is finished: the analysis of C runs before B starts, then the queue goes on.
        _transcoder.Hold.SetResult();
        await WaitUntilAsync(() => !queue.IsRunning && !analysis.Snapshot.IsRunning, seconds: 20);

        ec.Suggestion.ShouldNotBeNull();
        encodesBeforeTheSuggestion.ShouldBe(1);
        queueWaited.ShouldBeTrue();
        new[] { ea, eb, ec }.ShouldAllBe(entry => entry.State == TranscodeState.Completed);
    }

    [Fact]
    public async Task Together_the_analysis_runs_while_a_film_is_encoded()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        var (ea, eb) = (_entries.Entries[0], _entries.Entries[1]);
        var queue = _services.GetRequiredService<TranscodeQueueRunner>();
        var analysis = _services.GetRequiredService<TranscodeSuggestRunner>();
        _services.GetRequiredService<TranscodeWorkCoordinator>().Mode.ShouldBe(HeavyWorkMode.Together);
        _transcoder.Hold = new TaskCompletionSource();

        queue.Start();
        await WaitUntilAsync(() => ea.State == TranscodeState.Running);
        analysis.Enqueue([new SuggestRequest(eb.Id, eb.Title, null, 95, false)]);
        await WaitUntilAsync(() => eb.Suggestion is not null);

        analysis.Snapshot.WaitsForEncode.ShouldBeFalse();
        ea.State.ShouldBe(TranscodeState.Running);
        _transcoder.Hold.SetResult();
        await WaitUntilAsync(() => !queue.IsRunning, seconds: 20);
    }

    [Fact]
    public async Task Accepting_when_ready_the_queue_encodes_the_accepted_waits_for_the_analysis_accepts_its_suggestion_and_leaves_the_rest()
    {
        // 55 clips accepted, 11 still in the analysis line — Start queue now, the rest accepted when ready.
        var (ea, eb, ec) = await ThreeFilmsAsync();
        var queue = _services.GetRequiredService<TranscodeQueueRunner>();
        var analysis = _services.GetRequiredService<TranscodeSuggestRunner>();
        await AnalyseAsync(analysis, ea);
        await Handler<AcceptSuggestionsHandler>().HandleAsync(new AcceptSuggestionsCommand([ea.Id]), Ct);
        _segments.Hold = new TaskCompletionSource();
        analysis.Enqueue([new SuggestRequest(eb.Id, eb.Title, null, 95, false)]);
        await WaitUntilAsync(() => analysis.Snapshot.Current?.Id == eb.Id);

        queue.Start(UnacceptedEntries.AcceptWhenReady);
        await WaitUntilAsync(() => ea.State == TranscodeState.Completed && queue.Snapshot.Stage == TranscodeQueueRunner.WaitingForAnalysisStage);

        // B is being analysed: never started before its analysis ended (it failed as "its encode started" before).
        eb.State.ShouldBe(TranscodeState.Queued);
        queue.IsRunning.ShouldBeTrue();
        queue.Snapshot.Run.ShouldNotBeNull().Left.ShouldBe(1);

        _segments.Hold.SetResult();
        await WaitUntilAsync(() => !queue.IsRunning, seconds: 20);

        eb.State.ShouldBe(TranscodeState.Completed);
        eb.Settings.Quality.ShouldBe(eb.Suggestion.ShouldNotBeNull().Best.Crf);
        eb.Settings.Goal.ShouldBe(TranscodeGoal.QualityTarget);
        ec.State.ShouldBe(TranscodeState.Queued);
        ec.Settings.Quality.ShouldBe(21);
        queue.LastRun.ShouldNotBeNull().Left.ShouldBe(1);
        _transcoder.Started.ShouldBe(2);
    }

    [Fact]
    public async Task Only_accepted_entries_are_encoded_when_the_user_chose_so_and_a_ready_suggestion_waits_for_him()
    {
        var (ea, eb, ec) = await ThreeFilmsAsync();
        var queue = _services.GetRequiredService<TranscodeQueueRunner>();
        var analysis = _services.GetRequiredService<TranscodeSuggestRunner>();
        await AnalyseAsync(analysis, ea, eb);
        await Handler<AcceptSuggestionsHandler>().HandleAsync(new AcceptSuggestionsCommand([ea.Id]), Ct);

        queue.Start(UnacceptedEntries.OnlyAccepted);
        await WaitUntilAsync(() => !queue.IsRunning, seconds: 20);

        ea.State.ShouldBe(TranscodeState.Completed);
        (eb.State, eb.SuggestionStatus, eb.Settings.Quality).ShouldBe((TranscodeState.Queued, SuggestionStatus.Open, 21));
        ec.State.ShouldBe(TranscodeState.Queued);
        queue.LastRun.ShouldNotBeNull().Left.ShouldBe(2);
    }

    [Fact]
    public async Task Encoding_all_an_entry_in_the_analysis_line_still_waits_for_its_analysis_and_keeps_its_own_settings()
    {
        var (ea, eb, _) = await ThreeFilmsAsync();
        var queue = _services.GetRequiredService<TranscodeQueueRunner>();
        var analysis = _services.GetRequiredService<TranscodeSuggestRunner>();
        _segments.Hold = new TaskCompletionSource();
        analysis.Enqueue([new SuggestRequest(eb.Id, eb.Title, null, 95, false)]);
        await WaitUntilAsync(() => analysis.Snapshot.Current?.Id == eb.Id);

        queue.Start();
        await WaitUntilAsync(() => ea.State == TranscodeState.Completed && queue.Snapshot.Stage == TranscodeQueueRunner.WaitingForAnalysisStage);
        eb.State.ShouldBe(TranscodeState.Queued);

        _segments.Hold.SetResult();
        await WaitUntilAsync(() => !queue.IsRunning, seconds: 20);

        eb.Suggestion.ShouldNotBeNull();
        (eb.State, eb.Settings.Quality).ShouldBe((TranscodeState.Completed, 21));
        analysis.Snapshot.Of(eb.Id).ShouldBeNull();
    }

    private async Task<(TranscodeEntry A, TranscodeEntry B, TranscodeEntry C)> ThreeFilmsAsync()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        var c = Film("C (2003)", "C", 2003);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id, c.Id], []), Ct);
        return (_entries.Entries[0], _entries.Entries[1], _entries.Entries[2]);
    }

    private static async Task AnalyseAsync(TranscodeSuggestRunner analysis, params TranscodeEntry[] entries)
    {
        analysis.Enqueue([.. entries.Select(entry => new SuggestRequest(entry.Id, entry.Title, null, 95, false))]);
        await WaitUntilAsync(() => !analysis.Snapshot.IsRunning && entries.All(entry => entry.Suggestion is not null));
    }

    [Fact]
    public async Task With_both_encoders_the_smaller_file_at_the_target_wins_and_accepting_it_switches_the_encoder_and_the_name()
    {
        _settings.Current.Encode.SuggestEncoders = SuggestEncoders.Both;
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        var entry = _entries.Entries[0];
        entry.OutputPath.ShouldEndWith(" [x265].mkv");
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        // AV1 reaches 95 up to CRF 16 (≈ x265 20.2) at 0.8 × the bytes — smaller than x265's CRF 20.
        var suggestion = entry.Suggestion.ShouldNotBeNull();
        suggestion.TriedEncoders.ShouldBe([VideoEncoder.X265, VideoEncoder.SvtAv1]);
        suggestion.Settings.Encoder.ShouldBe(VideoEncoder.SvtAv1);
        suggestion.Best.Crf.ShouldBe(16);
        suggestion.Probes.ShouldAllBe(probe => probe.Crf >= 10 && probe.Crf <= 55);
        suggestion.BestOf(VideoEncoder.X265).ShouldNotBeNull().Probe.Crf.ShouldBe(20);
        // AV1 starts at x265's answer in its own scale (x265 20 ≈ AV1 16) and never goes below a CRF bigger than x265's file; between
        // 16 ✓ and 21 ✗ the line crosses 95 just above 16: 16 ✓, 21 ✗, 17 ✗ — three probes instead of five from CRF 18.
        suggestion.Results.Where(result => result.Encoder == VideoEncoder.SvtAv1).Select(result => result.Probe.Crf).ShouldBe([16, 21, 17]);
        _segments.Encoders.Distinct().ShouldBe([VideoEncoder.X265, VideoEncoder.SvtAv1]);
        entry.SuggestionStatus.ShouldBe(SuggestionStatus.Open);

        // The progress names the encoder; while x265 is searched, AV1's whole search is still counted.
        var progress = new ListProgress<SuggestProgress>();
        await Handler<AnalyseAndSuggestHandler>().HandleAsync(
            new AnalyseAndSuggestCommand(UpdateTranscodeEntryHandler.SourceOf(entry), entry.Settings, false, 95, entry.Id.ToString()), progress, Ct);
        progress.Values.ShouldContain(value => value.Encoder == VideoEncoder.SvtAv1);
        progress.Values.Where(value => value.Encoder == VideoEncoder.X265).ShouldAllBe(value => value.ProbesLikely > value.Probe);

        var accepted = await Handler<AcceptSuggestionsHandler>().HandleAsync(new AcceptSuggestionsCommand([entry.Id]), Ct);

        accepted.Accepted.ShouldBe([entry.Id]);
        (entry.Settings.Encoder, entry.Settings.Quality).ShouldBe((VideoEncoder.SvtAv1, 16));
        entry.OutputPath.ShouldEndWith(" [AV1].mkv");
        entry.SuggestionStatus.ShouldBe(SuggestionStatus.Accepted);

        // Back to x265 by hand: the name follows, the suggestion (both measured) stays open.
        await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(entry.Id, entry.Settings with { Encoder = VideoEncoder.X265, Quality = 20 }), Ct);
        entry.OutputPath.ShouldEndWith(" [x265].mkv");
        entry.SuggestionStatus.ShouldBe(SuggestionStatus.Open);
    }

    [Fact]
    public async Task A_film_where_av1_is_not_smaller_stays_x265_and_the_suggestion_names_av1s_result()
    {
        _settings.Current.Encode.SuggestEncoders = SuggestEncoders.Both;
        _segments.Av1SizeFactor = 1.3;
        _settings.Current.Encode.RequiredSavingPercent = 0;
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        var entry = _entries.Entries[0];
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        var suggestion = entry.Suggestion.ShouldNotBeNull();
        suggestion.Settings.Encoder.ShouldBe(VideoEncoder.X265);
        suggestion.Best.Crf.ShouldBe(20);
        suggestion.BestOf(VideoEncoder.SvtAv1).ShouldNotBeNull().Probe.Crf.ShouldBe(16);
        suggestion.IsBest(suggestion.BestOf(VideoEncoder.SvtAv1)!).ShouldBeFalse();
    }

    [Fact]
    public async Task Av1_only_searches_av1_from_the_x265_goal_and_quick_sync_only_itself()
    {
        _settings.Current.Encode.SuggestEncoders = SuggestEncoders.Av1;
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        var (ea, eb) = (_entries.Entries[0], _entries.Entries[1]);
        await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(eb.Id, eb.Settings with { Encoder = VideoEncoder.QuickSync, Quality = 18 }), Ct);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        runner.Enqueue([new SuggestRequest(ea.Id, ea.Title, null, 95, false), new SuggestRequest(eb.Id, eb.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        var av1 = ea.Suggestion.ShouldNotBeNull();
        av1.TriedEncoders.ShouldBe([VideoEncoder.SvtAv1]);
        av1.Results.ShouldAllBe(result => result.Encoder == VideoEncoder.SvtAv1);
        ea.SuggestionStatus.ShouldBe(SuggestionStatus.Open);
        eb.Suggestion.ShouldNotBeNull().TriedEncoders.ShouldBe([VideoEncoder.QuickSync]);
    }

    [Fact]
    public async Task The_samples_of_a_crf_run_at_once_by_the_rule_of_the_parts_once_the_first_one_was_measured_alone()
    {
        // one sample kept half the processor busy. 40 % → ⌈1 ÷ 0.4⌉ = 3 at once, like the parts of an encode.
        _segments.Share = 0.4;
        _segments.Delay = TimeSpan.FromMilliseconds(30);
        var entry = await QueuedAsync("A (2001)", "A", 2001);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();
        var progress = new ListProgress<SuggestProgress>();

        runner.Enqueue([new SuggestRequest(entry.Id, entry.Title, null, 95, true)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        entry.Suggestion.ShouldNotBeNull().Best.Crf.ShouldBe(20);
        _segments.RunningAtStart.Take(2).ShouldBe([1, 1]); // the first sample alone, measured
        _segments.RunningAtStart.Max().ShouldBe(3);
        await Handler<AnalyseAndSuggestHandler>().HandleAsync(
            new AnalyseAndSuggestCommand(UpdateTranscodeEntryHandler.SourceOf(entry), entry.Settings with { Preset = X265Preset.Medium }, true, 95, entry.Id.ToString()), progress, Ct);
        progress.Values.ShouldContain(value => value.SamplesRunning == 3 && value.LastSample == value.Sample + 2);
    }

    [Fact]
    public async Task The_users_setting_decides_the_samples_at_once_and_an_encode_beside_the_analysis_keeps_them_one_after_the_other()
    {
        _settings.Current.Encode.PartsAtOnce = 2;
        _segments.Delay = TimeSpan.FromMilliseconds(20);
        var a = await QueuedAsync("A (2001)", "A", 2001);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();

        runner.Enqueue([new SuggestRequest(a.Id, a.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        _segments.RunningAtStart.Take(2).ShouldBe([1, 2]);
        _segments.RunningAtStart.Max().ShouldBe(2);

        // A film is being encoded meanwhile (the user chose both together): it has the processor.
        var calls = _segments.Calls;
        _settings.Current.Encode.PartsAtOnce = 3;
        _services.GetRequiredService<TranscodeWorkCoordinator>().SetEncoding(true);
        await Handler<AnalyseAndSuggestHandler>().HandleAsync(
            new AnalyseAndSuggestCommand(UpdateTranscodeEntryHandler.SourceOf(a), a.Settings with { Preset = X265Preset.Medium }, false, 95, a.Id.ToString()), null, Ct);
        _segments.Calls.ShouldBeGreaterThan(calls);
        _segments.RunningAtStart.Skip(calls).ShouldAllBe(running => running == 1);
    }

    [Fact]
    public async Task A_stopped_analysis_continues_with_the_first_sample_not_measured_and_other_settings_are_measured_again()
    {
        // "if I stop it at sample 5, does it start from 5 or from 1?" — from where it stopped.
        var a = await QueuedAsync("A (2001)", "A", 2001);
        var b = await QueuedAsync("B (2002)", "B", 2002);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();
        runner.Enqueue([new SuggestRequest(b.Id, b.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        var whole = _segments.Calls;

        // A is stopped while its 7th sample runs (probe 2, sample 3 of 4): six samples are kept.
        _segments.OnCall = call => { if (call == whole + 7) { runner.CancelAll(); } };
        runner.Enqueue([new SuggestRequest(a.Id, a.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        a.Suggestion.ShouldBeNull();
        _segments.OnCall = null;
        var stopped = _segments.Calls;

        runner.Enqueue([new SuggestRequest(a.Id, a.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);

        (_segments.Calls - stopped).ShouldBe(whole - 6);
        a.Suggestion.ShouldNotBeNull().Best.Crf.ShouldBe(b.Suggestion.ShouldNotBeNull().Best.Crf);
        a.Suggestion.Results.Select(result => result.Probe).ShouldBe(b.Suggestion.Results.Select(result => result.Probe));

        // Once more with the same settings: every sample is used again; another preset measures everything again.
        var done = _segments.Calls;
        runner.Enqueue([new SuggestRequest(a.Id, a.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        _segments.Calls.ShouldBe(done);
        runner.Enqueue([new SuggestRequest(a.Id, a.Title, a.Settings with { Preset = X265Preset.Medium }, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        (_segments.Calls - done).ShouldBe(whole);
    }

    [Fact]
    public async Task The_weakest_sample_and_the_aim_from_the_verified_encodes_decide_what_reaches_the_target()
    {
        // One scene of the film is 4 VMAF weaker than the rest: the mean of the four samples is 1 lower, the weakest 4. Target 90: the mean
        // alone reaches it from CRF 25 down (91.2 − 1); a floor 1 below the target needs the weak scene at 89 — CRF 22 (93.6 − 4).
        _segments.WeakSceneDrop = 4;
        var entry = await QueuedAsync("A (2001)", "A", 2001);

        var mean = (await Analyse(entry, 90)).Value;
        _settings.Current.Encode.WeakestSampleMargin = 1;
        var floor = (await Analyse(entry, 90)).Value;

        mean.Best.Crf.ShouldBe(25);
        floor.Best.Crf.ShouldBe(22);
        floor.Point(VideoEncoder.X265, 23).ShouldNotBeNull().ReachesTarget.ShouldBeFalse();
        floor.Rules.ShouldNotBeNull().Floor.ShouldBe(89);
        floor.Best.LowestSample.ShouldBe(89.6, 0.01);

        // : x265 aims 0.5 higher (its verified encodes came out lower than their samples) — a mean of 90.5 needs CRF 24.
        _settings.Current.Encode.WeakestSampleMargin = 0;
        _settings.Current.Encode.CalibrateFromVerifications = true;
        var aimed = (await Analyse(entry, 90, new SuggestionTuning([new EncoderAim(VideoEncoder.X265, 0.5, 6)], 6, null, 0))).Value;

        aimed.Best.Crf.ShouldBe(24);
        aimed.Rules.ShouldNotBeNull().AimFor(VideoEncoder.X265).ShouldBe(90.5);
        aimed.Point(VideoEncoder.X265, 25).ShouldNotBeNull().ReachesTarget.ShouldBeFalse();
    }

    [Fact]
    public async Task Balancing_suggests_a_better_crf_while_the_quality_pays_for_its_size_and_keeps_the_smallest_as_the_other_point()
    {
        // The fake buys 4.8 VMAF per doubling of the file. Target 93: the smallest file at the target is CRF 22 (93.6).
        _settings.Current.Encode.BalancePerDoubling = 2;
        _settings.Current.Encode.BalanceCeilingAbove = 2;
        var entry = await QueuedAsync("A (2001)", "A", 2001);

        var two = (await Analyse(entry, 93)).Value;

        // Up to 95: 21 (94.4) is measured by the search already; 20 (95.2) would be above the ceiling.
        (two.Smallest.ShouldNotBeNull().Crf, two.Balanced.ShouldNotBeNull().Crf, two.Best.Crf, two.Settings.Quality).ShouldBe((22, 21, 21, 21));
        two.Alternative.ShouldNotBeNull().Probe.Crf.ShouldBe(22);
        two.ReachedTarget.ShouldBeTrue();

        // A ceiling of 3 (96): better CRFs the search never measured are measured (at most two more) up to 19 (96.0) and suggested.
        _settings.Current.Encode.BalanceCeilingAbove = 3;
        var three = (await Analyse(entry, 93)).Value;
        three.Best.Crf.ShouldBe(19);
        (three.Results.Count - two.Results.Count).ShouldBeInRange(1, BalancePolicy.MaximumProbes);
        three.Results.Skip(two.Results.Count).ShouldAllBe(result => result.Probe.Crf < 21);

        // The user wants the smallest file suggested: the balanced one is the other point.
        _settings.Current.Encode.SuggestChoice = SuggestChoice.Smallest;
        var smallest = (await Analyse(entry, 93)).Value;
        var other = smallest.Alternative.ShouldNotBeNull();
        (smallest.Best.Crf, other.Probe.Crf).ShouldBe((22, 19));

        // Choosing the other point counts as accepted with it; the entry's own CRF (21 — the search starts there) does not.
        await RecordAsync(entry, smallest);
        entry.SuggestionStatus.ShouldBe(SuggestionStatus.Open);
        var chosen = await Handler<UpdateTranscodeEntryHandler>().HandleAsync(
            new UpdateTranscodeEntryCommand(entry.Id, SuggestionPolicy.Apply(entry.Settings, smallest, other), "test", new SuggestPoint(VideoEncoder.X265, other.Probe.Crf)), Ct);
        chosen.IsSuccess.ShouldBeTrue();
        (entry.Settings.Quality, entry.SuggestionStatus).ShouldBe((19, SuggestionStatus.Accepted));
        TranscodeQueueRun.ExpectedTime(smallest, 1, entry.Settings).ShouldBe(other.ExpectedTime);
    }

    [Fact]
    public async Task Each_encoder_is_balanced_and_the_one_whose_film_gets_the_most_quality_for_its_size_is_suggested()
    {
        // AV1 buys half x265's VMAF per CRF (2.4 per doubling of the file against 4.8) at 2.6 × the bytes: at the target 93 its file is
        // smaller, at the ceiling 95 x265's — like a real film (at the target AV1 34 1.05 GB against x265 27 1.10 GB; the user took x265 23).
        _settings.Current.Encode.SuggestEncoders = SuggestEncoders.Both;
        _settings.Current.Encode.RequiredSavingPercent = 0;
        _settings.Current.Encode.BalancePerDoubling = 2;
        _settings.Current.Encode.BalanceCeilingAbove = 2;
        _segments.Av1VmafSlope = 0.5;
        _segments.Av1SizeFactor = 2.6;
        var entry = await QueuedAsync("A (2001)", "A", 2001);

        var suggestion = (await Analyse(entry, 93)).Value;

        var av1AtTarget = suggestion.BestOf(VideoEncoder.SvtAv1).ShouldNotBeNull();
        suggestion.BestOf(VideoEncoder.X265).ShouldNotBeNull().ExpectedBytes.ShouldBeGreaterThan(av1AtTarget.ExpectedBytes);
        suggestion.Settings.Encoder.ShouldBe(VideoEncoder.X265);
        (suggestion.Smallest.ShouldNotBeNull().Crf, suggestion.Best.Crf).ShouldBe((22, 21));
        var av1 = suggestion.BalancedOf(VideoEncoder.SvtAv1).ShouldNotBeNull();
        av1.Probe.Crf.ShouldBeLessThan(av1AtTarget.Probe.Crf);
        suggestion.BalancedPoints.ShouldBe([new SuggestPoint(VideoEncoder.SvtAv1, av1.Probe.Crf), new SuggestPoint(VideoEncoder.X265, 21)], ignoreOrder: true);
        BalancePolicy.Choose([av1, suggestion.BestResult!], suggestion.Rules!).ShouldBe(suggestion.BestResult);
        suggestion.Rules!.FilmCeiling.ShouldBeTrue();

        // The user wants the smallest file: the smaller file at the target wins as before, only its own balanced point is measured.
        _settings.Current.Encode.SuggestChoice = SuggestChoice.Smallest;
        var smallest = (await Analyse(entry, 93)).Value;
        (smallest.Settings.Encoder, smallest.Best.Crf).ShouldBe((VideoEncoder.SvtAv1, av1AtTarget.Probe.Crf));
        smallest.BalancedPoints.ShouldBeNull();
    }

    [Fact]
    public async Task The_finished_encodes_teach_the_aim_and_the_users_choices_teach_the_balanced_threshold()
    {
        // Six verified x265 encodes came out 0.4 below what their samples promised at the encoded CRF 23 → aim +0.4; three of them were
        // analysed by the current rules and encoded at 23 — he paid 2.46 per doubling from 26 (20 was above the ceiling) → about 2.21.
        var rules = new SuggestRules(95, 3, 2, 2, SuggestChoice.Balanced);
        for (var i = 0; i < 6; i++)
        {
            _entries.Add(FinishedEncode($"F{i}", 96.8 - 0.4, i < 3 ? rules : null));
        }

        var tuning = await Handler<GetSuggestionTuningHandler>().HandleAsync(Ct);

        tuning.Aims.Single(aim => aim.Encoder == VideoEncoder.X265).ShouldBe(new EncoderAim(VideoEncoder.X265, 0.4, 6));
        tuning.VerifiedEncodes.ShouldBe(6);
        (tuning.LearnedPerDoubling, tuning.Choices).ShouldBe(((double?)2.21, 3));
        var next = tuning.RulesFor(95, new Settings.EncodeSettings());
        next.AimFor(VideoEncoder.X265).ShouldBe(95.4, 0.001);
        (next.PerDoubling, next.LearnedFrom).ShouldBe((2.21, 3));
        var off = tuning.RulesFor(95, new Settings.EncodeSettings { CalibrateFromVerifications = false, LearnFromChoices = false });
        (off.AimFor(VideoEncoder.X265), off.PerDoubling, off.LearnedFrom).ShouldBe((95, 2, 0));

        // The user forgets their choices: only the encodes after that count.
        _settings.Current.Encode.LearnSinceUtc = _clock.UtcNow.AddMinutes(1);
        (await Handler<GetSuggestionTuningHandler>().HandleAsync(Ct)).Choices.ShouldBe(0);
    }

    private Task<Result<TranscodeSuggestion>> Analyse(TranscodeEntry entry, double target, SuggestionTuning? tuning = null) =>
        Handler<AnalyseAndSuggestHandler>().HandleAsync(
            new AnalyseAndSuggestCommand(UpdateTranscodeEntryHandler.SourceOf(entry), entry.Settings, false, target, entry.Id.ToString(), Tuning: tuning), null, Ct);

    private Task RecordAsync(TranscodeEntry entry, TranscodeSuggestion suggestion)
    {
        entry.RecordSuggestion(suggestion, _clock.UtcNow).IsSuccess.ShouldBeTrue();
        return Task.CompletedTask;
    }

    /// <summary>A finished x265 encode at CRF 23 of a film analysed like a real 1080p film, verified at <paramref name="verified"/>.</summary>
    private TranscodeEntry FinishedEncode(string title, double verified, SuggestRules? rules, EncodeSourceKind kind = EncodeSourceKind.Film, bool wholeSource = false)
    {
        (double Crf, double Vmaf, double Weakest, double Gb)[] measured = [(20, 97.7, 96.9, 3.67), (23, 96.8, 95.8, 2.25), (26, 95.5, 94.1, 1.56), (27, 94.9, 93.4, 1.43)];
        var settings = TranscodeSettings.Default with { Quality = 23, Goal = TranscodeGoal.QualityTarget };
        var results = measured.Select(point => new SuggestProbe(new CrfProbe(point.Crf, point.Vmaf, point.Weakest, point.Gb * 1e9 / 7200, 20), settings.Preset, false,
            (long)(point.Gb * 1e9), TimeSpan.FromHours(2), point.Vmaf >= 95)).ToList();
        var suggestion = new TranscodeSuggestion(settings, results[1].Probe, [.. results.Select(result => result.Probe)],
            new TranscodeEstimate(2_250_000_000, TimeSpan.FromHours(2), 20, settings.Preset, true, true), new SegmentMeasurement(20, results[1].Probe.BytesPerSecond, settings.Preset),
            true, TimeSpan.FromMinutes(20), results, 8_000_000_000, 95, true, _clock.UtcNow, 6_400_000_000, 1040, [VideoEncoder.X265], rules, results[2].Probe, results[1].Probe,
            WholeSource: wholeSource);
        var entry = TranscodeEntry.Queue(null, title, Path.Combine(_temp, title + ".mkv"), 8_000_000_000, _clock.UtcNow, "1080p", settings, Path.Combine(_temp, title + " [x265].mkv"),
            [], 1, _clock.UtcNow, kind).Value;
        entry.RecordSuggestion(suggestion, _clock.UtcNow).IsSuccess.ShouldBeTrue();
        entry.Start(Path.Combine(_temp, title + ".log"), _clock.UtcNow);
        entry.Complete(new TranscodeResult(2_250_000_000, TimeSpan.FromHours(2), 20, verified, verified - 1, HdrMode.Sdr, settings.Preset, "ffmpeg", [], []), _clock.UtcNow);
        return entry;
    }

    private async Task<TranscodeEntry> QueuedAsync(string folder, string title, int year)
    {
        var film = Film(folder, title, year);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([film.Id], []), Ct);
        return _entries.Entries.Single(entry => entry.MediaItemId == film.Id);
    }

    /// <summary>
    /// A segment encoder whose VMAF falls 0.8 per (x265) CRF step from 100 at CRF 14 and whose size halves every 6 CRF steps; AV1 is
    /// measured on its own scale (CRF 18 ≈ x265 21) at <see cref="Av1SizeFactor"/> × the bytes.
    /// </summary>
    private sealed class FakeSegmentEncoder : ISegmentEncoder
    {
        private readonly Lock _gate = new();
        private readonly List<string> _sources = [];
        private readonly List<(TimeSpan Start, TimeSpan Length)> _samples = [];
        private readonly List<VideoEncoder> _encoders = [];
        private readonly List<int> _runningAtStart = [];
        private int _running;

        public TaskCompletionSource? Hold { get; set; }

        /// <summary>Completes when the first sample waits at <see cref="Hold"/>.</summary>
        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets or sets how long every sample takes (so that samples at once overlap).</summary>
        public TimeSpan Delay { get; set; }

        /// <summary>Gets or sets the share of the processors a sample reports (none: the app keeps one sample at a time).</summary>
        public double? Share { get; set; }

        /// <summary>Gets or sets how much weaker the samples from the 90th minute on are (one weak scene of the four quick samples).</summary>
        public double WeakSceneDrop { get; set; }

        /// <summary>Gets or sets what happens when a sample starts (its number from 1), before it can be stopped.</summary>
        public Action<int>? OnCall { get; set; }

        /// <summary>Gets how many samples ran when each one started (itself included).</summary>
        public IReadOnlyList<int> RunningAtStart
        {
            get
            {
                lock (_gate)
                {
                    return [.. _runningAtStart];
                }
            }
        }

        public int Calls
        {
            get
            {
                lock (_gate)
                {
                    return _runningAtStart.Count;
                }
            }
        }

        public double Av1SizeFactor { get; set; } = 0.8;

        /// <summary>
        /// Gets or sets how much denser the original is in the samples than in the whole film (1: the film's average — the projection is the
        /// samples' own bytes per second; 1.25: the samples sit in busier scenes, so the film is smaller than they say).
        /// </summary>
        public double ReferenceDensity { get; set; } = 1;

        /// <summary>Gets or sets a value indicating whether cutting the original's segment fails.</summary>
        public bool CutFails { get; set; }

        public Task<Result<long>> ReferenceBytesAsync(TranscodePlan plan, SegmentRequest request, CancellationToken cancellationToken)
        {
            if (CutFails)
            {
                return Task.FromResult(Result.Failure<long>(new Error("Transcode.SegmentCutFailed", "The segment could not be cut: test")));
            }

            var duration = plan.Source.Duration.TotalSeconds;
            return Task.FromResult(Result.Success(duration > 0
                ? (long)Math.Round(FileSizePolicy.SourceVideoBytes(plan.Source) * request.Length.TotalSeconds / duration * ReferenceDensity)
                : 0L));
        }

        /// <summary>Gets or sets how much of x265's VMAF per CRF step AV1 loses (below 1: AV1 buys less quality per doubling of the file).</summary>
        public double Av1VmafSlope { get; set; } = 1;

        public IReadOnlyList<VideoEncoder> Encoders
        {
            get
            {
                lock (_gate)
                {
                    return [.. _encoders];
                }
            }
        }

        /// <summary>Gets where each sample started and how long it was.</summary>
        public IReadOnlyList<(TimeSpan Start, TimeSpan Length)> Samples
        {
            get
            {
                lock (_gate)
                {
                    return [.. _samples];
                }
            }
        }

        public IReadOnlyList<string> Sources
        {
            get
            {
                lock (_gate)
                {
                    return [.. _sources];
                }
            }
        }

        public async Task<Result<SegmentTry>> EncodeAsync(TranscodePlan plan, SegmentRequest request, int number, IProgress<TranscodeProgress>? progress, CancellationToken cancellationToken)
        {
            int call;
            lock (_gate)
            {
                _samples.Add((request.Start, request.Length));
                _sources.Add(plan.Source.Path);
                _encoders.Add(plan.Settings.Encoder);
                _runningAtStart.Add(++_running);
                call = _runningAtStart.Count;
            }

            try
            {
                OnCall?.Invoke(call);
                cancellationToken.ThrowIfCancellationRequested();
                if (Hold is { } hold)
                {
                    Held.TrySetResult();
                    await hold.Task.WaitAsync(cancellationToken);
                }

                if (Delay > TimeSpan.Zero)
                {
                    await Task.Delay(Delay, cancellationToken);
                }

                var crf = QualityPolicy.ToX265Crf(plan.Settings.Quality, plan.Settings.Encoder);
                var slope = plan.Settings.Encoder == VideoEncoder.SvtAv1 ? Av1VmafSlope : 1;
                var vmaf = 100 - ((crf - 14) * 0.8 * slope) - (request.Start >= TimeSpan.FromMinutes(90) ? WeakSceneDrop : 0);
                var bytes = (long)(10_000_000 * Math.Pow(2, -(crf - 14) / 6) * (plan.Settings.Encoder == VideoEncoder.SvtAv1 ? Av1SizeFactor : 1));
                return Result.Success(new SegmentTry(number, plan.Settings, request.Start, request.Length, 20_000_000, bytes, TimeSpan.FromSeconds(10), 24, 240, vmaf,
                    vmaf - 2, [], Path.Combine(request.WorkFolder, "ref.mkv"), Path.Combine(request.WorkFolder, $"{number}.mkv"), false)
                {
                    ProcessorShare = Share,
                });
            }
            finally
            {
                lock (_gate)
                {
                    _running--;
                }
            }
        }

        public string SampleKey(TranscodePlan plan, SegmentRequest request) =>
            string.Join('|', plan.Source.Path, plan.Settings.Encoder, plan.Settings.Preset, plan.Settings.Quality.ToString(System.Globalization.CultureInfo.InvariantCulture),
                request.Start.Ticks, request.Length.Ticks);

        public Task<Result<CompareFrames>> ExtractFramesAsync(SegmentTry segmentTry, int frameIndex, bool withDifference, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<CompareFrames>> ExtractFilmFramesAsync(FilmCompare film, long frameIndex, bool withDifference, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>The measured samples of each film in memory.</summary>
    private sealed class FakeSampleStore : ISuggestSampleStore
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, Dictionary<string, MeasuredSample>> _folders = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyDictionary<string, MeasuredSample>> LoadAsync(string folder, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                IReadOnlyDictionary<string, MeasuredSample> samples = _folders.TryGetValue(folder, out var kept) ? new Dictionary<string, MeasuredSample>(kept) : [];
                return Task.FromResult(samples);
            }
        }

        public Task SaveAsync(string folder, IReadOnlyCollection<MeasuredSample> samples, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _folders[folder] = samples.ToDictionary(sample => sample.Key);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Collects reported values at once (no synchronisation context).</summary>
    /// <typeparam name="T">The value type.</typeparam>
    private sealed class ListProgress<T> : IProgress<T>
    {
        private readonly Lock _gate = new();
        private readonly List<T> _values = [];

        public IReadOnlyList<T> Values
        {
            get
            {
                lock (_gate)
                {
                    return [.. _values];
                }
            }
        }

        public void Report(T value)
        {
            lock (_gate)
            {
                _values.Add(value);
            }
        }
    }
}
