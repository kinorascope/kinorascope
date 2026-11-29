using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Kinorascope.Domain.Common;

namespace Kinorascope.Infrastructure.Persistence.Conversions;

/// <summary>Stores a strongly-typed id (a record struct with a <c>Guid Value</c> and a <c>(Guid)</c> constructor) as a GUID.</summary>
/// <typeparam name="TId">The id type.</typeparam>
internal sealed class StronglyTypedIdConverter<TId> : ValueConverter<TId, Guid>
    where TId : struct, IStronglyTypedId
{
    /// <summary>Initializes a new instance of the <see cref="StronglyTypedIdConverter{TId}"/> class.</summary>
    public StronglyTypedIdConverter()
        : base(ToProvider(), FromProvider())
    {
    }

    private static Expression<Func<TId, Guid>> ToProvider()
    {
        var id = Expression.Parameter(typeof(TId), "id");
        return Expression.Lambda<Func<TId, Guid>>(Expression.Property(id, nameof(IStronglyTypedId.Value)), id);
    }

    private static Expression<Func<Guid, TId>> FromProvider()
    {
        var value = Expression.Parameter(typeof(Guid), "value");
        var constructor = typeof(TId).GetConstructor([typeof(Guid)])
                          ?? throw new InvalidOperationException($"{typeof(TId).Name} needs a (Guid) constructor.");
        return Expression.Lambda<Func<Guid, TId>>(Expression.New(constructor, value), value);
    }
}

/// <summary>Stores a <see cref="QualityScore"/> as integer tenths (0–100).</summary>
internal sealed class QualityScoreConverter : ValueConverter<QualityScore, int>
{
    /// <summary>Initializes a new instance of the <see cref="QualityScoreConverter"/> class.</summary>
    public QualityScoreConverter()
        : base(score => score.Tenths, tenths => QualityScore.FromTenths(tenths))
    {
    }
}

/// <summary>Marks every <see cref="DateTime"/> read from SQLite as UTC (the domain only stores UTC).</summary>
internal sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
{
    /// <summary>Initializes a new instance of the <see cref="UtcDateTimeConverter"/> class.</summary>
    public UtcDateTimeConverter()
        : base(value => value.ToUniversalTime(), value => DateTime.SpecifyKind(value, DateTimeKind.Utc))
    {
    }
}

/// <summary>Stores a list of strings as one text column separated by <c>|</c>.</summary>
internal sealed class StringListConverter : ValueConverter<IReadOnlyList<string>, string>
{
    private const char Separator = '|';

    /// <summary>Initializes a new instance of the <see cref="StringListConverter"/> class.</summary>
    public StringListConverter()
        : base(list => string.Join(Separator, list), text => Split(text))
    {
    }

    /// <summary>Gets a comparer that compares list contents.</summary>
    public static ValueComparer<IReadOnlyList<string>> Comparer { get; } = new(
        (a, b) => (a == null && b == null) || (a != null && b != null && a.SequenceEqual(b)),
        list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode(StringComparison.Ordinal))),
        list => list.ToList());

    private static IReadOnlyList<string> Split(string text) =>
        text.Split(Separator, StringSplitOptions.RemoveEmptyEntries).ToList();
}

/// <summary>Stores a <see cref="ServiceId"/> as its text (<c>tmdb</c>, <c>tvmaze</c> …).</summary>
internal sealed class ServiceIdConverter : ValueConverter<ServiceId, string>
{
    /// <summary>Initializes a new instance of the <see cref="ServiceIdConverter"/> class.</summary>
    public ServiceIdConverter()
        : base(id => id.Value, value => new ServiceId(value))
    {
    }
}

/// <summary>Stores a value object as a JSON text column (used for nested, rarely queried data).</summary>
/// <typeparam name="T">The value type.</typeparam>
internal sealed class JsonValueConverter<T> : ValueConverter<T, string>
    where T : class
{
    /// <summary>Initializes a new instance of the <see cref="JsonValueConverter{T}"/> class.</summary>
    public JsonValueConverter()
        : base(value => JsonSerializer.Serialize(value, PersistenceJson.Options), json => Deserialize(json))
    {
    }

    /// <summary>Gets a comparer based on the JSON representation.</summary>
    public static ValueComparer<T> Comparer { get; } = new(
        (a, b) => JsonSerializer.Serialize(a, PersistenceJson.Options) == JsonSerializer.Serialize(b, PersistenceJson.Options),
        value => value == null ? 0 : JsonSerializer.Serialize(value, PersistenceJson.Options).GetHashCode(StringComparison.Ordinal),
        value => Deserialize(JsonSerializer.Serialize(value, PersistenceJson.Options)));

    private static T Deserialize(string json) =>
        JsonSerializer.Deserialize<T>(json, PersistenceJson.Options) ?? throw new InvalidOperationException($"Invalid {typeof(T).Name} JSON.");
}

/// <summary>JSON options of the persistence layer.</summary>
internal static class PersistenceJson
{
    /// <summary>Gets the shared options (camelCase, enums as strings).</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
