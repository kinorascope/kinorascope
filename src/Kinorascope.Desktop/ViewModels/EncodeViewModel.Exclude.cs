using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// The Encode page's films left out of encoding: <em>Exclude</em> on a waiting row (and for every row that does not pay off at once), <em>Exclude
/// ticked</em> among the candidates, and the third list <em>Excluded</em> with why each film is there and <em>Return to candidates</em>.
/// </summary>
public sealed partial class EncodeViewModel
{
    /// <summary>Gets the films left out of encoding, the newest first.</summary>
    public ObservableCollection<EncodeExclusionRow> Excluded { get; } = [];

    /// <summary>Gets or sets how many films are left out.</summary>
    [ObservableProperty]
    public partial int ExcludedCount { get; set; }

    /// <summary>Gets the third tab's text with the count.</summary>
    public string ExcludedTabText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_TabExcluded, ExcludedCount);

    /// <summary>Gets a value indicating whether a waiting film's analysis found that it does not pay off.</summary>
    public bool HasNotPayingOff => Queue.Any(row => row.DoesNotPayOff);

    /// <summary>Gets the text of <em>Exclude those that do not pay off</em> with the count.</summary>
    public string ExcludeNotPayingOffText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludeNotPayingOff, Queue.Count(row => row.DoesNotPayOff));

    /// <summary>Gets a value indicating whether an excluded film is ticked.</summary>
    public bool HasTickedExcluded => Excluded.Any(row => row.IsTicked);

    /// <summary>Gets the text of <em>Return to candidates</em> with the count of ticked films.</summary>
    public string ReturnTickedText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_ReturnTicked, Excluded.Count(row => row.IsTicked));

    /// <summary>Gets or sets whether every excluded film is ticked (<see langword="null"/> when only some are).</summary>
    public bool? AllExcludedTicked
    {
        get => Excluded.Count == 0 || Excluded.All(row => !row.IsTicked) ? false : Excluded.All(row => row.IsTicked) ? true : null;
        set
        {
            foreach (var row in Excluded)
            {
                row.IsTicked = value == true;
            }
        }
    }

    partial void OnExcludedCountChanged(int value) => OnPropertyChanged(nameof(ExcludedTabText));

    /// <summary>Leaves one waiting film out of encoding, after the user's yes.</summary>
    [RelayCommand]
    private async Task ExcludeEntryAsync(EncodeEntryRow? row)
    {
        if (row is not { CanExclude: true })
        {
            return;
        }

        var question = string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludeQuestion, row.Title);
        if (row.NoSavingText is { Length: > 0 } why)
        {
            question += Environment.NewLine + Environment.NewLine + why;
        }

        if (await _dialogs.ConfirmAsync(Strings.Encode_ExcludeTitle, question, Strings.Encode_ExcludeYes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            await ExcludeEntriesAsync([row]).ConfigureAwait(true);
        }
    }

    /// <summary>Leaves out every waiting film that does not pay off, after the user saw exactly which.</summary>
    [RelayCommand]
    private async Task ExcludeNotPayingOffAsync()
    {
        var rows = Queue.Where(row => row.DoesNotPayOff).ToList();
        if (rows.Count == 0)
        {
            return;
        }

        var model = new RemovalListModel(string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludeListQuestion, rows.Count), null,
            [.. rows.Select(row => new RemovalListRow(row.Title, row.NoSavingText, row.SourcePath, null, null))]);
        if (await _dialogs.ConfirmAsync(Strings.Encode_ExcludeTitle, model, Strings.Encode_ExcludeYes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            await ExcludeEntriesAsync(rows).ConfigureAwait(true);
        }
    }

    /// <summary>Leaves the ticked candidates out of encoding, after the user saw exactly which.</summary>
    [RelayCommand]
    private async Task ExcludeTickedCandidatesAsync()
    {
        var rows = Candidates.Where(row => row.IsSelected).ToList();
        if (rows.Count == 0)
        {
            _toasts.Show(ToastKind.Info, Strings.Encode_ExcludeTitle, Strings.Encode_ExcludeNoneTicked);
            return;
        }

        var ticked = rows.SelectMany(row => row.Candidates).ToList();
        var model = new RemovalListModel(string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludeListQuestion, ticked.Count), null,
            [.. ticked.Select(file => new RemovalListRow(file.Title, EncodeCandidateRow.FileText(file), file.Path, null, null))]);
        if (!await _dialogs.ConfirmAsync(Strings.Encode_ExcludeTitle, model, Strings.Encode_ExcludeYes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            return;
        }

        var files = ticked.Select(file => new ExcludedFile(file.ItemId, file.Title, file.Path, file.SizeBytes)).ToList();
        await ExcludeAsync(() => _runner.RunAsync<ExcludeFilesHandler, int>(handler => handler.HandleAsync(new ExcludeFilesCommand(files), CancellationToken.None)),
            ticked.Any(file => file.InQueue)).ConfigureAwait(true);
    }

    /// <summary>Takes the ticked excluded films back among the candidates.</summary>
    [RelayCommand]
    private async Task ReturnTickedAsync()
    {
        var ids = Excluded.Where(row => row.IsTicked).Select(row => row.Exclusion.Id).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        try
        {
            var returned = await _runner.RunAsync<ReturnToCandidatesHandler, int>(handler => handler.HandleAsync(new ReturnToCandidatesCommand(ids), CancellationToken.None))
                .ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Encode_ReturnTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_ReturnedDone, returned));
            _candidatesStale = true;
            await LoadExcludedAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Returning excluded films to the candidates failed");
            _toasts.Show(ToastKind.Error, Strings.Encode_ExcludeTitle, ex.Message);
        }
    }

    /// <summary>Reads the excluded films again (the tab's count, and the list when it is shown).</summary>
    [RelayCommand]
    private async Task LoadExcludedAsync()
    {
        try
        {
            var films = await _runner.RunAsync<GetEncodeExclusionsHandler, IReadOnlyList<ExcludedFilm>>(handler => Task.Run(() => handler.HandleAsync(CancellationToken.None)))
                .ConfigureAwait(true);
            var ticked = Excluded.Where(row => row.IsTicked).Select(row => row.Exclusion.Id).ToHashSet();
            Excluded.Clear();
            foreach (var film in films)
            {
                var row = new EncodeExclusionRow(film) { IsTicked = ticked.Contains(film.Exclusion.Id) };
                row.PropertyChanged += OnExcludedRowChanged;
                Excluded.Add(row);
            }

            ExcludedCount = films.Count;
            UpdateExcludedTicks();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Reading the films excluded from encoding failed");
        }
    }

    private Task ExcludeEntriesAsync(IReadOnlyList<EncodeEntryRow> rows)
    {
        var ids = rows.Select(row => row.Id).ToList();
        return ExcludeAsync(() => _runner.RunAsync<ExcludeEntriesHandler, int>(handler => handler.HandleAsync(new ExcludeEntriesCommand(ids), CancellationToken.None)), true);
    }

    private async Task ExcludeAsync(Func<Task<int>> exclude, bool queueChanges)
    {
        IsBusy = true;
        try
        {
            var excluded = await exclude().ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Encode_ExcludeTitle, string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludedDone, excluded));
            _candidatesStale = true;
            if (queueChanges)
            {
                await ReloadAsync().ConfigureAwait(true);
            }

            if (Tab == EncodeListTab.Candidates)
            {
                await LoadCandidatesAsync().ConfigureAwait(true);
            }

            await LoadExcludedAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Excluding films from encoding failed");
            _toasts.Show(ToastKind.Error, Strings.Encode_ExcludeFailed, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnExcludedRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EncodeExclusionRow.IsTicked))
        {
            UpdateExcludedTicks();
        }
    }

    private void UpdateExcludedTicks()
    {
        OnPropertyChanged(nameof(HasTickedExcluded));
        OnPropertyChanged(nameof(ReturnTickedText));
        OnPropertyChanged(nameof(AllExcludedTicked));
    }
}

/// <summary>One film left out of encoding: why, the file it holds for and whether the catalogue still has that file.</summary>
/// <param name="film">The excluded film.</param>
public sealed partial class EncodeExclusionRow(ExcludedFilm film) : ObservableObject
{
    /// <summary>Gets the exclusion.</summary>
    public EncodeExclusion Exclusion { get; } = film.Exclusion;

    /// <summary>Gets the title.</summary>
    public string Title => Exclusion.Title;

    /// <summary>Gets the file's path.</summary>
    public string Path => Exclusion.Path;

    /// <summary>Gets or sets a value indicating whether the film is ticked for <em>Return to candidates</em>.</summary>
    [ObservableProperty]
    public partial bool IsTicked { get; set; }

    /// <summary>Gets a value indicating whether its analysis found it does not pay off (otherwise the user left it out).</summary>
    public bool DoesNotPayOff => Exclusion.Reason == ExclusionReason.DoesNotPayOff;

    /// <summary>Gets the size, the picture and when it was left out.</summary>
    public string DetailText => film.FormatLabel is { Length: > 0 } format
        ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludedDetails, Format.Size(Exclusion.SizeBytes), format, LocalDate(Exclusion.ExcludedAtUtc))
        : string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludedDetailsNoFormat, Format.Size(Exclusion.SizeBytes), LocalDate(Exclusion.ExcludedAtUtc));

    /// <summary>Gets why the film is left out, with what its analysis found.</summary>
    public string ReasonText
    {
        get
        {
            if (Exclusion.Finding is not { } finding)
            {
                return Strings.Encode_ExcludedByYou;
            }

            var crf = finding.TwoEncoders || finding.Encoder == VideoEncoder.SvtAv1
                ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_EncoderCrf, QualityPolicy.EncoderName(finding.Encoder), finding.Crf)
                : string.Format(CultureInfo.CurrentCulture, Strings.Encode_Crf, finding.Crf);
            return DoesNotPayOff
                ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludedNotWorth, crf, finding.ExpectedBytes / 1e9, finding.ChangePercent, finding.MinimumSavingPercent,
                    finding.Vmaf, finding.VmafTarget, LocalDate(finding.AnalysedAtUtc))
                : string.Format(CultureInfo.CurrentCulture, Strings.Encode_ExcludedByYouAnalysed, crf, finding.ExpectedBytes / 1e9, finding.ChangePercent, finding.Vmaf,
                    finding.VmafTarget, LocalDate(finding.AnalysedAtUtc));
        }
    }

    /// <summary>Gets the note that the exclusion no longer holds (another file in its place, or the film is gone), or an empty text.</summary>
    public string ChangedText => film.StillApplies ? string.Empty : Strings.Encode_ExcludedChanged;

    private static string LocalDate(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
}
