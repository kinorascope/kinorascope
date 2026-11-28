using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Bitrate;
using Kinorascope.Application.Health;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Bitrate;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Bitrate &amp; sound graphs: measuring, measuring again, a changed file, more tracks, what may go.</summary>
public sealed class BitrateHandlerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"mm-bitrate-{Guid.NewGuid():N}");
    private readonly FakeProfiler _profiler = new();
    private readonly FakeProfiles _profiles = new();
    private readonly FakeSettings _settings = new();
    private readonly FakeClock _clock = new() { UtcNow = new DateTime(2026, 11, 20, 14, 0, 0, DateTimeKind.Utc) };

    public BitrateHandlerTests() => Directory.CreateDirectory(_folder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_first_measurement_keeps_seconds_and_the_default_track()
    {
        var target = File("film.mkv", 1000);

        var profile = await Measure(new MeasureBitrateCommand(target));

        profile.Role.ShouldBe(BitrateProfileRole.Current);
        profile.Detail.ShouldBe(BitrateDetail.PerSecond);
        _profiler.Requests.Single().AudioIndexes.ShouldBe([1]);
        profile.Tracks.Where(t => t.IsMeasured).Select(t => t.AudioIndex).ShouldBe([1]);
        _profiles.Items.ShouldHaveSingleItem();
        (await View(target)).State.ShouldBe(BitrateState.Current);

        _settings.Current.Bitrate.AllAudioTracks = true;
        _settings.Current.Bitrate.Detail = BitrateDetail.PerFrame;
        var again = await Measure(new MeasureBitrateCommand(target));
        _profiler.Requests[^1].AudioIndexes.ShouldBe([0, 1]);
        again.Detail.ShouldBe(BitrateDetail.PerFrame);
        again.Series().Frames.ShouldNotBeNull();
    }

    [Fact]
    public async Task Measuring_an_unchanged_file_again_replaces_it_and_keeps_the_tracks_measured_before()
    {
        var target = File("film.mkv", 1000);
        await Measure(new MeasureBitrateCommand(target));
        await Measure(new MeasureBitrateCommand(target, AudioIndexes: [0], OnlyAudio: true));
        _profiler.Requests[^1].Video.ShouldBeFalse();
        _profiles.Items.ShouldHaveSingleItem().Tracks.Count(t => t.IsMeasured).ShouldBe(2);

        var again = await Measure(new MeasureBitrateCommand(target, BitrateDetail.PerFrame));

        _profiles.Items.ShouldHaveSingleItem().ShouldBe(again);
        again.Loudness().Select(l => l.AudioIndex).OrderBy(i => i).ShouldBe([0, 1]);
    }

    [Fact]
    public async Task A_changed_file_makes_the_graph_outdated_and_measuring_it_keeps_the_old_one_as_the_earlier_file()
    {
        var target = File("film.mkv", 1000);
        var first = await Measure(new MeasureBitrateCommand(target));
        Replace(target, 1500);

        var outdated = await View(target);
        outdated.State.ShouldBe(BitrateState.Outdated);
        outdated.Profile.ShouldBe(first);
        outdated.SizeNow.ShouldBe(1500);

        var second = await Measure(new MeasureBitrateCommand(target));

        first.Role.ShouldBe(BitrateProfileRole.Earlier);
        var view = await View(target);
        (view.State, view.Profile, view.Earlier).ShouldBe((BitrateState.Current, second, first));

        System.IO.File.Delete(target.Path);
        (await View(target)).State.ShouldBe(BitrateState.Missing);
        await Should.ThrowAsync<FileNotFoundException>(() => Measure(new MeasureBitrateCommand(target)));
    }

    [Fact]
    public async Task Sound_of_more_tracks_on_a_changed_file_reads_the_whole_file_again()
    {
        var target = File("film.mkv", 1000);
        await Measure(new MeasureBitrateCommand(target));
        Replace(target, 1200);

        await Measure(new MeasureBitrateCommand(target, AudioIndexes: [0], OnlyAudio: true));

        _profiler.Requests[^1].Video.ShouldBeTrue();
        _profiles.Items.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Only_graphs_of_films_in_no_library_may_go_the_comparison_stays()
    {
        // kept: replaced in its place and measured again — the original's graph is the earlier file's.
        var kept = File("kept.mkv", 100);
        await Measure(new MeasureBitrateCommand(kept));
        Replace(kept, 200);
        await Measure(new MeasureBitrateCommand(kept));

        // changed: replaced, not measured again — the original's graph is outdated.
        var changed = File("changed.mkv", 100);
        await Measure(new MeasureBitrateCommand(changed));
        Replace(changed, 300);

        // gone: deleted from the disk and from the libraries.
        var gone = File("gone.mkv", 100);
        await Measure(new MeasureBitrateCommand(gone));
        System.IO.File.Delete(gone.Path);

        // renamed: the film replaced under another name — a new item took the old one's place (the scan's record).
        var renamed = File("renamed.mkv", 100);
        await Measure(new MeasureBitrateCommand(renamed));
        System.IO.File.Delete(renamed.Path);
        var renamedNow = File("renamed (2001).mkv", 120);

        // the encode of kept: measured in the encode folder, then moved into the library (gone from its folder).
        var encode = BitrateTargets.Outside(Path.Combine(_folder, "kept [x265].mkv"));
        System.IO.File.WriteAllBytes(encode.Path, new byte[50]);
        await Measure(new MeasureBitrateCommand(encode));
        System.IO.File.Delete(encode.Path);

        // stray: a file outside the catalogue, gone, no encode of a film.
        var stray = BitrateTargets.Outside(Path.Combine(_folder, "stray.mkv"));
        System.IO.File.WriteAllBytes(stray.Path, new byte[50]);
        await Measure(new MeasureBitrateCommand(stray));
        System.IO.File.Delete(stray.Path);

        var present = new[] { Health(kept, 200), Health(changed, 300), Health(renamedNow, 120) };
        var links = Links(kept, encode.Path, (renamed, renamedNow));

        var removable = BitrateRemovals.Removable(await _profiles.GetSummariesAsync(Ct), present, await links.ReadAsync(Ct));

        removable.Select(r => (r.Title, r.Reason)).OrderBy(r => r.Title).ShouldBe(
        [
            ("gone.mkv", BitrateRemovalReason.FilmGone),
            ("stray", BitrateRemovalReason.FileGone),
        ]);

        // Without the encode and the replacement record the encode and the renamed film would look gone — the links keep them.
        BitrateRemovals.Removable(await _profiles.GetSummariesAsync(Ct), present, BitrateFilmLinks.None).Select(r => r.Title).OrderBy(t => t, StringComparer.Ordinal)
            .ShouldBe(["gone.mkv", "kept [x265]", "renamed.mkv", "stray"]);

        // The user confirms more than may go (an old list): only what may still go is removed.
        var handler = new RemoveBitrateProfilesHandler(new FakeHealthFiles(present), _profiles, _profiles, NullLogger<RemoveBitrateProfilesHandler>.Instance, links);
        var (removed, _) = await handler.HandleAsync([.. _profiles.Items.Select(p => p.Id)], Ct);
        removed.ShouldBe(2);
        _profiles.Items.Select(p => p.Title).OrderBy(t => t, StringComparer.Ordinal).ShouldBe(["changed.mkv", "kept [x265]", "kept.mkv", "kept.mkv", "renamed.mkv"]);
    }

    [Fact]
    public async Task Removing_a_replaced_films_old_entry_moves_its_graph_to_the_new_one_as_the_earlier_file()
    {
        var renamed = File("renamed.mkv", 100);
        var deleted = File("deleted.mkv", 100);
        await Measure(new MeasureBitrateCommand(renamed));
        await Measure(new MeasureBitrateCommand(deleted));
        System.IO.File.Delete(renamed.Path);
        System.IO.File.Delete(deleted.Path);
        var renamedNow = File("renamed (2001).mkv", 120);
        var present = new[] { Health(renamedNow, 120) };
        var links = await Links(null, null, (renamed, renamedNow)).ReadAsync(Ct);

        var keeper = new BitrateGraphKeeper(new FakeHealthFiles(present), _profiles, _profiles, NullLogger<BitrateGraphKeeper>.Instance);
        var (moved, removed) = await keeper.HandleRemovedItemsAsync([renamed.ItemId!.Value, deleted.ItemId!.Value], links, Ct);

        (moved, removed).ShouldBe((1, 1));
        var kept = _profiles.Items.ShouldHaveSingleItem();
        (kept.ItemId, kept.FileId, kept.Role).ShouldBe((renamedNow.ItemId, renamedNow.FileId, BitrateProfileRole.Earlier));

        // The new file measured: the film page shows the old one as the earlier file.
        await Measure(new MeasureBitrateCommand(renamedNow));
        var view = (await new GetBitrateViewHandler(new FakeHealthFiles(present), _profiles).HandleAsync(renamedNow.ItemId!.Value, Ct)).ShouldHaveSingleItem();
        view.State.ShouldBe(BitrateState.Current);
        view.Earlier!.MeasuredSizeBytes.ShouldBe(100);
    }

    [Fact]
    public async Task A_film_whose_file_got_another_name_shows_the_former_files_graph_as_the_earlier_one()
    {
        var item = MediaItemId.New();
        var before = File("film.avi", 100) with { ItemId = item };
        await Measure(new MeasureBitrateCommand(before));
        System.IO.File.Delete(before.Path);
        var now = File("film [x265].mkv", 60) with { ItemId = item };
        await Measure(new MeasureBitrateCommand(now));

        var view = (await new GetBitrateViewHandler(new FakeHealthFiles([Health(now, 60)]), _profiles).HandleAsync(item, Ct)).ShouldHaveSingleItem();

        view.Target.FileId.ShouldBe(now.FileId);
        view.Profile!.MeasuredSizeBytes.ShouldBe(60);
        view.Earlier!.MeasuredSizeBytes.ShouldBe(100);
    }

    [Fact]
    public async Task Compare_bitrate_after_the_user_put_the_encode_in_the_originals_place_shows_both()
    {
        var original = File("film.mkv", 100);
        var output = Path.Combine(_folder, "film [x265].mkv");
        System.IO.File.WriteAllBytes(output, new byte[50]);
        var entries = new FakeEncodes();
        var entry = Encoded(original, 100, output, 50);
        entries.Entries.Add(entry);
        await Measure(new MeasureBitrateCommand(original));
        await Measure(new MeasureBitrateCommand(BitrateTargets.Outside(output)));

        // The user moves the encode over the original (same name), then syncs: the library file is the encode now.
        System.IO.File.Move(output, original.Path, overwrite: true);
        var present = new[] { Health(original, 50) };
        var compare = await new GetBitrateCompareHandler(entries, new FakeHealthFiles(present), _profiles).HandleAsync(entry.Id, Ct);

        compare.ShouldNotBeNull();
        compare.OriginalReplaced.ShouldBeTrue();
        compare.Original.Profile!.MeasuredSizeBytes.ShouldBe(100);
        compare.Encode.State.ShouldBe(BitrateState.Current);
        compare.Encode.Profile!.MeasuredSizeBytes.ShouldBe(50);
    }

    [Fact]
    public async Task Measuring_a_library_file_that_is_an_encode_moved_from_the_encode_folder_takes_over_its_graph()
    {
        var original = File("film.mkv", 100);
        var output = Path.Combine(_folder, "film [x265].mkv");
        System.IO.File.WriteAllBytes(output, new byte[50]);
        var entries = new FakeEncodes();
        var entry = Encoded(original, 100, output, 50);
        entries.Entries.Add(entry);
        await Measure(new MeasureBitrateCommand(original));
        var encodeGraph = await Measure(new MeasureBitrateCommand(BitrateTargets.Outside(output)));
        var reads = _profiler.Requests.Count;

        // The user moves the encode over the original (same name), then syncs: the sync measures the replaced title.
        System.IO.File.Move(output, original.Path, overwrite: true);
        var taken = await Measure(new MeasureBitrateCommand(original));

        _profiler.Requests.Count.ShouldBe(reads); // not read again
        taken.Id.ShouldBe(encodeGraph.Id);
        taken.FileId.ShouldBe(original.FileId);
        taken.Path.ShouldBe(original.Path);
        _profiles.Items.Count.ShouldBe(2);
        _profiles.Items.Single(p => p.Id != taken.Id).Role.ShouldBe(BitrateProfileRole.Earlier);

        // The film carries both: the encode as the file now, the original as the earlier file; no graph of a file gone is left.
        var view = await View(original);
        view.State.ShouldBe(BitrateState.Current);
        view.Profile!.MeasuredSizeBytes.ShouldBe(50);
        view.Earlier!.MeasuredSizeBytes.ShouldBe(100);
        var present = new[] { Health(original, 50) };
        BitrateRemovals.Removable(await _profiles.GetSummariesAsync(Ct), present, BitrateFilmLinks.None).ShouldBeEmpty();

        // Compare bitrate… still shows the encode (now the library file) against the original.
        var compare = await new GetBitrateCompareHandler(entries, new FakeHealthFiles(present), _profiles).HandleAsync(entry.Id, Ct);
        compare.ShouldNotBeNull();
        compare.Encode.State.ShouldBe(BitrateState.Current);
        compare.Encode.Profile!.Id.ShouldBe(encodeGraph.Id);
        compare.Encode.Target.Path.ShouldBe(original.Path);
        compare.Original.Profile!.MeasuredSizeBytes.ShouldBe(100);
    }

    [Fact]
    public async Task A_graph_is_measured_again_when_the_encode_was_copied_or_the_graph_is_coarser_than_asked()
    {
        // Copied, not moved: the encode is still in its folder, so both files keep their own graph.
        var copied = File("copied.mkv", 100);
        var copiedOutput = Path.Combine(_folder, "copied [x265].mkv");
        System.IO.File.WriteAllBytes(copiedOutput, new byte[50]);
        await Measure(new MeasureBitrateCommand(BitrateTargets.Outside(copiedOutput)));
        System.IO.File.Copy(copiedOutput, copied.Path, overwrite: true);
        var reads = _profiler.Requests.Count;
        await Measure(new MeasureBitrateCommand(copied));
        _profiler.Requests.Count.ShouldBe(reads + 1);

        // Moved, but the graph is kept per second and frames are asked for: measured again.
        var fine = File("fine.mkv", 100);
        var fineOutput = Path.Combine(_folder, "fine [x265].mkv");
        System.IO.File.WriteAllBytes(fineOutput, new byte[50]);
        await Measure(new MeasureBitrateCommand(BitrateTargets.Outside(fineOutput)));
        System.IO.File.Move(fineOutput, fine.Path, overwrite: true);
        reads = _profiler.Requests.Count;
        (await Measure(new MeasureBitrateCommand(fine, BitrateDetail.PerFrame))).Detail.ShouldBe(BitrateDetail.PerFrame);
        _profiler.Requests.Count.ShouldBe(reads + 1);
    }

    [Fact]
    public async Task The_second_graph_of_an_encode_measured_again_in_its_library_may_go()
    {
        // Measured by an earlier version: the encode in its folder, then again after it was put into the library (here a copy, then the
        // encode folder's file deleted — the same as a move measured twice).
        var film = File("twice.mkv", 100);
        var output = Path.Combine(_folder, "twice [x265].mkv");
        System.IO.File.WriteAllBytes(output, new byte[50]);
        await Measure(new MeasureBitrateCommand(film));
        await Measure(new MeasureBitrateCommand(BitrateTargets.Outside(output)));
        System.IO.File.Copy(output, film.Path, overwrite: true);
        await Measure(new MeasureBitrateCommand(film));
        System.IO.File.Delete(output);
        var present = new[] { Health(film, 50) };
        var links = Links(film, output);

        var removable = BitrateRemovals.Removable(await _profiles.GetSummariesAsync(Ct), present, await links.ReadAsync(Ct));

        removable.Select(r => (r.Title, r.Reason)).ShouldBe([("twice [x265]", BitrateRemovalReason.SameFileInLibrary)]);
        var handler = new RemoveBitrateProfilesHandler(new FakeHealthFiles(present), _profiles, _profiles, NullLogger<RemoveBitrateProfilesHandler>.Instance, links);
        (await handler.HandleAsync([.. removable.Select(r => r.Id)], Ct)).Removed.ShouldBe(1);
        var view = await View(film);
        view.Profile!.MeasuredSizeBytes.ShouldBe(50);
        view.Earlier!.MeasuredSizeBytes.ShouldBe(100);
    }

    [Fact]
    public async Task After_a_sync_the_new_and_replaced_titles_are_queued_not_the_ones_measured_as_they_are()
    {
        var measured = File("measured.mkv", 100);
        var replaced = File("replaced.mkv", 100);
        var added = File("new.mkv", 100);
        await Measure(new MeasureBitrateCommand(measured));
        await Measure(new MeasureBitrateCommand(replaced));
        Replace(replaced, 200);
        var present = new[] { Health(measured, 100) with { LastWriteUtc = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc) }, Health(replaced, 200), Health(added, 100) };

        var targets = await new GetBitrateTargetsForItemsHandler(new FakeHealthFiles(present), _profiles)
            .HandleAsync([measured.ItemId!.Value, replaced.ItemId!.Value, added.ItemId!.Value], Ct);

        targets.Select(t => t.Title).ShouldBe(["replaced.mkv", "new.mkv"]);
    }

    [Fact]
    public async Task The_list_shows_a_films_highest_second_and_weakest_minute_and_graphs_stored_before_get_them()
    {
        // A film in two parts: the first (2 min) holds the highest second, the second (3 min) the weakest minute.
        var item = MediaItemId.New();
        var first = File("cd1.avi", 1000) with { ItemId = item, PartNumber = 1, PartCount = 2 };
        var second = File("cd2.avi", 1000) with { ItemId = item, PartNumber = 2, PartCount = 2 };
        _profiler.Seconds = 120;
        _profiler.FrameBytes = s => s == 50 ? 20_000 : 4_000;
        await Measure(new MeasureBitrateCommand(first));
        _profiler.Seconds = 180;
        _profiler.FrameBytes = s => s is >= 100 and < 160 ? 1_000 : 4_000;
        await Measure(new MeasureBitrateCommand(second));
        var present = new[] { Health(first, 1000) with { PartNumber = 1, PartCount = 2 }, Health(second, 1000) with { PartNumber = 2, PartCount = 2 } };
        var overview = new GetBitrateOverviewHandler(new FakeHealthFiles(present), _profiles, _profiles, NullLogger<GetBitrateOverviewHandler>.Instance,
            Links(null, null));

        var row = (await overview.HandleAsync(Ct)).Rows.ShouldHaveSingleItem();
        row.HighestKbps.ShouldBe(4000.0);
        row.WeakestMinuteKbps.ShouldBe(200.0);

        // Graphs stored by an earlier version, before the peaks were kept, get them on the next load of the list.
        foreach (var profile in _profiles.Items)
        {
            typeof(BitrateProfile).GetProperty(nameof(BitrateProfile.HighestKbps))!.SetValue(profile, null);
            typeof(BitrateProfile).GetProperty(nameof(BitrateProfile.WeakestMinuteKbps))!.SetValue(profile, null);
        }

        row = (await overview.HandleAsync(Ct)).Rows.ShouldHaveSingleItem();
        row.HighestKbps.ShouldBe(4000.0);
        row.WeakestMinuteKbps.ShouldBe(200.0);
        _profiles.Items.ShouldAllBe(p => p.HasPeaks);
    }

    [Fact]
    public async Task The_measurement_line_runs_one_file_after_another_and_tells_when_each_is_stored()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Abstractions.IClock>(_clock);
        services.AddSingleton(new MeasureBitrateHandler(_profiler, _profiles, _profiles, _settings, new NoLimit(), _clock, NullLogger<MeasureBitrateHandler>.Instance));
        await using var provider = services.BuildServiceProvider();
        var line = new BitrateMeasureRunner(provider.GetRequiredService<IServiceScopeFactory>(), _clock, NullLogger<BitrateMeasureRunner>.Instance);
        var measured = new List<string>();
        var done = new TaskCompletionSource();
        line.Measured += (_, target) =>
        {
            lock (measured)
            {
                measured.Add(target.Title);
                if (measured.Count == 2)
                {
                    done.TrySetResult();
                }
            }
        };

        line.Enqueue([new BitrateJob(new MeasureBitrateCommand(File("a.mkv", 10))), new BitrateJob(new MeasureBitrateCommand(File("b.mkv", 10)))]);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        measured.ShouldBe(["a.mkv", "b.mkv"]);
        _profiles.Items.Count.ShouldBe(2);
        await line.ShutdownAsync();
    }

    private BitrateTarget File(string name, int size)
    {
        var path = Path.Combine(_folder, name);
        System.IO.File.WriteAllBytes(path, new byte[size]);
        System.IO.File.SetLastWriteTimeUtc(path, new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));
        return new BitrateTarget(MediaFileId.New(), MediaItemId.New(), path, name);
    }

    private static void Replace(BitrateTarget target, int size)
    {
        System.IO.File.WriteAllBytes(target.Path, new byte[size]);
        System.IO.File.SetLastWriteTimeUtc(target.Path, new DateTime(2026, 11, 19, 22, 19, 0, DateTimeKind.Utc));
    }

    private static HealthFile Health(BitrateTarget target, long size) =>
        new(target.FileId!.Value, target.ItemId!.Value, LibraryId.New(), "Films", MediaItemKind.Movie, target.Title, target.Title, 2001, null, null, null,
            target.Path, Path.GetFileName(target.Path), size, new DateTime(2026, 11, 19, 22, 19, 0, DateTimeKind.Utc), "hevc");

    private Task<BitrateProfile> Measure(MeasureBitrateCommand command) =>
        new MeasureBitrateHandler(_profiler, _profiles, _profiles, _settings, new NoLimit(), _clock, NullLogger<MeasureBitrateHandler>.Instance).HandleAsync(command, null, Ct);

    /// <summary>The links of an encode (its output made from <paramref name="source"/>) and of films replaced under another name.</summary>
    private BitrateFilmLinksReader Links(BitrateTarget? source, string? output, params (BitrateTarget Old, BitrateTarget New)[] replaced)
    {
        var store = new FakeStore();
        foreach (var (old, now) in replaced)
        {
            store.FileChanges.AddRange(ReplacementPolicy.Pair(LibraryId.New(), [new ItemFiles(old.ItemId!.Value, old.Title, "key-" + old.Title, [old.Path], 100, "h264")],
                [new ItemFiles(now.ItemId!.Value, now.Title, "key-" + old.Title, [now.Path], 120, "hevc")], _clock.UtcNow));
        }

        var encodes = new FakeEncodes();
        if (source is not null && output is not null)
        {
            encodes.Entries.Add(Encoded(source, 100, output, 50));
        }

        return new BitrateFilmLinksReader(encodes, store);
    }

    private TranscodeEntry Encoded(BitrateTarget source, long sourceBytes, string output, long outputBytes)
    {
        var entry = TranscodeEntry.Queue(source.ItemId, source.Title, source.Path, sourceBytes, new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), "1080p H.264",
            TranscodeSettings.Default, output, [], 1, _clock.UtcNow).Value;
        entry.Start(Path.Combine(_folder, "log.txt"), _clock.UtcNow);
        entry.Complete(new TranscodeResult(outputBytes, TimeSpan.FromMinutes(30), 10, 95, 94, HdrMode.Sdr, X265Preset.Slow, "ffmpeg", [], []), _clock.UtcNow);
        return entry;
    }

    private Task<BitrateFileView> View(BitrateTarget target) => new GetBitrateViewHandler(new FakeHealthFiles([]), _profiles).HandleAsync(target, Ct);

    private sealed class FakeProfiler : IBitrateProfiler
    {
        public List<BitrateMeasureRequest> Requests { get; } = [];

        public int Seconds { get; set; } = 10;

        public Func<int, int>? FrameBytes { get; set; }

        public Task<BitrateFileFacts> ReadFactsAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(new BitrateFileFacts(0, "hevc", 1920, 1080, 25, Seconds, false,
            [
                new AudioTrackInfo(0, 1, "eng", null, "ac3", 6, false),
                new AudioTrackInfo(1, 2, "srp", null, "aac", 2, true),
            ]));

        public Task<BitrateMeasurement> MeasureAsync(BitrateMeasureRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            var count = Seconds * 25;
            var frames = request.Video
                ? new MeasuredFrames(25, 0, [.. Enumerable.Range(0, count).Select(i => i / 25.0)],
                    [.. Enumerable.Range(0, count).Select(i => FrameBytes?.Invoke(i / 25) ?? (i % 25 == 0 ? 30_000 : 4_000))],
                    [.. Enumerable.Range(0, count).Select(i => i % 25 == 0)])
                : MeasuredFrames.Empty;
            IReadOnlyList<MeasuredLoudness> loudness = [.. request.AudioIndexes.Select(index => new MeasuredLoudness(index, [.. Enumerable.Repeat(LoudnessScale.ToByte(-23 - index), 100)]))];
            return Task.FromResult(new BitrateMeasurement(frames, loudness, TimeSpan.FromSeconds(1)));
        }

        public Task<FrameWindow> ReadFramesAsync(BitrateFrameRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GrabPictureAsync(BitratePictureRequest request, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }

    private sealed class FakeProfiles : IBitrateProfileRepository, IUnitOfWork
    {
        private readonly Lock _gate = new();

        public List<BitrateProfile> Items { get; } = [];

        public Task<IReadOnlyList<BitrateProfile>> GetForFilesAsync(IReadOnlyCollection<MediaFileId> files, CancellationToken cancellationToken) =>
            Locked(() => Items.Where(p => p.FileId is { } id && files.Contains(id)));

        public Task<IReadOnlyList<BitrateProfile>> GetForItemAsync(MediaItemId item, CancellationToken cancellationToken) => Locked(() => Items.Where(p => p.ItemId == item));

        public Task<IReadOnlyList<BitrateProfile>> GetForPathAsync(string path, CancellationToken cancellationToken) =>
            Locked(() => Items.Where(p => p.FileId is null && string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)));

        public Task<IReadOnlyList<BitrateProfile>> GetAsync(IReadOnlyCollection<BitrateProfileId> ids, CancellationToken cancellationToken) => Locked(() => Items.Where(p => ids.Contains(p.Id)));

        public Task<IReadOnlyList<BitrateProfileSummary>> GetSummariesAsync(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                return Task.FromResult<IReadOnlyList<BitrateProfileSummary>>([.. Items.Select(p => new BitrateProfileSummary(p.Id, p.FileId, p.ItemId, p.Path, p.Title, p.Role,
                    p.MeasuredSizeBytes, p.MeasuredLastWriteUtc, p.MeasuredAtUtc, p.Detail, p.StoredBytes, p.VideoBytes, p.DurationSeconds, p.HighestKbps,
                    p.WeakestMinuteKbps))]);
            }
        }

        public void Add(BitrateProfile profile)
        {
            lock (_gate)
            {
                Items.Add(profile);
            }
        }

        public void Remove(BitrateProfile profile)
        {
            lock (_gate)
            {
                Items.Remove(profile);
            }
        }

        public Task<int> RemoveForItemsAsync(IReadOnlyCollection<MediaItemId> items, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                return Task.FromResult(Items.RemoveAll(p => p.ItemId is { } item && items.Contains(item)));
            }
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);

        public void ClearTracking()
        {
        }

        private Task<IReadOnlyList<BitrateProfile>> Locked(Func<IEnumerable<BitrateProfile>> query)
        {
            lock (_gate)
            {
                return Task.FromResult<IReadOnlyList<BitrateProfile>>([.. query()]);
            }
        }
    }

    private sealed class FakeEncodes : ITranscodeEntryRepository
    {
        public List<TranscodeEntry> Entries { get; } = [];

        public Task<TranscodeEntry?> GetAsync(TranscodeEntryId id, CancellationToken cancellationToken) => Task.FromResult(Entries.FirstOrDefault(e => e.Id == id));

        public Task<IReadOnlyList<TranscodeEntry>> GetOpenAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TranscodeEntry>>([]);

        public Task<IReadOnlyList<TranscodeEntry>> GetFinishedAsync(MediaItemId? mediaItemId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TranscodeEntry>>([.. Entries.Where(e => e.IsFinished)]);

        public Task<int> GetLastPositionAsync(CancellationToken cancellationToken) => Task.FromResult(0);

        public void Add(TranscodeEntry entry) => Entries.Add(entry);

        public void Remove(TranscodeEntry entry) => Entries.Remove(entry);
    }

    private sealed class FakeHealthFiles(IReadOnlyList<HealthFile> files) : IHealthFileReadModel
    {
        public Task<IReadOnlyList<HealthFile>> GetFilesAsync(CancellationToken cancellationToken, MediaItemId? item = null) =>
            Task.FromResult<IReadOnlyList<HealthFile>>([.. files.Where(f => item is null || f.ItemId == item)]);
    }
}
