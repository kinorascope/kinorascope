using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Re-encoding queue: queuing, changes, order and the runner over in-memory fakes and temp files.</summary>
public sealed partial class TranscodeHandlerTests : IAsyncDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-tq-{Guid.NewGuid():N}");
    private readonly FakeStore _store = new();
    private readonly FakeClock _clock = new();
    private readonly FakeSettings _settings = new();
    private readonly FakeGuard _guard = new();
    private readonly FakeTranscodeEntries _entries = new();
    private readonly FakeTranscodeProbe _probe = new();
    private readonly FakeTranscoder _transcoder = new();
    private readonly FakePipelineGate _gate = new();
    private readonly FakeSegmentEncoder _segments = new();
    private readonly FakeSampleStore _samples = new();
    private readonly FakeVerifier _verifier = new();
    private readonly FakeTempFiles _tempFiles = new();
    private readonly FakeExclusions _exclusions = new();
    private readonly ServiceProvider _services;
    private readonly Library _library;

    public TranscodeHandlerTests()
    {
        Directory.CreateDirectory(_temp);
        _library = Library.Create("Movies HD", Path.Combine(_temp, "Movies HD"), LibraryKind.Movies, ScoringProfile.HighDefinition, _clock.UtcNow);
        _store.Libraries.Add(_library);
        _guard.SetLibraryRoots([_library.RootPath]);
        _settings.Current.Encode.Folder = Path.Combine(_temp, "Encodes");

        // The analysis tests measure x265 alone unless they try both encoders, and choose the smallest file at the mean
        // target unless they test the current rules (the weakest sample, balancing, calibration, the user's choices).
        _settings.Current.Encode.SuggestEncoders = SuggestEncoders.X265;
        _settings.Current.Encode.WeakestSampleMargin = 0;
        _settings.Current.Encode.BalancePerDoubling = 0;
        _settings.Current.Encode.CalibrateFromVerifications = false;
        _settings.Current.Encode.LearnFromChoices = false;

        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddKinorascopeApplication();
        services.AddSingleton<IUnitOfWork>(_store);
        services.AddSingleton<ILibraryRepository>(_store);
        services.AddSingleton<IMediaItemRepository>(_store);
        services.AddSingleton<IClock>(_clock);
        services.AddSingleton<IDataFolder>(new FakeDataFolder());
        services.AddSingleton<IReadOnlyLibraryGuard>(_guard);
        services.AddSingleton<ISettingsStore>(_settings);
        services.AddSingleton<ITranscodeEntryRepository>(_entries);
        services.AddSingleton<ITranscodeSourceProbe>(_probe);
        services.AddSingleton<IHelperToolCatalog>(new FakeHelperTools());
        services.AddSingleton<ITranscoder>(_transcoder);
        services.AddSingleton<ITranscodeVerifier>(_verifier);
        services.AddSingleton<ITempFileStore>(_tempFiles);
        services.AddSingleton<IJobPipelineGate>(_gate);
        services.AddSingleton<ISegmentEncoder>(_segments);
        services.AddSingleton<ISuggestSampleStore>(_samples);
        services.AddSingleton<IEncodeExclusionRepository>(_exclusions);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _services.GetRequiredService<TranscodeQueueRunner>().ShutdownAsync();
        await _services.GetRequiredService<TranscodeSuggestRunner>().ShutdownAsync();
        await _services.DisposeAsync();
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private T Handler<T>()
        where T : notnull => _services.CreateScope().ServiceProvider.GetRequiredService<T>();

    private MediaItem Film(string folder, string title, int year)
    {
        var relative = Path.Combine(folder, $"{title} ({year}).mkv");
        var path = Path.Combine(_library.RootPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[1024]);
        var item = MediaItem.Discover(_library.Id, new MediaItemCandidate(MediaItemKind.Movie, relative, folder,
            new TitleInfo(title, year, null, null, folder, title, true), null, [new CandidatePart(new ScannedFile(relative, 1024, _clock.UtcNow), 1)], [], null), _clock.UtcNow);
        _store.Items.Add(item);
        return item;
    }

    [Fact]
    public async Task A_catalogue_film_is_queued_with_its_source_name_and_suffix_in_a_folder_named_like_its_own()
    {
        var item = Film(@"Heroverse\Skyward Covenant (2012)", "Skyward Covenant", 2012);

        var result = await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([item.Id], []), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Problems.ShouldBeEmpty();
        var entry = _entries.Entries.ShouldHaveSingleItem();
        entry.MediaItemId.ShouldBe(item.Id);
        entry.Title.ShouldBe("Skyward Covenant (2012)");
        entry.OutputPath.ShouldBe(Path.Combine(_temp, "Encodes", "Heroverse", "Skyward Covenant (2012)", "Skyward Covenant (2012) [x265].mkv"));
        entry.Settings.Quality.ShouldBe(21);
        entry.Settings.Audio.ShouldBe(AudioHandling.ConvertLarge);
        entry.Position.ShouldBe(1);
        entry.SourceSummary.ShouldContain("1080p");
        entry.Notes.ShouldContain(note => note.Contains("Atmos", StringComparison.Ordinal));

        // The same source is not queued twice.
        var again = await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([item.Id], []), Ct);
        again.Value.Added.ShouldBeEmpty();
        again.Value.Problems.ShouldHaveSingleItem().ShouldContain("already in the queue");
    }

    [Fact]
    public async Task Without_an_encode_folder_or_with_one_inside_a_library_nothing_is_queued()
    {
        var item = Film("Redline Hollow (2023)", "Redline Hollow", 2023);
        _settings.Current.Encode.Folder = null;
        (await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([item.Id], []), Ct)).Error!.Code.ShouldBe("Transcode.NoEncodeFolder");

        _settings.Current.Encode.Folder = Path.Combine(_library.RootPath, "Encodes");
        (await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([item.Id], []), Ct)).Error!.Code.ShouldBe("Transcode.FolderInLibrary");

        _settings.Current.Encode.Folder = new FakeDataFolder().FramesRoot;
        (await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([item.Id], []), Ct)).Error!.Code.ShouldBe("Transcode.FolderInDataStore");
        _entries.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Dropped_files_are_linked_to_their_catalogue_item_and_outside_files_are_queued_alone()
    {
        var item = Film("Redline Hollow (2023)", "Redline Hollow", 2023);
        var outside = Path.Combine(_temp, "Downloads", "home video.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        await File.WriteAllBytesAsync(outside, new byte[10], Ct);
        _probe.Refuse = path => path.EndsWith("broken.mkv", StringComparison.Ordinal);

        var result = await Handler<AddToTranscodeQueueHandler>().HandleAsync(
            new AddToTranscodeQueueCommand([], [Path.Combine(_library.RootPath, "Redline Hollow (2023)", "Redline Hollow (2023).mkv"), outside, Path.Combine(_temp, "missing.mkv")]), Ct);

        result.Value.Added.Count.ShouldBe(2);
        result.Value.Problems.ShouldHaveSingleItem().ShouldContain("does not exist");
        _entries.Entries[0].MediaItemId.ShouldBe(item.Id);
        _entries.Entries[0].Title.ShouldBe("Redline Hollow (2023)");
        _entries.Entries[1].MediaItemId.ShouldBeNull();
        _entries.Entries[1].OutputPath.ShouldBe(Path.Combine(_temp, "Encodes", "Downloads", "home video [x265].mkv"));
    }

    [Fact]
    public async Task A_waiting_entry_can_be_changed_moved_and_removed()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        var c = Film("C (2003)", "C", 2003);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id, c.Id], []), Ct);
        var first = _entries.Entries[0];

        var changed = await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(first.Id, first.Settings with { Quality = 19, Preset = X265Preset.Slower }), Ct);
        changed.IsSuccess.ShouldBeTrue();
        first.Settings.Quality.ShouldBe(19);
        (await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(first.Id, first.Settings with { Quality = 70 }), Ct))
            .Error!.Code.ShouldBe("Transcode.InvalidQuality");

        await Handler<MoveTranscodeEntryHandler>().HandleAsync(new MoveTranscodeEntryCommand(first.Id, 2), Ct);
        _entries.Entries.OrderBy(e => e.Position).Select(e => e.Title).ShouldBe(["B (2002)", "C (2003)", "A (2001)"]);

        (await Handler<RemoveTranscodeEntriesHandler>().HandleAsync(new RemoveTranscodeEntriesCommand([first.Id]), Ct)).ShouldBe(1);
        _entries.Entries.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_waiting_film_keeps_what_its_plan_does_with_each_track_and_one_queued_before_is_planned_once()
    {
        // The row named only the rule's conversion target (AC-3 640k), also for a film whose only track is copied.
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        var entry = _entries.Entries.ShouldHaveSingleItem();

        // Lossless TrueHD converted, a small AC-3 copied, the subtitles copied.
        var planned = entry.PlannedTracks.ShouldNotBeNull();
        planned.Select(track => (track.Index, track.Action)).ShouldBe([(1, TrackAction.Convert), (2, TrackAction.Copy), (3, TrackAction.Copy)]);
        (planned[0].Profile, planned[0].TargetCodec, planned[0].TargetChannels, planned[0].TargetKbps).ShouldBe(("Dolby TrueHD + Dolby Atmos", AudioCodec.Ac3, 6, 640));
        (planned[1].TargetCodec, planned[1].TargetKbps).ShouldBe((null, null));

        // A saved change plans them again: every track kept as it is, the second sound track unticked.
        await Handler<UpdateTranscodeEntryHandler>().HandleAsync(new UpdateTranscodeEntryCommand(entry.Id,
            entry.Settings with { Audio = AudioHandling.KeepAll, TrackChoices = [new TrackChoice(2, TrackAction.Drop)] }), Ct);
        entry.PlannedTracks!.Select(track => (track.Index, track.Action)).ShouldBe([(1, TrackAction.Copy), (2, TrackAction.Drop), (3, TrackAction.Copy)]);

        // A film queued before the plan's tracks were kept gets them once; a finished one never.
        var older = TranscodeEntry.Queue(b.Id, "B (2002)", Path.Combine(_library.RootPath, "B (2002)", "B (2002).mkv"), 6_000_000_000, _clock.UtcNow, "1080p",
            TranscodeSettings.Default, Path.Combine(_temp, "Encodes", "B (2002) [x265].mkv"), [], 2, _clock.UtcNow).Value;
        _entries.Add(older);
        older.PlannedTracks.ShouldBeNull();
        (await Handler<PlanWaitingTracksHandler>().HandleAsync(Ct)).ShouldBe(1);
        older.PlannedTracks.ShouldNotBeNull().Count.ShouldBe(3);
        (await Handler<PlanWaitingTracksHandler>().HandleAsync(Ct)).ShouldBe(0);
    }

    [Fact]
    public async Task The_runner_encodes_verifies_and_records_each_entry_and_pauses_the_analysis_meanwhile()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        _transcoder.Fail = plan => plan.Source.Path.Contains("B (2002)", StringComparison.Ordinal) ? "FFmpeg failed (exit code 1): out of disk space" : null;
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();

        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);

        var done = _entries.Entries.Single(e => e.Title == "A (2001)");
        done.State.ShouldBe(TranscodeState.Completed);
        done.Result.ShouldNotBeNull();
        done.Result.VmafMean.ShouldBe(95.5);
        done.Result.Checks.ShouldContain("duration ok");
        done.Result.OutputBytes.ShouldBe(4);
        done.Attempts.ShouldBe(1);
        var failed = _entries.Entries.Single(e => e.Title == "B (2002)");
        failed.State.ShouldBe(TranscodeState.Failed);
        failed.Error.ShouldNotBeNull().ShouldContain("out of disk space");
        _gate.TranscodeHolds.ShouldBe(1);
        runner.Snapshot.ShouldBe(TranscodeRunnerSnapshot.Idle);

        // A failed entry goes back to the end of the queue on request.
        (await Handler<RequeueTranscodeEntryHandler>().HandleAsync(new RequeueTranscodeEntryCommand(failed.Id), Ct)).IsSuccess.ShouldBeTrue();
        failed.State.ShouldBe(TranscodeState.Queued);
        (await Handler<GetTranscodeQueueHandler>().HandleAsync(Ct)).Recent.ShouldHaveSingleItem().Id.ShouldBe(done.Id);
        (await Handler<GetTranscodeHistoryHandler>().HandleAsync(a.Id, Ct)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_film_encoded_without_warnings_loses_its_test_segments_and_compare_frames_and_one_with_warnings_keeps_them()
    {
        // the finished films' test segments had grown to 3.6 GB in temp.
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        var clean = _entries.Entries.Single(e => e.Title == "A (2001)");
        var warned = _entries.Entries.Single(e => e.Title == "B (2002)");
        var leftover = new TempItem(@"T:\temp\encode-bench", TempItemKind.Other, null, 442, _clock.UtcNow.AddDays(-2));
        _tempFiles.Add([.. Temp(clean), .. Temp(warned), leftover]);
        _verifier.Warnings = plan => plan.Source.Path.Contains("B (2002)", StringComparison.Ordinal) ? ["VMAF only 81.9 (lowest sample 33.7)"] : [];
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();

        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);

        clean.State.ShouldBe(TranscodeState.Completed);
        warned.State.ShouldBe(TranscodeState.CompletedWithWarnings);
        _tempFiles.Removed.ShouldBe([$@"T:\temp\segments\{clean.Id}", $@"T:\temp\compare\{clean.Id}"]);
        _tempFiles.List().Count.ShouldBe(3); // the film with warnings keeps both; the leftover is left to a real clean-up

        // Settings → Encode: the user keeps them.
        var c = Film("C (2003)", "C", 2003);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([c.Id], []), Ct);
        var kept = _entries.Entries.Single(e => e.Title == "C (2003)");
        _tempFiles.Add(Temp(kept));
        _settings.Current.Encode.RemoveTempAfterCleanEncode = false;
        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);
        kept.State.ShouldBe(TranscodeState.Completed);
        _tempFiles.Removed.Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_encode_that_does_not_pass_the_picture_check_is_marked_named_at_the_end_and_can_be_queued_again()
    {
        // The user replaces originals by hand, so the warning must reach the file and the end of the run.
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        var good = _entries.Entries.Single(e => e.Title == "A (2001)");
        var bad = _entries.Entries.Single(e => e.Title == "B (2002)");
        var plainName = bad.OutputPath;
        _verifier.NotVerified = plan => plan.Source.Path.Contains("B (2002)", StringComparison.Ordinal) ? ["the pictures are not the original's at 0:10:00–0:15:00"] : [];
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();

        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);

        good.IsNotVerified.ShouldBeFalse();
        good.State.ShouldBe(TranscodeState.Completed);
        bad.IsNotVerified.ShouldBeTrue();
        bad.State.ShouldBe(TranscodeState.CompletedWithWarnings);
        bad.OutputPath.ShouldBe(OutputNamingPolicy.NotVerifiedPath(plainName));
        var marked = bad.OutputPath;
        File.Exists(marked).ShouldBeTrue();
        File.Exists(plainName).ShouldBeFalse();
        runner.LastRun.ShouldNotBeNull().NotVerified.ShouldBe(["B (2002)"]);

        (await Handler<RequeueTranscodeEntryHandler>().HandleAsync(new RequeueTranscodeEntryCommand(bad.Id), Ct)).IsSuccess.ShouldBeTrue();
        bad.State.ShouldBe(TranscodeState.Queued);
        bad.OutputPath.ShouldBe(plainName);

        _verifier.NotVerified = _ => [];
        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);
        bad.State.ShouldBe(TranscodeState.Completed);
        File.Exists(plainName).ShouldBeTrue();
        File.Exists(marked).ShouldBeTrue(); // the file that did not pass stays for the user
        runner.LastRun.ShouldNotBeNull().NotVerified.ShouldBeEmpty();
    }

    [Fact]
    public async Task Joined_parts_that_fail_their_check_finish_the_film_marked_and_the_user_keeps_the_file_or_encodes_it_again_in_one_piece()
    {
        // 2026-11-24: 12:43 h of parts were thrown away for 8 ms — the app no longer throws hours away; the user decides.
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        var kept = _entries.Entries.Single(e => e.Title == "A (2001)");
        var again = _entries.Entries.Single(e => e.Title == "B (2002)");
        var (keptPlain, againPlain) = (kept.OutputPath, again.OutputPath);
        const string Problem = "The joined video differs from the source: video frame 6,145 is at 256.092 s instead of 256.050 s";
        _transcoder.JoinProblem = _ => [Problem];
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();

        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);

        // Both films finished from their parts, marked, named at the end of the run.
        foreach (var entry in new[] { kept, again })
        {
            entry.IsNotVerified.ShouldBeTrue();
            entry.Result!.NotVerified.ShouldBe([Problem]);
            entry.Result.Warnings.ShouldContain(Problem);
            File.Exists(entry.OutputPath).ShouldBeTrue();
        }

        runner.LastRun.ShouldNotBeNull().NotVerified.ShouldBe(["A (2001)", "B (2002)"]);
        runner.LastFilm.ShouldNotBeNull().Steps.ShouldContain(row => row.State == EncodeStepState.Failed && row.Note == Problem);
        var marked = again.OutputPath;

        // 1. Keep: never over another file; then the plain name, the reason stays in the record.
        await File.WriteAllBytesAsync(keptPlain, [1], Ct);
        var refused = await Handler<KeepNotVerifiedHandler>().HandleAsync(new KeepNotVerifiedCommand(kept.Id), Ct);
        refused.Error!.Code.ShouldBe("Transcode.PlainNameTaken");
        kept.IsNotVerified.ShouldBeTrue();
        File.Delete(keptPlain);
        (await Handler<KeepNotVerifiedHandler>().HandleAsync(new KeepNotVerifiedCommand(kept.Id), Ct)).IsSuccess.ShouldBeTrue();
        kept.IsNotVerified.ShouldBeFalse();
        kept.State.ShouldBe(TranscodeState.CompletedWithWarnings);
        kept.OutputPath.ShouldBe(keptPlain);
        File.Exists(keptPlain).ShouldBeTrue();
        kept.Result!.Checks.ShouldContain(check => check.StartsWith("Kept by you although it did not pass the check", StringComparison.Ordinal) && check.Contains(Problem, StringComparison.Ordinal));
        (await Handler<KeepNotVerifiedHandler>().HandleAsync(new KeepNotVerifiedCommand(kept.Id), Ct)).IsFailure.ShouldBeTrue();

        // 2. Encode again in one piece: the plain name, the video in one piece; the marked file stays for the user.
        (await Handler<RequeueTranscodeEntryHandler>().HandleAsync(new RequeueTranscodeEntryCommand(again.Id, InOnePiece: true), Ct)).IsSuccess.ShouldBeTrue();
        again.State.ShouldBe(TranscodeState.Queued);
        again.Settings.InOnePiece.ShouldBeTrue();
        again.OutputPath.ShouldBe(againPlain);
        _transcoder.JoinProblem = _ => [];
        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);

        PartPolicy.OnePieceReason(_transcoder.Plans[^1]).ShouldNotBeNull().ShouldContain("you chose");
        again.State.ShouldBe(TranscodeState.Completed);
        File.Exists(againPlain).ShouldBeTrue();
        File.Exists(marked).ShouldBeTrue();
        (await Handler<RequeueTranscodeEntryHandler>().HandleAsync(new RequeueTranscodeEntryCommand(again.Id, InOnePiece: true), Ct)).IsFailure.ShouldBeTrue("only an encode that did not pass");
    }

    [Fact]
    public async Task The_temp_clean_up_lists_only_what_nothing_uses_and_removes_only_what_the_user_confirmed()
    {
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        _settings.Current.Encode.RemoveTempAfterCleanEncode = false;
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();
        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([b.Id], []), Ct);
        var done = _entries.Entries.Single(e => e.Title == "A (2001)");
        var waiting = _entries.Entries.Single(e => e.Title == "B (2002)");

        var doneSegments = Item(TempItemKind.TestSegments, "segments", done.Id.ToString(), 300);
        var doneParts = Item(TempItemKind.EncodeParts, "encode", done.Id.ToString().ToUpperInvariant(), 40); // keys compared ignoring case
        var waitingSegments = Item(TempItemKind.TestSegments, "segments", waiting.Id.ToString(), 200);
        var waitingParts = Item(TempItemKind.EncodeParts, "encode", waiting.Id.ToString(), 900);
        var gone = Item(TempItemKind.TestSegments, "segments", Guid.CreateVersion7().ToString(), 100);
        var old = new TempItem(@"T:\temp\encode-bench", TempItemKind.Other, null, 442, _clock.UtcNow.AddDays(-2));
        var fresh = new TempItem(@"T:\temp\0a1b2c", TempItemKind.Other, null, 7, _clock.UtcNow.AddMinutes(-5)); // a capture in progress
        _tempFiles.Add(doneSegments, doneParts, waitingSegments, waitingParts, gone, old, fresh);

        var view = await Handler<ListTempFilesHandler>().HandleAsync(Ct);

        view.TotalBytes.ShouldBe(1989);
        view.Removable.Select(removal => (removal.Item.Path, removal.Title, removal.Reason)).ShouldBe(
        [
            (doneSegments.Path, "A (2001)", TempRemovalReason.FilmEncoded),
            (doneParts.Path, "A (2001)", TempRemovalReason.FilmEncoded),
            (gone.Path, null, TempRemovalReason.EntryGone),
            (old.Path, null, TempRemovalReason.Leftover),
        ]);
        view.RemovableBytes.ShouldBe(882);

        // The user confirms a list without the gone entry; a path that may not go (a waiting film's segments) is never removed.
        var report = await Handler<CleanTempFilesHandler>().HandleAsync(new CleanTempFilesCommand([doneSegments.Path, doneParts.Path, old.Path, waitingSegments.Path]), Ct);

        report.ShouldBe(new TempCleanReport(3, 782));
        _tempFiles.Removed.ShouldBe([doneSegments.Path, doneParts.Path, old.Path]);
        _tempFiles.List().ShouldBe([waitingSegments, waitingParts, gone, fresh]);
    }

    private static TempItem[] Temp(TranscodeEntry entry) =>
    [
        Item(TempItemKind.TestSegments, "segments", entry.Id.ToString(), 300),
        Item(TempItemKind.CompareFrames, "compare", entry.Id.ToString(), 3),
    ];

    private static TempItem Item(TempItemKind kind, string folder, string key, long bytes) =>
        new($@"T:\temp\{folder}\{key}", kind, key, bytes, new DateTime(2026, 10, 18, 21, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task Cancelling_the_current_encode_marks_it_cancelled_and_the_queue_goes_on()
    {
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        _transcoder.Hold = new TaskCompletionSource();
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();
        var ended = _gate.TranscodeReleased;

        runner.Start();
        await ReachedAsync(_transcoder.Awaited.Task);
        runner.Pause();
        runner.Snapshot.IsPaused.ShouldBeTrue();
        _transcoder.Paused.ShouldBeTrue();
        runner.Resume();
        runner.CancelCurrent();
        await ReachedAsync(ended);

        _entries.Entries.Single().State.ShouldBe(TranscodeState.Cancelled);

        // The user cancelled: the parts kept for a later continuation go too (the app's own files).
        _transcoder.Discarded.ShouldHaveSingleItem().ShouldEndWith(_entries.Entries.Single().Id.ToString());
    }

    [Fact]
    public async Task The_snapshot_carries_the_films_checklist_parts_thrown_away_say_why_and_the_last_film_keeps_it()
    {
        // "Encoding 4.4 %" after 27 parts were thrown away read like the end of the encode.
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        const string Reason = "The joined video differs from the source: video frame 6,145 is at 256.042 s instead of 256.050 s";
        _transcoder.Steps = _ =>
        [
            new TranscodeProgress(1, 1, "Reading the source (every frame's time)", 0, 0, TimeSpan.Zero, 0) { Step = EncodeStep.ReadSource },
            new TranscodeProgress(1, 1, "Encoding the video in parts", 0, 0, TimeSpan.Zero, 0) { Step = EncodeStep.VideoInParts, Parts = 3 },
            new TranscodeProgress(1, 1, "Joining the video parts", 0, 0, TimeSpan.Zero, 0) { Step = EncodeStep.JoinParts },
            new TranscodeProgress(1, 1, "Encoding the video again in one piece", 0, 0, TimeSpan.Zero, 0)
            {
                Step = EncodeStep.VideoAgainInOnePiece,
                VideoDiscarded = true,
                StepNote = Reason,
            },
        ];
        _transcoder.Hold = new TaskCompletionSource();
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();

        runner.Start();
        await ReachedAsync(_transcoder.Awaited.Task);
        var steps = runner.Snapshot.Steps;
        steps[0].ShouldBe(new EncodeStepRow(EncodeStep.Prepare, EncodeStepState.Done) { StartedUtc = steps[0].StartedUtc, Took = steps[0].Took });
        steps.Single(row => row.Step == EncodeStep.VideoInParts).ShouldSatisfyAllConditions(
            row => row.State.ShouldBe(EncodeStepState.Discarded),
            row => row.Count.ShouldBe(3));
        steps.Single(row => row.Step == EncodeStep.JoinParts).Note.ShouldBe(Reason);
        steps.Single(row => row.Step == EncodeStep.VideoAgainInOnePiece).State.ShouldBe(EncodeStepState.Running);
        runner.Snapshot.Diagnostics.ShouldNotBeNull().OnePieceReason.ShouldNotBeNull().ShouldContain("discarded");
        runner.LastFilm.ShouldBeNull();

        _transcoder.Hold.SetResult();
        await WaitUntilAsync(() => !runner.IsRunning);
        runner.Snapshot.Steps.ShouldBeEmpty();
        var last = runner.LastFilm.ShouldNotBeNull();
        last.Title.ShouldBe("A (2001)");
        last.Steps.Single(row => row.Step == EncodeStep.VideoAgainInOnePiece).State.ShouldBe(EncodeStepState.Done);
        last.Steps.ShouldAllBe(row => row.State != EncodeStepState.Running && row.State != EncodeStepState.Waiting); // never reached → skipped
    }

    [Fact]
    public async Task The_snapshot_shows_the_films_place_in_the_whole_queue_and_the_last_run_its_outcome()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        var c = Film("C (2003)", "C", 2003);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        _transcoder.Hold = new TaskCompletionSource();
        _transcoder.Fail = plan => plan.Source.Path.Contains("B (2002)", StringComparison.Ordinal) ? "FFmpeg failed (exit code 1)" : null;
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();

        runner.Start();
        await WaitUntilAsync(() => runner.Snapshot.CurrentId is not null && _transcoder.Started > 0);
        runner.Snapshot.Place.ShouldBe((1, 2));
        runner.Snapshot.Run.ShouldNotBeNull().WaitingWithoutEstimate.ShouldBe(1); // never analysed: no expected time

        // The user adds a film while the queue runs: "film 1 of 3".
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([c.Id], []), Ct);
        await runner.RefreshWaitingAsync(Ct);
        runner.Snapshot.Place.ShouldBe((1, 3));

        _transcoder.Hold.SetResult();
        await WaitUntilAsync(() => !runner.IsRunning);
        runner.Snapshot.Run.ShouldBeNull();
        var last = runner.LastRun.ShouldNotBeNull();
        (last.Encoded, last.Failed, last.Waiting).ShouldBe((2, 1, 0));
        last.EndedUtc.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(last.StartedUtc);
        last.FilmTimes.Count.ShouldBe(2, "each encoded film keeps its time; a failed one does not");
        last.FilmStartedUtc.ShouldBeNull();
    }

    [Fact]
    public void The_queue_keeps_each_encoded_films_time_and_their_average()
    {
        // how long the whole queue takes and how long per film.
        var start = new DateTime(2026, 10, 21, 21, 0, 0, DateTimeKind.Utc);
        var run = new TranscodeQueueRun(start, null, 0, 0, 3, TimeSpan.Zero, 0)
            .StartFilm(start).FinishFilm(true, start.AddMinutes(95))
            .StartFilm(start.AddMinutes(95)).FinishFilm(false, start.AddMinutes(96))
            .StartFilm(start.AddMinutes(96)).FinishFilm(true, start.AddMinutes(203));

        (run.Encoded, run.Failed).ShouldBe((2, 1));
        run.FilmTimes.ShouldBe([TimeSpan.FromMinutes(95), TimeSpan.FromMinutes(107)]);
        run.AverageFilmTime.ShouldBe(TimeSpan.FromMinutes(101));
        run.FilmStartedUtc.ShouldBeNull();
        run.StartFilm(start.AddMinutes(203)).FilmStartedUtc.ShouldBe(start.AddMinutes(203));
        new TranscodeQueueRun(start, null, 0, 0, 0, TimeSpan.Zero, 0).AverageFilmTime.ShouldBeNull();
    }

    [Fact]
    public void The_time_left_for_the_queue_adds_the_waiting_films_estimates_to_the_current_film()
    {
        var run = new TranscodeQueueRun(DateTime.UtcNow, null, 1, 0, 2, TimeSpan.FromHours(3), 1);
        var snapshot = new TranscodeRunnerSnapshot(true, false, TranscodeEntryId.New(), "A", "Encoding", 50, 20, TimeSpan.FromHours(1), 0, null, run);

        snapshot.Place.ShouldBe((2, 4));
        snapshot.QueueRemaining.ShouldBe(TimeSpan.FromHours(4));
        (snapshot with { Remaining = null, Run = run with { WaitingTime = TimeSpan.Zero } }).QueueRemaining.ShouldBeNull();
        (snapshot with { CurrentId = null }).Place.ShouldBeNull();
    }

    [Fact]
    public void A_waiting_films_time_counts_the_parts_that_will_run_at_once()
    {
        // Analyse & suggest measures one part — a 1280×544 film was expected to take 1:30 h and
        // took 0:45 h with three parts at once.
        var best = new CrfProbe(26, 95.4, 94.0, 168_303, 36.5);
        TranscodeSuggestion Suggestion(int height) => new(TranscodeSettings.Default with { Quality = 26 }, best, [best],
            new TranscodeEstimate(2_057_233_486, TimeSpan.FromMinutes(90), 36.5, X265Preset.Slow, true, true), new SegmentMeasurement(36.5, 168_303, X265Preset.Slow),
            true, TimeSpan.FromMinutes(9), [], 7_040_794_942, 95, true, DateTime.UtcNow, 5_632_635_954, height);

        TranscodeQueueRun.ExpectedTime(Suggestion(544), 3).TotalMinutes.ShouldBe(90 / 2.2, 0.01);
        TranscodeQueueRun.ExpectedTime(Suggestion(544), 0).TotalMinutes.ShouldBe(90 / 2.2, 0.01); // the app would run three
        TranscodeQueueRun.ExpectedTime(Suggestion(544), 1).ShouldBe(TimeSpan.FromMinutes(90));
        TranscodeQueueRun.ExpectedTime(Suggestion(1040), 3).ShouldBe(TimeSpan.FromMinutes(90)); // 1080p: no gain
        TranscodeQueueRun.ExpectedTime(Suggestion(0), 3).ShouldBe(TimeSpan.FromMinutes(90)); // stored before the height was kept
    }

    [Fact]
    public void The_queue_bar_counts_every_film_the_same_and_the_current_one_by_its_share()
    {
        // a bar for the whole queue, the film by parts, a bar per part.
        var run = new TranscodeQueueRun(DateTime.UtcNow, null, 1, 0, 3, TimeSpan.Zero, 0);
        var snapshot = new TranscodeRunnerSnapshot(true, false, TranscodeEntryId.New(), "A", "Encoding", 50, 20, null, 0, null, run) { FilmPercent = 50 };

        snapshot.QueuePercent.ShouldBe(30); // film 2 of 5, half done: (1 + 0.5) / 5
        (snapshot with { FilmPercent = null }).QueuePercent.ShouldBe(20);
        (snapshot with { FilmPercent = 140 }).QueuePercent.ShouldBe(40);
        (snapshot with { Run = null }).QueuePercent.ShouldBeNull();

        PartProgress[] parts =
        [
            new(1, 100, 100, PartRunState.Finished, 0),
            new(2, 100, 40, PartRunState.Running, 7.5),
            new(3, 100, 0, PartRunState.Waiting, 0),
            new(4, 0, 0, PartRunState.Running, 0),
        ];
        parts.Select(part => part.Share).ShouldBe([1, 0.4, 0, 0]);
        PartProgress.Running(parts).ShouldBe([2, 4]);
        new TranscodeProgress(1, 1, "Encoding", 0, 0, TimeSpan.Zero, 0) { PartStates = parts }.RunningParts.ShouldBe([2, 4]);
        PartProgress.Running(null).ShouldBeEmpty();
    }

    [Fact]
    public void A_processor_rate_is_measured_only_between_samples_of_the_same_processes()
    {
        // Parts at once: the sample adds up every running part; when a part ends and the next starts, the set changes.
        EncoderProcessSample Sample(params int[] ids) =>
            new(ids[0], "ffmpeg.exe", TimeSpan.FromSeconds(10), 1, 0, 0, 40, "BelowNormal", true, 20, false, DateTime.UtcNow) { ProcessIds = ids };
        var single = new EncoderProcessSample(7, "ffmpeg.exe", TimeSpan.Zero, 1, 0, 0, 40, "BelowNormal", true, 20, false, DateTime.UtcNow);

        Sample(10, 11).CoversSameProcesses(Sample(11, 10)).ShouldBeTrue();
        Sample(10, 11).CoversSameProcesses(Sample(11, 12)).ShouldBeFalse();
        Sample(10, 11).Count.ShouldBe(2);
        single.CoversSameProcesses(Sample(7)).ShouldBeTrue();
        single.Count.ShouldBe(1);
    }

    [Fact]
    public void A_processor_and_disk_rate_takes_two_samples_of_the_same_processes_apart()
    {
        var start = new DateTime(2026, 11, 22, 16, 48, 0, DateTimeKind.Utc);
        EncoderProcessSample Sample(double cpuSeconds, double atSeconds, long read, long written, params int[] ids) =>
            new(ids[0], "ffmpeg.exe", TimeSpan.FromSeconds(cpuSeconds), 1, read, written, 228, "BelowNormal", true, 20, false, start.AddSeconds(atSeconds)) { ProcessIds = ids };

        // Three parts keep 18.1 of 20 logical processors busy (measured on a real encode with three parts at once, 2026-11-22).
        var rates = ProcessRates.Between(Sample(100, 0, 0, 0, 1, 2, 3), Sample(118.1, 1, 2_000_000, 1_000_000, 3, 2, 1), 20).ShouldNotBeNull();
        rates.CpuPercent.ShouldBe(90.5, 0.001);
        rates.ReadMegabytesPerSecond.ShouldBe(2, 0.001);
        rates.WriteMegabytesPerSecond.ShouldBe(1, 0.001);

        ProcessRates.Between(null, Sample(1, 1, 0, 0, 1), 20).ShouldBeNull();
        ProcessRates.Between(Sample(1, 0, 0, 0, 1, 2), Sample(2, 1, 0, 0, 1, 2, 3), 20).ShouldBeNull(); // a part started: other processes
        ProcessRates.Between(Sample(1, 0, 0, 0, 1), Sample(2, 0.05, 0, 0, 1), 20).ShouldBeNull();       // the same instant
    }

    [Fact]
    public async Task The_process_figures_are_measured_once_a_second_without_the_tools_reports()
    {
        // Parts at once report in the same instant once a second: only the first report of each got a rate, the monitor read the
        // last one and kept the audio step's 12 % CPU through the whole encode (2026-11-22). The runner samples on its own clock.
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        var busy = System.Diagnostics.Stopwatch.StartNew();
        var processors = Environment.ProcessorCount;
        _transcoder.Sampler = () => new EncoderProcessSample(1, "ffmpeg.exe", busy.Elapsed * (processors / 2.0), 1, 0, 0, 40, "BelowNormal", true, processors, false,
            DateTime.UtcNow) { ProcessIds = [1, 2, 3] };
        _transcoder.Hold = new TaskCompletionSource();
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();
        var ended = _gate.TranscodeReleased;

        runner.Start();
        await ReachedAsync(_transcoder.Awaited.Task);
        await WaitUntilAsync(() => runner.Snapshot.Diagnostics?.CpuPercent is not null);

        // The fake reported once, at its start: the figures come from the samples alone.
        var diagnostics = runner.Snapshot.Diagnostics.ShouldNotBeNull();
        diagnostics.CpuPercent.ShouldNotBeNull().ShouldBe(50, 5);
        diagnostics.ReadMegabytesPerSecond.ShouldBe(0);
        diagnostics.Process.ShouldNotBeNull().Count.ShouldBe(3);

        _transcoder.Hold.SetResult();
        await ReachedAsync(ended);
        await Task.Delay(1500, Ct);
        runner.Snapshot.CurrentId.ShouldBeNull();
    }

    [Fact]
    public async Task Stop_continue_later_keeps_the_finished_parts_and_puts_the_entry_back_into_the_queue()
    {
        var a = Film("A (2001)", "A", 2001);
        var b = Film("B (2002)", "B", 2002);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id], []), Ct);
        _transcoder.Hold = new TaskCompletionSource();
        var runner = _services.GetRequiredService<TranscodeQueueRunner>();
        var ended = _gate.TranscodeReleased;

        runner.Start();
        await ReachedAsync(_transcoder.Awaited.Task);
        runner.Snapshot.IsEncoding.ShouldBeTrue();
        runner.Snapshot.Diagnostics.ShouldNotBeNull().LogPath.ShouldNotBeNull();
        runner.StopForLater();
        await ReachedAsync(ended);

        // Nothing is discarded, the entry waits again at its place and the queue stopped (B did not start).
        _entries.Entries.ShouldAllBe(entry => entry.State == TranscodeState.Queued);
        _transcoder.Discarded.ShouldBeEmpty();
        _transcoder.Started.ShouldBe(1);
    }

    [Fact]
    public async Task The_queue_shows_the_kept_parts_and_removing_an_entry_discards_them()
    {
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        var entry = _entries.Entries.Single();
        var workFolder = TranscodeTargetsFactory.WorkFolder(new FakeDataFolder(), entry.Id.ToString());
        _transcoder.Kept[workFolder] = new TranscodeResumeState(13, 30, 93_000, 215_000, TimeSpan.FromHours(1), 1_200_000_000);

        var view = await Handler<GetTranscodeQueueHandler>().HandleAsync(Ct);
        view.Kept[entry.Id].Percent.ShouldBe(100.0 * 93_000 / 215_000, 0.001);

        (await Handler<RemoveTranscodeEntriesHandler>().HandleAsync(new RemoveTranscodeEntriesCommand([entry.Id]), Ct)).ShouldBe(1);
        _transcoder.Discarded.ShouldBe([workFolder]);
    }

    [Fact]
    public async Task A_finished_encode_opens_for_comparison_with_its_original_and_an_open_entry_does_not()
    {
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        var entry = _entries.Entries.Single();
        (await Handler<OpenFilmCompareHandler>().HandleAsync(entry.Id, Ct)).Error!.Code.ShouldBe("Transcode.NotFinished");

        var runner = _services.GetRequiredService<TranscodeQueueRunner>();
        runner.Start();
        await WaitUntilAsync(() => !runner.IsRunning);

        var film = (await Handler<OpenFilmCompareHandler>().HandleAsync(entry.Id, Ct)).Value;
        film.ReferencePath.ShouldBe(entry.SourcePath);
        film.EncodedPath.ShouldBe(entry.OutputPath);
        film.FrameCount.ShouldBe((long)Math.Round(2 * 3600 * 23.976));
        film.IsHdr.ShouldBeFalse();
        film.WorkFolder.ShouldBe(OpenFilmCompareHandler.CompareFolder(new FakeDataFolder(), entry.Id.ToString()));

        // The encode was moved away: the compare says so instead of failing in FFmpeg.
        File.Delete(entry.OutputPath);
        (await Handler<OpenFilmCompareHandler>().HandleAsync(entry.Id, Ct)).Error!.Code.ShouldBe("Transcode.OutputMissing");
    }

    [Fact]
    public void The_verification_reports_its_progress_by_film_position_and_by_vmaf_samples()
    {
        // Decode test half way through a 2-hour film at 10× its frame rate: 50 %, an hour of film left at 240 fps = 6 minutes.
        var decode = TranscodeQueueRunner.VerifyProgress(new TranscodeProgress(1, 1, "Verifying (decode test)", 86_000, 240, TimeSpan.FromHours(1), 0), 7200, 24,
            TimeSpan.Zero);
        decode.Percent.ShouldNotBeNull().ShouldBe(50, 0.001);
        decode.Remaining.ShouldNotBeNull().TotalMinutes.ShouldBe(6, 0.001);

        // Third of five VMAF samples, two done in 40 s: 40 %, three more samples ≈ 60 s.
        var vmaf = TranscodeQueueRunner.VerifyProgress(new TranscodeProgress(3, 5, "Verifying (VMAF)", 0, 0, TimeSpan.FromMinutes(50), 0), 7200, 24,
            TimeSpan.FromSeconds(40));
        vmaf.Percent.ShouldBe(40);
        vmaf.Remaining.ShouldBe(TimeSpan.FromSeconds(60));

        // Checking the streams has no measurable progress: no percent rather than a wrong 0 %.
        TranscodeQueueRunner.VerifyProgress(new TranscodeProgress(1, 1, "Verifying streams", 0, 0, TimeSpan.Zero, 0), 7200, 24, TimeSpan.Zero)
            .ShouldBe((null, null));
    }

    [Fact]
    public void The_speed_comparison_measures_the_presets_next_to_the_current_one()
    {
        AnalyseAndSuggestHandler.NeighbourPresets(X265Preset.Slow).ShouldBe([X265Preset.Medium, X265Preset.Slower]);
        AnalyseAndSuggestHandler.NeighbourPresets(X265Preset.Fast).ShouldBe([X265Preset.Medium]);
        AnalyseAndSuggestHandler.NeighbourPresets(X265Preset.VerySlow).ShouldBe([X265Preset.Slower]);
    }

    [Fact]
    public async Task An_encode_interrupted_by_a_shutdown_is_queued_again_at_the_next_start()
    {
        var a = Film("A (2001)", "A", 2001);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id], []), Ct);
        _entries.Entries.Single().Start("log", _clock.UtcNow);

        (await _services.GetRequiredService<TranscodeQueueRunner>().RecoverAsync(Ct)).ShouldBe(1);
        _entries.Entries.Single().State.ShouldBe(TranscodeState.Queued);
    }

    [Theory]
    [InlineData(23, 22, 7, true)]
    [InlineData(3, 22, 7, true)]
    [InlineData(12, 22, 7, false)]
    [InlineData(12, 9, 17, true)]
    [InlineData(18, 9, 17, false)]
    [InlineData(12, null, null, true)]
    public void The_time_window_may_wrap_around_midnight(int hour, int? start, int? end, bool inside) =>
        TranscodeQueueRunner.IsInsideWindow(hour, start, end).ShouldBe(inside);

    /// <summary>
    /// Waits until a gate opens — a step a runner reached, signalled by a fake or the pipeline gate; the test goes on only after it,
    /// whatever the timing. A step never reached fails the test instead of hanging it.
    /// </summary>
    private static Task ReachedAsync(Task gate) => gate.WaitAsync(TimeSpan.FromSeconds(10), Ct);

    private static async Task WaitUntilAsync(Func<bool> condition, int seconds = 5)
    {
        for (var i = 0; i < seconds * 40 && !condition(); i++)
        {
            await Task.Delay(25, Ct);
        }

        condition().ShouldBeTrue("the condition was not reached in time");
    }

    private sealed class FakeExclusions : IEncodeExclusionRepository
    {
        public List<EncodeExclusion> Exclusions { get; } = [];

        public Task<IReadOnlyList<EncodeExclusion>> GetAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EncodeExclusion>>([.. Exclusions.OrderByDescending(e => e.ExcludedAtUtc)]);

        public void Add(EncodeExclusion exclusion) => Exclusions.Add(exclusion);

        public void Remove(EncodeExclusion exclusion) => Exclusions.Remove(exclusion);
    }

    private sealed class FakeTranscodeEntries : ITranscodeEntryRepository
    {
        public List<TranscodeEntry> Entries { get; } = [];

        public Task<TranscodeEntry?> GetAsync(TranscodeEntryId id, CancellationToken cancellationToken) =>
            Task.FromResult(Entries.FirstOrDefault(e => e.Id == id));

        public Task<IReadOnlyList<TranscodeEntry>> GetOpenAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TranscodeEntry>>([.. Entries.Where(e => !e.IsFinished).OrderBy(e => e.Position)]);

        public Task<IReadOnlyList<TranscodeEntry>> GetFinishedAsync(MediaItemId? mediaItemId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TranscodeEntry>>([.. Entries.Where(e => e.IsFinished && (mediaItemId is null || e.MediaItemId == mediaItemId)).Take(limit)]);

        public Task<int> GetLastPositionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Entries.Where(e => !e.IsFinished).Select(e => e.Position).DefaultIfEmpty(0).Max());

        public void Add(TranscodeEntry entry) => Entries.Add(entry);

        public void Remove(TranscodeEntry entry) => Entries.Remove(entry);
    }

    private sealed class FakeTranscodeProbe : ITranscodeSourceProbe
    {
        public Func<string, bool> Refuse { get; set; } = _ => false;

        /// <summary>Gets or sets the length of a GoPro clip (<c>GX…</c>).</summary>
        public TimeSpan ClipLength { get; set; } = TimeSpan.FromSeconds(25);

        public Task<Result<TranscodeSource>> ProbeAsync(string path, CancellationToken cancellationToken)
        {
            if (Refuse(path))
            {
                return Task.FromResult(Result.Failure<TranscodeSource>(new Error("Transcode.ProbeFailed", "broken")));
            }

            // A GoPro clip: HERO11 Black 4K, AAC stereo, telemetry and timecode, the camera's clock three days off.
            if (Path.GetFileName(path).StartsWith("GX", StringComparison.OrdinalIgnoreCase))
            {
                var clip = new VideoStreamInfo("hevc", "Main", 3840, 2160, 29.97, 8, "yuvj420p", "bt709", "bt709", HdrFormat.Sdr, null, null, "16:9", "progressive", null);
                var recording = new GoProRecording(3, 2, new DateTime(2026, 3, 11, 21, 8, 21, DateTimeKind.Utc), "22:07:01:17", null, 60,
                    new GoProCamera("HERO11 Black", "H22.01.02.32.00", "Linear", true, false, BitRate: "STANDARD"));
                return Task.FromResult(Result.Success(new TranscodeSource(path, 140_000_000, ClipLength, "mov,mp4,m4a,3gp,3g2,mj2", 0, clip, null, null, null,
                    [new SourceTrack(1, TrackKind.Audio, "aac", "LC", 2, 189_000, null, null, true, false, null)], 0, 0, 0, null, recording)));
            }

            var video = new VideoStreamInfo("h264", "High", 1920, 1080, 23.976, 8, "yuv420p", "bt709", "bt709", HdrFormat.Sdr, null, null, "16:9", "progressive", null);
            SourceTrack[] tracks =
            [
                new(1, TrackKind.Audio, "truehd", "Dolby TrueHD + Dolby Atmos", 8, null, "eng", null, true, false, null),
                new(2, TrackKind.Audio, "ac3", null, 2, 192_000, "srp", null, false, false, null),
                new(3, TrackKind.Subtitle, "subrip", null, 0, null, "srp", null, false, false, null),
            ];
            return Task.FromResult(Result.Success(new TranscodeSource(path, 6_000_000_000, TimeSpan.FromHours(2), "matroska,webm", 0, video, null, null, null, tracks, 0, 0, 12)));
        }
    }

    private sealed class FakeHelperTools : IHelperToolCatalog
    {
        public Task<IReadOnlyList<HelperToolStatus>> FindAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HelperToolStatus>>([]);

        public Task<HdrCapabilities> GetHdrCapabilitiesAsync(CancellationToken cancellationToken) => Task.FromResult(new HdrCapabilities(false, false, true));

        public Task<Result<HelperToolLookup>> LookUpAsync(HelperTool tool, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<HelperToolStatus>> InstallAsync(HelperToolRelease release, IProgress<long>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeTranscoder : ITranscoder
    {
        public Func<TranscodePlan, string?> Fail { get; set; } = _ => null;

        public TaskCompletionSource? Hold { get; set; }

        /// <summary>Gets or sets the run's process sample (none by default).</summary>
        public Func<EncoderProcessSample?> Sampler { get; set; } = () => null;

        /// <summary>
        /// Completes when the runner waits for its first encode to end: it reported its progress and the runner keeps the run and its
        /// cancellation, so a pause, a resume, a cancel or a stop reaches the encode from then on.
        /// </summary>
        public TaskCompletionSource Awaited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Started { get; private set; }

        public bool Paused { get; private set; }

        /// <summary>Gets or sets the steps the encode reports before its progress (the checklist — none by default).</summary>
        public Func<TranscodePlan, IReadOnlyList<TranscodeProgress>> Steps { get; set; } = _ => [];

        /// <summary>Gets or sets why the joined parts did not pass the encode's own check (the film is finished all the same — none by default).</summary>
        public Func<TranscodePlan, IReadOnlyList<string>> JoinProblem { get; set; } = _ => [];

        /// <summary>Gets the plans of the encodes started, in order.</summary>
        public List<TranscodePlan> Plans { get; } = [];

        public Result<string> UnmarkNotVerified(string markedPath)
        {
            var plain = OutputNamingPolicy.WithoutNotVerified(markedPath);
            if (File.Exists(plain))
            {
                return Result.Failure<string>(new Error("Transcode.PlainNameTaken", "A file with the name it would get is already there."));
            }

            File.Move(markedPath, plain);
            return Result.Success(plain);
        }

        public Dictionary<string, TranscodeResumeState> Kept { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Discarded { get; } = [];

        public IReadOnlyList<string> Describe(TranscodePlan plan, TranscodeTargets targets) => ["ffmpeg …"];

        public TranscodeResumeState? GetResumeState(string workFolder) => Kept.GetValueOrDefault(workFolder);

        public void DiscardProgress(string workFolder)
        {
            Discarded.Add(workFolder);
            Kept.Remove(workFolder);
        }

        public string MarkNotVerified(string outputPath)
        {
            var marked = OutputNamingPolicy.NotVerifiedPath(outputPath);
            File.Move(outputPath, marked);
            return marked;
        }

        public ITranscodeRun Start(TranscodePlan plan, TranscodeTargets targets, IProgress<TranscodeProgress> progress, CancellationToken cancellationToken)
        {
            Started++;
            Plans.Add(plan);
            return new Run(this, RunAsync(plan, targets, progress, cancellationToken));
        }

        private async Task<TranscodeRunOutcome> RunAsync(TranscodePlan plan, TranscodeTargets targets, IProgress<TranscodeProgress> progress, CancellationToken cancellationToken)
        {
            foreach (var step in Steps(plan))
            {
                progress.Report(step);
            }

            progress.Report(new TranscodeProgress(1, 1, "Encoding", 1000, 20, TimeSpan.FromMinutes(10), 1_000_000));
            if (Hold is { } hold)
            {
                try
                {
                    await hold.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return new TranscodeRunOutcome(false, "Cancelled.", "ffmpeg", 0, TimeSpan.Zero, []);
                }
            }

            if (Fail(plan) is { } error)
            {
                return new TranscodeRunOutcome(false, error, "ffmpeg", 0, TimeSpan.FromSeconds(1), []);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targets.OutputPath)!);
            await File.WriteAllBytesAsync(targets.OutputPath, new byte[4], CancellationToken.None);
            return new TranscodeRunOutcome(true, null, "ffmpeg -i …", 20, TimeSpan.FromMinutes(90), ["Track statistics were not refreshed."]) { NotVerified = JoinProblem(plan) };
        }

        private sealed class Run(FakeTranscoder owner, Task<TranscodeRunOutcome> completion) : ITranscodeRun
        {
            /// <summary>Gets the end of the encode; the runner asks for it once it keeps the run and its cancellation (<see cref="Awaited"/>).</summary>
            public Task<TranscodeRunOutcome> Completion
            {
                get
                {
                    owner.Awaited.TrySetResult();
                    return completion;
                }
            }

            public void Pause() => owner.Paused = true;

            public void Resume() => owner.Paused = false;

            public EncoderProcessSample? SampleProcess() => owner.Sampler();
        }
    }

    private sealed class FakeVerifier : ITranscodeVerifier
    {
        public Func<TranscodePlan, IReadOnlyList<string>> Warnings { get; set; } = _ => [];

        public Func<TranscodePlan, IReadOnlyList<string>> NotVerified { get; set; } = _ => [];

        public Task<TranscodeVerification> VerifyAsync(TranscodePlan plan, string outputPath, string workFolder, IProgress<TranscodeProgress> progress, CancellationToken cancellationToken) =>
            Task.FromResult(new TranscodeVerification(["duration ok"], [.. Warnings(plan), .. NotVerified(plan)], 95.5, 93.2) { NotVerified = NotVerified(plan) });
    }

    private sealed class FakeTempFiles : ITempFileStore
    {
        private readonly Lock _lock = new();
        private readonly List<TempItem> _items = [];
        private readonly List<string> _removed = [];

        public IReadOnlyList<string> Removed
        {
            get
            {
                lock (_lock)
                {
                    return [.. _removed];
                }
            }
        }

        public void Add(params TempItem[] items)
        {
            lock (_lock)
            {
                _items.AddRange(items);
            }
        }

        public IReadOnlyList<TempItem> List()
        {
            lock (_lock)
            {
                return [.. _items];
            }
        }

        public long Remove(TempItem item)
        {
            lock (_lock)
            {
                _items.Remove(item);
                _removed.Add(item.Path);
                return item.Bytes;
            }
        }
    }
}
