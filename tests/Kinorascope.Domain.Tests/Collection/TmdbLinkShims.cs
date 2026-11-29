using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Tests.Collection;

/// <summary>
/// The members the collection tests were written against before the links to the services: each reads or changes the subject's
/// <b>TMDB</b> link, exactly as the aggregates did when TMDB was their only service — so every earlier test keeps checking the same
/// behaviour, now through the link. New tests of several services use the links directly.
/// </summary>
internal static class TmdbLinkShims
{
    extension(TrackedShow show)
    {
        public ShowLink? Tmdb => show.LinkAt(ServiceId.Tmdb);

        public ShowMatchState MatchState => show.Tmdb?.State ?? ShowMatchState.Unchecked;

        public int? ExternalId => show.Tmdb?.NumericId();

        public string? ExternalName => show.Tmdb?.Name;

        public string? ImdbId => show.Tmdb?.Facts?.ImdbId;

        public double? MatchSimilarity => show.Tmdb?.Similarity;

        public IReadOnlyList<LinkCandidate> Candidates => show.Tmdb?.Candidates ?? [];

        public ShowStatus Status => show.Tmdb?.Status ?? ShowStatus.Unknown;

        public DateOnly? FirstAirDate => show.Tmdb?.Facts?.FirstAirDate;

        public DateOnly? LastAirDate => show.Tmdb?.Facts?.LastAirDate;

        public NextEpisodeInfo? NextEpisode => show.Tmdb?.Facts?.Next;

        public IReadOnlyList<ReferenceEpisode> Episodes => show.Tmdb?.Episodes ?? [];

        public DateTime? CheckedAtUtc => show.Tmdb?.CheckedAtUtc;

        public string? LastError => show.Tmdb?.LastError;

        public DateTime? SearchedAtUtc => show.Tmdb?.SearchedAtUtc;

        public DateTime? TmdbDataRemovedAtUtc => show.Tmdb?.DataRemovedAtUtc;

        public bool IsLinked => show.Tmdb?.IsLinked ?? false;

        public bool IsOwnerDecision => show.Tmdb?.IsOwnerDecision ?? false;

        public bool HoldsTmdbData => show.Tmdb?.HoldsData ?? false;

        public DateTime? TmdbDataObtainedAtUtc => show.Tmdb?.DataObtainedAtUtc;

        public bool ApplyAutomaticMatch(ShowMatchDecision decision, DateTime nowUtc) => show.ApplyAutomaticMatch(ServiceId.Tmdb, decision, nowUtc);

        public void Confirm(int externalId, string name, DateTime nowUtc) => show.Confirm(ServiceId.Tmdb, externalId, name, nowUtc);

        public void MarkNotListed(DateTime nowUtc) => show.MarkNotListed(ServiceId.Tmdb, nowUtc);

        public void ResetMatch(DateTime nowUtc) => show.ResetMatch(ServiceId.Tmdb, nowUtc);

        public void ApplyReference(ShowReference reference, DateTime nowUtc) => show.ApplyReference(ServiceId.Tmdb, reference, nowUtc);

        public void RecordCheckFailure(string error, DateTime nowUtc) => show.RecordCheckFailure(ServiceId.Tmdb, error, nowUtc);

        public bool RemoveTmdbData(DateTime nowUtc) => show.RemoveServiceData(ServiceId.Tmdb, nowUtc);
    }

    extension(TrackedFilm film)
    {
        public FilmLink? Tmdb => film.LinkAt(ServiceId.Tmdb);

        public ShowMatchState MatchState => film.Tmdb?.State ?? ShowMatchState.Unchecked;

        public LinkSource MatchSource => film.Tmdb?.Source ?? LinkSource.Search;

        public string? MediaServerId => film.ServerKey;

        public int? ExternalId => film.Tmdb?.NumericId();

        public string? ExternalTitle => film.Tmdb?.Name;

        public double? MatchSimilarity => film.Tmdb?.Similarity;

        public int? CollectionId => film.Tmdb?.SeriesId is { } id ? int.Parse(id, System.Globalization.CultureInfo.InvariantCulture) : null;

        public string? CollectionName => film.Tmdb?.SeriesName;

        public int? RuntimeMinutes => film.Tmdb?.RuntimeMinutes;

        public DateTime? CheckedAtUtc => film.Tmdb?.CheckedAtUtc;

        public string? LastError => film.Tmdb?.LastError;

        public IReadOnlyList<LinkCandidate> Candidates => film.Tmdb?.Candidates ?? [];

        public DateTime? SearchedAtUtc => film.Tmdb?.SearchedAtUtc;

        public DateTime? TmdbDataRemovedAtUtc => film.Tmdb?.DataRemovedAtUtc;

        public bool IsLinked => film.Tmdb?.IsLinked ?? false;

        public bool IsOwnerDecision => film.Tmdb?.IsOwnerDecision ?? false;

        public bool HoldsTmdbData => film.Tmdb?.HoldsData ?? false;

        public DateTime? TmdbDataObtainedAtUtc => film.Tmdb?.DataObtainedAtUtc;

        public bool ApplyAutomaticMatch(ShowMatchDecision decision, DateTime nowUtc) => film.ApplyAutomaticMatch(ServiceId.Tmdb, decision, nowUtc);

        public bool ApplyServerMatch(int externalId, string? title, string serverId, DateTime nowUtc) =>
            film.ApplyServerMatch(ServiceId.Tmdb, externalId, title, serverId, nowUtc);

        public void Confirm(int externalId, string title, DateTime nowUtc) => film.Confirm(ServiceId.Tmdb, externalId, title, nowUtc);

        public void MarkNotListed(DateTime nowUtc) => film.MarkNotListed(ServiceId.Tmdb, nowUtc);

        public void ResetMatch(DateTime nowUtc) => film.ResetMatch(ServiceId.Tmdb, nowUtc);

        public void Reject(DateTime nowUtc) => film.Reject(ServiceId.Tmdb, nowUtc);

        public void ApplyDetails(FilmReference reference, DateTime nowUtc) => film.ApplyDetails(ServiceId.Tmdb, reference, nowUtc);

        public void RecordCheckFailure(string error, DateTime nowUtc) => film.RecordCheckFailure(ServiceId.Tmdb, error, nowUtc);

        public bool RemoveTmdbData(DateTime nowUtc) => film.RemoveServiceData(ServiceId.Tmdb, nowUtc);
    }

    extension(FilmCollection collection)
    {
        public DateTime? TmdbDataRemovedAtUtc => collection.DataRemovedAtUtc;

        public bool HoldsTmdbData => collection.HoldsData;

        public DateTime? TmdbDataObtainedAtUtc => collection.DataObtainedAtUtc;

        public bool RemoveTmdbData(DateTime nowUtc) => collection.RemoveData(nowUtc);

        public void SetPartIgnored(int externalId, bool ignored) =>
            collection.SetPartIgnored(externalId.ToString(System.Globalization.CultureInfo.InvariantCulture), ignored);
    }

    extension(FilmCollection)
    {
        public static FilmCollection Read(CollectionReference reference, DateTime nowUtc) => FilmCollection.Read(ServiceId.Tmdb, reference, nowUtc);
    }
}
