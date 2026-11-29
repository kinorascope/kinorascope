using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Reports;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Collection;

/// <summary>The user's choice for the reference entry of a show.</summary>
public enum ShowMatchChoice
{
    /// <summary>Use the given reference id (a candidate).</summary>
    UseId = 0,

    /// <summary>Use a pasted TMDB / IMDb link.</summary>
    UseLink = 1,

    /// <summary>The show is not listed in the reference database — only local checks.</summary>
    NotListed = 2,

    /// <summary>Withdraw the decision; the next check searches again.</summary>
    Reset = 3,
}

/// <summary>The user decides the reference entry of a show.</summary>
/// <param name="Show">The show.</param>
/// <param name="Choice">What the user chose.</param>
/// <param name="ExternalId">The candidate's id at the service (<see cref="ShowMatchChoice.UseId"/>).</param>
/// <param name="Link">Pasted link (<see cref="ShowMatchChoice.UseLink"/>).</param>
/// <param name="Service">The service the decision is for (the one the row shows), or <see langword="null"/> for the first in the order.</param>
public sealed record DecideShowMatchCommand(ShowKey Show, ShowMatchChoice Choice, string? ExternalId = null, string? Link = null, ServiceId? Service = null);

/// <summary>
/// Applies the user's match decision: a chosen candidate or link is confirmed and its episode list downloaded at
/// once; "not listed" and "reset" need no call. The decision is never changed by an automatic check — a background refresh of the
/// series' TMDB data stops first, so it never writes over it (<see cref="TmdbCheckGate.PauseBackgroundAsync"/>).
/// </summary>
/// <param name="sources">The reference databases (the first one turned on that knows shows' episodes).</param>
/// <param name="shows">Tracked shows.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="gate">Stops a background refresh of the series first.</param>
/// <param name="logger">Logger.</param>
public sealed class DecideShowMatchHandler(
    MetadataSources sources, ITrackedShowRepository shows, IUnitOfWork unitOfWork, IClock clock, TmdbCheckGate gate, ILogger<DecideShowMatchHandler> logger)
{
    /// <summary>
    /// Reads a pasted link for a service: for TMDB its own link or number and an IMDb link (<see cref="ReferenceLink"/>); for TVmaze its
    /// show page (<c>tvmaze.com/shows/12345</c>) or an IMDb link — a TMDB number is never taken for another service's id.
    /// </summary>
    /// <param name="service">The service.</param>
    /// <param name="text">The pasted text.</param>
    /// <returns>The link, or <see langword="null"/>.</returns>
    internal static ReferenceLink? LinkFor(ServiceId service, string? text)
    {
        if (service == ServiceId.Tmdb)
        {
            return ReferenceLink.TryParse(text);
        }

        if (text is not null &&
            System.Text.RegularExpressions.Regex.Match(text, @"tvmaze\.com/shows/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)) is { Success: true } page &&
            int.TryParse(page.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            return new ReferenceLink(id, null);
        }

        return ReferenceLink.TryParse(text) is { ImdbId: { } imdb } ? new ReferenceLink(null, imdb) : null;
    }

    /// <summary>Applies the decision.</summary>
    /// <param name="command">The decision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why the link or id could not be used.</returns>
    public async Task<Result> HandleAsync(DecideShowMatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await gate.PauseBackgroundAsync(TmdbLane.Series, cancellationToken).ConfigureAwait(false);
        var show = await SeriesShows.GetOrTrackAsync(shows, command.Show, clock, cancellationToken).ConfigureAwait(false);
        var source = command.Service is { } wanted && sources.ShowSources(ServiceCapability.ShowEpisodes).FirstOrDefault(s => s.Service == wanted) is { } on
            ? on
            : sources.FirstShowSource(ServiceCapability.ShowEpisodes);
        var service = source.Service;
        switch (command.Choice)
        {
            case ShowMatchChoice.NotListed:
                show.MarkNotListed(service, clock.UtcNow);
                break;
            case ShowMatchChoice.Reset:
                show.ResetMatch(service, clock.UtcNow);
                break;
            default:
                int? id = int.TryParse(command.ExternalId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var chosen) ? chosen : null;
                if (command.Choice == ShowMatchChoice.UseLink)
                {
                    var link = LinkFor(service, command.Link);
                    if (link is null)
                    {
                        var example = service == ServiceId.Tmdb ? "https://www.themoviedb.org/tv/12345" : "https://www.tvmaze.com/shows/12345";
                        return Result.Failure(new Error("Series.InvalidLink", $"Paste a {source.Name} or IMDb link of the show, e.g. {example} or https://www.imdb.com/title/tt1234567/."));
                    }

                    try
                    {
                        id = link.ExternalId ?? (await source.FindByImdbIdAsync(link.ImdbId!, cancellationToken).ConfigureAwait(false))?.ExternalId;
                    }
                    catch (MetadataSourceException ex)
                    {
                        return Result.Failure(new Error("Series.SourceFailed", ex.Message));
                    }

                    if (id is null)
                    {
                        return Result.Failure(new Error("Series.NotFound",
                            $"{source.Name} has no series for {link.ImdbId}. If {source.Name} lists it as a season of another show, use that " +
                            "show's link and set the episode numbering; the IMDb id can be saved for the IMDb button."));
                    }
                }

                if (id is not > 0)
                {
                    return Result.Failure(new Error("Series.NoChoice", "Choose a candidate or paste a link."));
                }

                ShowReference reference;
                try
                {
                    reference = await source.GetShowAsync(id.Value, cancellationToken).ConfigureAwait(false);
                }
                catch (MetadataSourceException ex)
                {
                    return Result.Failure(new Error("Series.SourceFailed", ex.Message));
                }

                show.Confirm(service, id.Value, reference.Name, clock.UtcNow);
                show.ApplyReference(service, reference, clock.UtcNow);
                break;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var decided = show.LinkAt(service);
        logger.LogInformation("User decision for {Show} ({Year}) at {Service}: {Choice} → {State} {Name}", show.ShowTitle, show.ShowYear, service, command.Choice,
            decided?.State, decided?.Name);
        return Result.Success();
    }
}

/// <summary>The user ignores (or stops ignoring) a show, a season or an episode.</summary>
/// <param name="Show">The show.</param>
/// <param name="Ignore">Ignore (true) or withdraw (false).</param>
/// <param name="Season">Season, or <see langword="null"/> for the whole show.</param>
/// <param name="Episode">Episode, or <see langword="null"/> for the whole season / show.</param>
/// <param name="Note">Optional note.</param>
public sealed record SetSeriesIgnoreCommand(ShowKey Show, bool Ignore, int? Season = null, int? Episode = null, string? Note = null);

/// <summary>Stores the user's ignore decisions (reversible; nothing is deleted).</summary>
/// <param name="shows">Tracked shows.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class SetSeriesIgnoreHandler(ITrackedShowRepository shows, IUnitOfWork unitOfWork, IClock clock, ILogger<SetSeriesIgnoreHandler> logger)
{
    /// <summary>Applies the decision.</summary>
    /// <param name="command">The decision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task HandleAsync(SetSeriesIgnoreCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var show = await SeriesShows.GetOrTrackAsync(shows, command.Show, clock, cancellationToken).ConfigureAwait(false);
        if (command.Season is not { } season)
        {
            show.SetIgnored(command.Ignore, command.Note, clock.UtcNow);
        }
        else if (command.Ignore)
        {
            show.IgnoreGap(season, command.Episode, command.Note, clock.UtcNow);
        }
        else
        {
            show.RemoveGapIgnore(season, command.Episode, clock.UtcNow);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("User {Action} {Show} ({Year}) season {Season} episode {Episode}", command.Ignore ? "ignores" : "no longer ignores",
            show.ShowTitle, show.ShowYear, command.Season, command.Episode);
    }
}

/// <summary>The user chooses how the files of a show are compared with the reference episodes.</summary>
/// <param name="Show">The show.</param>
/// <param name="Mode">The numbering mode.</param>
/// <param name="Table">The season table (kept when another mode is chosen).</param>
public sealed record SetEpisodeNumberingCommand(ShowKey Show, EpisodeNumberingMode Mode, IReadOnlyList<SeasonMapping> Table);

/// <summary>Stores the user's episode numbering of a show (reversible; never changed by a check).</summary>
/// <param name="shows">Tracked shows.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class SetEpisodeNumberingHandler(ITrackedShowRepository shows, IUnitOfWork unitOfWork, IClock clock, ILogger<SetEpisodeNumberingHandler> logger)
{
    /// <summary>Applies the decision.</summary>
    /// <param name="command">The decision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why the season table was refused.</returns>
    public async Task<Result> HandleAsync(SetEpisodeNumberingCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var show = await SeriesShows.GetOrTrackAsync(shows, command.Show, clock, cancellationToken).ConfigureAwait(false);
        try
        {
            show.SetNumbering(command.Mode, command.Table, clock.UtcNow);
        }
        catch (DomainException ex)
        {
            return Result.Failure(new Error("Series.InvalidNumbering", ex.Message));
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("User numbering for {Show} ({Year}): {Mode}, season table {Table}", show.ShowTitle, show.ShowYear, show.NumberingMode,
            string.Join("; ", show.SeasonTable.Select(r => $"S{r.LocalSeason}E{r.LocalFromEpisode}→S{r.ReferenceSeason}E{r.ReferenceFromEpisode}")));
        return Result.Success();
    }
}

/// <summary>The user enters (or clears, with a blank text) the IMDb id of a show.</summary>
/// <param name="Show">The show.</param>
/// <param name="ImdbText">An IMDb link or <c>tt…</c> id; blank clears it.</param>
public sealed record SetOwnerImdbIdCommand(ShowKey Show, string? ImdbText);

/// <summary>Stores the IMDb id the user entered for a show (used by the IMDb button instead of the reference database's).</summary>
/// <param name="shows">Tracked shows.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class SetOwnerImdbIdHandler(ITrackedShowRepository shows, IUnitOfWork unitOfWork, IClock clock, ILogger<SetOwnerImdbIdHandler> logger)
{
    /// <summary>Applies the decision.</summary>
    /// <param name="command">The decision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success, or why the text is not an IMDb id.</returns>
    public async Task<Result> HandleAsync(SetOwnerImdbIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        string? imdbId = null;
        if (!string.IsNullOrWhiteSpace(command.ImdbText))
        {
            imdbId = ReferenceLink.TryParse(command.ImdbText)?.ImdbId;
            if (imdbId is null)
            {
                return Result.Failure(new Error("Series.InvalidImdb", "Paste an IMDb link or id of the show, e.g. https://www.imdb.com/title/tt1234567/ or tt1234567."));
            }
        }

        var show = await SeriesShows.GetOrTrackAsync(shows, command.Show, clock, cancellationToken).ConfigureAwait(false);
        show.SetOwnerImdbId(imdbId, clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("User IMDb id for {Show} ({Year}): {ImdbId}", show.ShowTitle, show.ShowYear, imdbId ?? "(cleared)");
        return Result.Success();
    }
}

/// <summary>Writes the missing seasons and episodes to CSV in the data folder.</summary>
/// <param name="overview">The completeness overview.</param>
/// <param name="writer">Export writer (data folder only — Rule #1).</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExportSeriesGapsCsvHandler(GetSeriesCompletenessHandler overview, IExportWriter writer, IClock clock, ILogger<ExportSeriesGapsCsvHandler> logger)
{
    /// <summary>File name of the CSV.</summary>
    public const string FileName = "series-gaps.csv";

    /// <summary>Writes the CSV.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="format">CSV format.</param>
    /// <returns>The export result.</returns>
    public async Task<ExportResult> HandleAsync(CancellationToken cancellationToken, CsvFormat? format = null)
    {
        format ??= CsvFormat.Invariant;
        var stopwatch = Stopwatch.StartNew();
        var data = await overview.HandleAsync(cancellationToken).ConfigureAwait(false);
        var folder = writer.CreateFolder($"series-gaps-{clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}");
        var rows = 0;
        using (var csv = folder.CreateText(FileName, byteOrderMark: true))
        {
            await csv.WriteLineAsync(Csv.Line(format, "library", "show", "year", "status", "kind", "season", "episode", "episode_title", "air_date", "aired_in_season"))
                .ConfigureAwait(false);
            foreach (var show in data.Shows.Where(s => !s.IsIgnored))
            {
                foreach (var season in show.Gaps.NewSeasons)
                {
                    await csv.WriteLineAsync(Csv.Line(format, show.LibraryName, show.Key.ShowTitle, show.Key.ShowYear, show.Status, "new season", season.Season,
                        null, null, season.FirstAirDate, season.AiredEpisodes)).ConfigureAwait(false);
                    rows++;
                }

                foreach (var season in show.Gaps.MissingSeasons)
                {
                    await csv.WriteLineAsync(Csv.Line(format, show.LibraryName, show.Key.ShowTitle, show.Key.ShowYear, show.Status, "missing season", season.Season,
                        null, null, season.FirstAirDate, season.AiredEpisodes)).ConfigureAwait(false);
                    rows++;
                }

                foreach (var episode in show.Gaps.MissingEpisodes)
                {
                    await csv.WriteLineAsync(Csv.Line(format, show.LibraryName, show.Key.ShowTitle, show.Key.ShowYear, show.Status, "missing episode", episode.Season,
                        episode.Number, episode.Name, episode.AirDate, null)).ConfigureAwait(false);
                    rows++;
                }
            }
        }

        logger.LogInformation("Exported {Rows} series gaps to {Folder}", rows, folder.AbsolutePath);
        return new ExportResult(folder.AbsolutePath, Path.Combine(folder.AbsolutePath, FileName), rows, stopwatch.Elapsed);
    }
}

/// <summary>Tests the TMDB key (Settings → Online services) — whether TMDB is turned on or not.</summary>
/// <param name="sources">The reference databases.</param>
public sealed class TestMetadataConnectionHandler(MetadataSources sources)
{
    private readonly ISeriesMetadataSource source = sources.BuiltInShowSource(ServiceId.Tmdb);

    /// <summary>Tests the stored key or a candidate key.</summary>
    /// <param name="candidateKey">The key typed in Settings, or <see langword="null"/> for the stored one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A description of the result, or the failure.</returns>
    public async Task<Result<string>> HandleAsync(string? candidateKey, CancellationToken cancellationToken)
    {
        try
        {
            return Result.Success(await source.TestConnectionAsync(candidateKey, cancellationToken).ConfigureAwait(false));
        }
        catch (MetadataSourceException ex)
        {
            return Result.Failure<string>(new Error("Series.ConnectionFailed", ex.Message));
        }
    }
}

/// <summary>Shared lookup of a tracked show.</summary>
internal static class SeriesShows
{
    /// <summary>Loads the tracked show of a catalogue show, or starts tracking it.</summary>
    public static async Task<TrackedShow> GetOrTrackAsync(ITrackedShowRepository shows, ShowKey key, IClock clock, CancellationToken cancellationToken)
    {
        var show = (await shows.GetAllAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(key.Matches);
        if (show is null)
        {
            show = TrackedShow.Track(key.LibraryId, key.ShowTitle, key.ShowYear, clock.UtcNow);
            shows.Add(show);
        }

        return show;
    }
}
