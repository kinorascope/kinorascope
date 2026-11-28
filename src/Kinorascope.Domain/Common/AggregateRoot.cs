namespace Kinorascope.Domain.Common;

/// <summary>
/// Base class for aggregate roots. Collects domain events that are dispatched after a successful commit.
/// </summary>
/// <typeparam name="TId">Strongly-typed identifier.</typeparam>
public abstract class AggregateRoot<TId> : Entity<TId>, IHasDomainEvents
    where TId : struct, IEquatable<TId>
{
    private readonly List<IDomainEvent> _domainEvents = [];

    /// <summary>Initializes a new aggregate root with the given identity.</summary>
    /// <param name="id">The identity of the aggregate.</param>
    protected AggregateRoot(TId id)
        : base(id)
    {
    }

    /// <summary>Parameterless constructor used only by the persistence layer.</summary>
    protected AggregateRoot()
    {
    }

    /// <inheritdoc />
    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents;

    /// <inheritdoc />
    public void ClearDomainEvents() => _domainEvents.Clear();

    /// <summary>Records a domain event to be dispatched after the aggregate is persisted.</summary>
    /// <param name="domainEvent">The event that happened.</param>
    protected void Raise(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }
}
