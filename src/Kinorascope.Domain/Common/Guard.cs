namespace Kinorascope.Domain.Common;

/// <summary>Small helpers that enforce invariants and throw <see cref="DomainException"/> on violation.</summary>
internal static class Guard
{
    /// <summary>Ensures a string is neither null nor whitespace and returns it trimmed.</summary>
    public static string NotBlank(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainException($"{name} must not be empty.");
        }

        return value.Trim();
    }

    /// <summary>Ensures an integer lies within the inclusive range.</summary>
    public static int InRange(int value, int minimum, int maximum, string name)
    {
        if (value < minimum || value > maximum)
        {
            throw new DomainException($"{name} must be between {minimum} and {maximum} (was {value}).");
        }

        return value;
    }

    /// <summary>Ensures a double lies within the inclusive range.</summary>
    public static double InRange(double value, double minimum, double maximum, string name)
    {
        if (double.IsNaN(value) || value < minimum || value > maximum)
        {
            throw new DomainException($"{name} must be between {minimum} and {maximum} (was {value}).");
        }

        return value;
    }

    /// <summary>Ensures a value is not negative.</summary>
    public static long NotNegative(long value, string name)
    {
        if (value < 0)
        {
            throw new DomainException($"{name} must not be negative (was {value}).");
        }

        return value;
    }

    /// <summary>Ensures a date/time is expressed in UTC.</summary>
    public static DateTime Utc(DateTime value, string name)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new DomainException($"{name} must be a UTC timestamp (was {value.Kind}).");
        }

        return value;
    }
}
