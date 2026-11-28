using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// A duplicate group the user keeps as it is — <i>Keep all copies</i>: two versions of a film on purpose. It hides
/// the group only while exactly the same copies exist; a copy added or gone shows the group again.
/// </summary>
public sealed class DuplicateIgnore : Entity<DuplicateIgnoreId>
{
    private DuplicateIgnore(DuplicateIgnoreId id, string groupKey, string itemsKey, DateTime createdAtUtc)
        : base(id)
    {
        GroupKey = groupKey;
        ItemsKey = itemsKey;
        CreatedAtUtc = createdAtUtc;
    }

    private DuplicateIgnore()
    {
        GroupKey = string.Empty;
        ItemsKey = string.Empty;
    }

    /// <summary>Gets the group's key (<see cref="DuplicateGroup.Key"/>).</summary>
    public string GroupKey { get; private set; }

    /// <summary>Gets the ids of the copies kept (<see cref="DuplicateGroup.ItemsKey"/>).</summary>
    public string ItemsKey { get; private set; }

    /// <summary>Gets when the user kept the group (UTC).</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Keeps a group as it is.</summary>
    /// <param name="group">The group.</param>
    /// <param name="createdAtUtc">Now (UTC).</param>
    /// <returns>The record.</returns>
    public static DuplicateIgnore Keep(DuplicateGroup group, DateTime createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(group);
        return new DuplicateIgnore(DuplicateIgnoreId.New(), group.Key, group.ItemsKey, createdAtUtc);
    }

    /// <summary>Returns whether this record hides a group (the same key and exactly the same copies).</summary>
    /// <param name="group">The group.</param>
    /// <returns><see langword="true"/> when the group is kept as it is.</returns>
    public bool Covers(DuplicateGroup group) =>
        group is not null && string.Equals(GroupKey, group.Key, StringComparison.Ordinal) && string.Equals(ItemsKey, group.ItemsKey, StringComparison.Ordinal);
}
