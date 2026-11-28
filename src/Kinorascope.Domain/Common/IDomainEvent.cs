namespace Kinorascope.Domain.Common;

/// <summary>Something that happened in the domain and that other parts of the system may react to.</summary>
public interface IDomainEvent
{
    /// <summary>Gets the moment (UTC) the event happened.</summary>
    DateTime OccurredAtUtc { get; }
}

/// <summary>Implemented by aggregates that collect domain events.</summary>
public interface IHasDomainEvents
{
    /// <summary>Gets the events raised since the aggregate was loaded or last cleared.</summary>
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }

    /// <summary>Removes all collected events (called after they were dispatched).</summary>
    void ClearDomainEvents();
}
