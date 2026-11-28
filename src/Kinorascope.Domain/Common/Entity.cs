namespace Kinorascope.Domain.Common;

/// <summary>
/// Base class for entities. Two entities are equal when they have the same type and the same identity.
/// </summary>
/// <typeparam name="TId">Strongly-typed identifier.</typeparam>
public abstract class Entity<TId> : IEquatable<Entity<TId>>
    where TId : struct, IEquatable<TId>
{
    /// <summary>Initializes a new entity with the given identity.</summary>
    /// <param name="id">The identity of the entity.</param>
    protected Entity(TId id)
    {
        Id = id;
    }

    /// <summary>Parameterless constructor used only by the persistence layer.</summary>
    protected Entity()
    {
    }

    /// <summary>Gets the identity of the entity.</summary>
    public TId Id { get; private set; }

    /// <inheritdoc />
    public bool Equals(Entity<TId>? other) =>
        other is not null && other.GetType() == GetType() && other.Id.Equals(Id);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Entity<TId> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(GetType(), Id);
}
