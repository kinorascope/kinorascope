using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>What of the data folder's temp may be removed.</summary>
public sealed class TempFilesPolicyTests
{
    private static readonly DateTime Now = new(2026, 10, 19, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(TempItemKind.EncodeParts, TranscodeState.Queued, null)]
    [InlineData(TempItemKind.EncodeParts, TranscodeState.Running, null)]
    [InlineData(TempItemKind.EncodeParts, TranscodeState.Paused, null)]
    [InlineData(TempItemKind.EncodeParts, TranscodeState.Failed, null)] // a new try continues from the parts
    [InlineData(TempItemKind.EncodeParts, TranscodeState.CompletedWithWarnings, TempRemovalReason.FilmEncoded)]
    [InlineData(TempItemKind.EncodeParts, TranscodeState.Cancelled, TempRemovalReason.EncodeCancelled)]
    [InlineData(TempItemKind.Verification, TranscodeState.Running, null)]
    [InlineData(TempItemKind.Verification, TranscodeState.Queued, TempRemovalReason.Leftover)]
    [InlineData(TempItemKind.Verification, TranscodeState.Completed, TempRemovalReason.FilmEncoded)]
    [InlineData(TempItemKind.TestSegments, TranscodeState.Queued, null)] // the editor's tries, a running Analyse & suggest
    [InlineData(TempItemKind.TestSegments, TranscodeState.Running, null)]
    [InlineData(TempItemKind.TestSegments, TranscodeState.Completed, TempRemovalReason.FilmEncoded)]
    [InlineData(TempItemKind.TestSegments, TranscodeState.Failed, TempRemovalReason.EncodeFailed)]
    [InlineData(TempItemKind.CompareFrames, TranscodeState.Completed, TempRemovalReason.CompareFrames)]
    public void A_temp_item_of_a_film_goes_only_when_nothing_uses_it(TempItemKind kind, TranscodeState state, TempRemovalReason? expected)
    {
        var item = new TempItem(@"F:\KinorascopeData\temp\x\01a15059", kind, "01a15059", 10, Now.AddDays(-1));

        TempFilesPolicy.Reason(item, new TempEntryState("Snowfield Ledger (1996)", state), Now).ShouldBe(expected);
    }

    [Fact]
    public void Items_of_removed_entries_go_and_unknown_items_go_once_untouched_for_an_hour()
    {
        var segments = new TempItem(@"F:\KinorascopeData\temp\segments\01a15059", TempItemKind.TestSegments, "01A15059", 300, Now);
        var bench = new TempItem(@"F:\KinorascopeData\temp\encode-bench", TempItemKind.Other, null, 442, Now.AddDays(-2));
        var capture = new TempItem(@"F:\KinorascopeData\temp\61683968", TempItemKind.Other, null, 0, Now.AddMinutes(-59));
        var entries = new Dictionary<string, TempEntryState> { ["01a15059"] = new("Quillmere (2022)", TranscodeState.Completed) };

        var removable = TempFilesPolicy.Removable([segments, bench, capture], entries, Now);

        removable.ShouldBe([new TempRemoval(segments, "Quillmere (2022)", TempRemovalReason.FilmEncoded), new TempRemoval(bench, null, TempRemovalReason.Leftover)]);
        TempFilesPolicy.Reason(segments, null, Now).ShouldBe(TempRemovalReason.EntryGone);
        TempFilesPolicy.AfterCleanEncode.ShouldBe([TempItemKind.TestSegments, TempItemKind.CompareFrames, TempItemKind.Verification]);
    }
}
