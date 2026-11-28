using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Films left out of encoding: out of the queue and the candidates, listed with why, and back on request.</summary>
public sealed partial class TranscodeHandlerTests
{
    [Fact]
    public async Task A_film_that_does_not_pay_off_leaves_the_queue_and_the_candidates_with_its_reason_and_comes_back_when_returned()
    {
        // As in the analysis tests: with 50 % saving asked for, CRF 21 is already too big and misses the target — it does not pay off.
        _settings.Current.Encode.RequiredSavingPercent = 50;
        var a = Probed(Film("A (2001)", "A", 2001));
        var b = Probed(Film("B (2002)", "B", 2002));
        var c = Probed(Film("C (2003)", "C", 2003));
        var elsewhere = Path.Combine(_temp, "Elsewhere", "D (2004).mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
        await File.WriteAllBytesAsync(elsewhere, new byte[1024], Ct);
        await Handler<AddToTranscodeQueueHandler>().HandleAsync(new AddToTranscodeQueueCommand([a.Id, b.Id, c.Id], [elsewhere]), Ct);
        var first = _entries.Entries.Single(entry => entry.MediaItemId == a.Id);
        var second = _entries.Entries.Single(entry => entry.MediaItemId == b.Id);
        var third = _entries.Entries.Single(entry => entry.MediaItemId == c.Id);
        var dropped = _entries.Entries.Single(entry => entry.MediaItemId is null);
        var runner = _services.GetRequiredService<TranscodeSuggestRunner>();
        runner.Enqueue([new SuggestRequest(first.Id, first.Title, null, 95, false)]);
        await WaitUntilAsync(() => !runner.Snapshot.IsRunning);
        first.Suggestion.ShouldNotBeNull().FitsSizeLimit.ShouldBeFalse();

        // The analysed film and the one never analysed leave the queue; a file outside the catalogue is never a candidate and stays.
        var excluded = await Handler<ExcludeEntriesHandler>().HandleAsync(new ExcludeEntriesCommand([first.Id, second.Id, dropped.Id]), Ct);

        excluded.ShouldBe(2);
        _entries.Entries.ShouldBe([third, dropped]);
        var notPaying = _exclusions.Exclusions.Single(exclusion => exclusion.MediaItemId == a.Id);
        (notPaying.Reason, notPaying.Path, notPaying.SizeBytes).ShouldBe((ExclusionReason.DoesNotPayOff, first.SourcePath, first.SourceSizeBytes));
        var finding = notPaying.Finding.ShouldNotBeNull();
        (finding.Encoder, finding.Crf, finding.MinimumSavingPercent, finding.VmafTarget).ShouldBe((VideoEncoder.X265, 21.0, 50.0, 95.0));
        finding.ExpectedBytes.ShouldBe(first.Suggestion.Estimate.ExpectedBytes);
        var chosen = _exclusions.Exclusions.Single(exclusion => exclusion.MediaItemId == b.Id);
        (chosen.Reason, chosen.Finding).ShouldBe((ExclusionReason.ChosenByUser, null));

        // Neither is a candidate now; C still is (waiting in the queue) until the user excludes it among the candidates — it leaves the queue too, once.
        var candidates = await CandidatesAsync();
        candidates.Select(candidate => (candidate.ItemId, candidate.InQueue)).ShouldBe([(c.Id, true)]);
        var file = new ExcludedFile(c.Id, candidates[0].Title, candidates[0].Path, candidates[0].SizeBytes);
        (await Handler<ExcludeFilesHandler>().HandleAsync(new ExcludeFilesCommand([file]), Ct)).ShouldBe(1);
        (await Handler<ExcludeFilesHandler>().HandleAsync(new ExcludeFilesCommand([file]), Ct)).ShouldBe(0);
        (await CandidatesAsync()).ShouldBeEmpty();
        _entries.Entries.ShouldBe([dropped]);
        _exclusions.Exclusions.Single(exclusion => exclusion.MediaItemId == c.Id).Reason.ShouldBe(ExclusionReason.ChosenByUser);

        var list = await Handler<GetEncodeExclusionsHandler>().HandleAsync(Ct);
        list.Count.ShouldBe(3);
        list.ShouldAllBe(film => film.StillApplies && film.FormatLabel == "1080p");

        // Returned, A is a candidate again; the other two stay excluded.
        (await Handler<ReturnToCandidatesHandler>().HandleAsync(new ReturnToCandidatesCommand([notPaying.Id]), Ct)).ShouldBe(1);
        (await CandidatesAsync()).Select(candidate => candidate.ItemId).ShouldBe([a.Id]);
        _exclusions.Exclusions.Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_exclusion_holds_only_for_the_file_it_was_made_for()
    {
        var a = Probed(Film("A (2001)", "A", 2001));
        var candidate = (await CandidatesAsync()).ShouldHaveSingleItem();
        await Handler<ExcludeFilesHandler>().HandleAsync(new ExcludeFilesCommand([new ExcludedFile(a.Id, candidate.Title, candidate.Path, candidate.SizeBytes)]), Ct);
        (await CandidatesAsync()).ShouldBeEmpty();

        // Another release in its place (another size) is a candidate again, and the list says the exclusion no longer holds.
        _exclusions.Exclusions[0].AppliesTo(candidate.Path, candidate.SizeBytes + 1).ShouldBeFalse();
        var relative = a.MainFile.RelativePath;
        a.ApplyScan(new MediaItemCandidate(MediaItemKind.Movie, relative, "A (2001)", new TitleInfo("A", 2001, null, null, "A (2001)", "A", true), null,
            [new CandidatePart(new ScannedFile(relative, candidate.SizeBytes + 4096, _clock.UtcNow), 1)], [], null), _clock.UtcNow);
        Probed(a);

        (await CandidatesAsync()).ShouldHaveSingleItem().ItemId.ShouldBe(a.Id);
        (await Handler<GetEncodeExclusionsHandler>().HandleAsync(Ct)).ShouldHaveSingleItem().StillApplies.ShouldBeFalse();
    }

    private async Task<IReadOnlyList<TranscodeCandidate>> CandidatesAsync() =>
        await Handler<GetTranscodeCandidatesHandler>().HandleAsync(includeHidden: true, Ct);

    /// <summary>Gives the film's file a 1080p H.264 profile, so that it is listed among the candidates.</summary>
    private MediaItem Probed(MediaItem item)
    {
        var profile = new TechnicalProfile("matroska,webm", TimeSpan.FromHours(2), 6_000_000,
            new VideoStreamInfo("h264", "High", 1920, 1080, 23.976, 8, "yuv420p", null, null, HdrFormat.Sdr, null, null, "16:9", "progressive", 5_500_000),
            [new AudioStreamInfo("ac3", 6, "eng")], 0);
        item.RecordProbe(item.MainFile.Id, profile, _clock.UtcNow);
        return item;
    }
}
