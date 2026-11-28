using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Reports;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Analysis;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>One line of the removal list: what the user sees before confirming.</summary>
/// <param name="Title">Title with year, or show and episode code.</param>
/// <param name="Details">Library, last score and when the files were last seen.</param>
/// <param name="Folder">The folder where the files were.</param>
/// <param name="PresentElsewhere">Where the same title is present now (e.g. the new HD version), or <see langword="null"/>.</param>
/// <param name="Tier">The last tier (colour dot), if scored.</param>
public sealed record RemovalListRow(string Title, string Details, string Folder, string? PresentElsewhere, QualityTier? Tier);

/// <summary>Content of the removal confirmation (rendered by its data template in <c>SimpleViews.xaml</c>).</summary>
/// <param name="Message">The question.</param>
/// <param name="Warning">A drive warning, or <see langword="null"/>.</param>
/// <param name="Items">Exactly the items that will be removed.</param>
public sealed record RemovalListModel(string Message, string? Warning, IReadOnlyList<RemovalListRow> Items);

/// <summary>
/// The user-confirmed removal of missing catalogue items, shared by the Libraries page and Settings → Storage:
/// loads the list, shows exactly what will be removed and removes only those items after the confirmation.
/// </summary>
/// <param name="runner">Use-case runner.</param>
/// <param name="dialogs">Dialogs.</param>
/// <param name="toasts">Toasts.</param>
/// <param name="changes">Tells the pages that items were removed.</param>
/// <param name="logger">Logger.</param>
public sealed class MissingItemsRemoval(UseCaseRunner runner, DialogService dialogs, ToastService toasts, DataChangeHub changes, ILogger<MissingItemsRemoval> logger)
{
    /// <summary>Shows the list of missing items and removes them when the user confirms.</summary>
    /// <param name="driveWarning">Whether the last sync saw a library lose a suspicious share of its items.</param>
    /// <returns>The purge report, or <see langword="null"/> when nothing was removed (empty list, cancelled or failed).</returns>
    public async Task<PurgeReport?> ConfirmAndRemoveAsync(bool driveWarning)
    {
        try
        {
            var lines = await runner.RunAsync<ListMissingItemsHandler, IReadOnlyList<MissingItemLine>>(h =>
                Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            if (lines.Count == 0)
            {
                toasts.Show(ToastKind.Info, Strings.Libraries_RemoveMissingTitle, Strings.Libraries_RemoveMissingNone);
                return null;
            }

            var model = new RemovalListModel(
                string.Format(CultureInfo.CurrentCulture, Strings.Libraries_RemoveMissingQuestion, lines.Count),
                driveWarning ? Strings.Libraries_RemoveMissingDriveWarning : null,
                lines.Select(ToRow).ToList());
            if (!await dialogs.ConfirmAsync(Strings.Libraries_RemoveMissingTitle, model, Strings.Common_Remove, Strings.Common_Cancel).ConfigureAwait(true))
            {
                return null;
            }

            // Only what the user saw: an item that went missing after the list was loaded stays in the catalogue.
            var command = new PurgeMissingItemsCommand(lines.Select(l => l.ItemId).ToList());
            var report = await runner.RunAsync<PurgeMissingItemsHandler, PurgeReport>(h =>
                Task.Run(() => h.HandleAsync(command, CancellationToken.None))).ConfigureAwait(true);
            toasts.Show(ToastKind.Success, Strings.Libraries_RemoveMissingTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Libraries_RemoveMissingDone, report.Items, DisplayFormat.Size(report.BytesFreed)));
            changes.Notify("missing items removed");
            return report;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Removing missing items failed");
            toasts.Show(ToastKind.Error, Strings.Common_Error, ex.Message);
            return null;
        }
    }

    private static RemovalListRow ToRow(MissingItemLine line)
    {
        var culture = CultureInfo.CurrentCulture;
        var score = line.FinalScore is { } final
            ? string.Format(culture, Strings.Libraries_RemoveListScore, $"{DisplayFormat.Score(final)} {DisplayFormat.Enum("Tier", line.Tier)}")
            : Strings.Libraries_RemoveListNotScored;
        var details = string.Format(culture, Strings.Libraries_RemoveListDetails, line.LibraryName, score,
            line.LastSeenAtUtc.ToLocalTime().ToString("g", culture));
        if (line.UserVerdict is { } verdict)
        {
            details += string.Format(culture, Strings.Libraries_RemoveListDecision, DisplayFormat.Enum("Verdict", verdict));
        }

        var elsewhere = line.PresentInLibrary is { } library ? string.Format(culture, Strings.Libraries_RemoveListPresentIn, library) : null;
        return new RemovalListRow(line.DisplayTitle, details, line.AbsoluteFolder, elsewhere, line.Tier);
    }
}
