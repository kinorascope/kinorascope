namespace Kinorascope.Domain.Common;

/// <summary>A machine-readable error code with a human-readable English message.</summary>
/// <param name="Code">Stable code, e.g. <c>Library.PathOverlaps</c>.</param>
/// <param name="Message">Description for logs and the UI.</param>
public sealed record Error(string Code, string Message)
{
    /// <inheritdoc />
    public override string ToString() => $"{Code}: {Message}";
}

/// <summary>Outcome of an operation that can fail for expected (business) reasons.</summary>
public class Result
{
    /// <summary>Initializes a new result.</summary>
    /// <param name="error">The error, or <see langword="null"/> for success.</param>
    protected Result(Error? error)
    {
        Error = error;
    }

    /// <summary>Gets a value indicating whether the operation succeeded.</summary>
    public bool IsSuccess => Error is null;

    /// <summary>Gets a value indicating whether the operation failed.</summary>
    public bool IsFailure => Error is not null;

    /// <summary>Gets the error of a failed operation.</summary>
    public Error? Error { get; }

    /// <summary>Creates a successful result.</summary>
    /// <returns>A success.</returns>
    public static Result Success() => new(null);

    /// <summary>Creates a failed result.</summary>
    /// <param name="error">Why the operation failed.</param>
    /// <returns>A failure.</returns>
    public static Result Failure(Error error) => new(error ?? throw new ArgumentNullException(nameof(error)));

    /// <summary>Creates a successful result carrying a value.</summary>
    /// <typeparam name="T">Type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>A success.</returns>
    public static Result<T> Success<T>(T value) => Result<T>.Success(value);

    /// <summary>Creates a failed result of the given value type.</summary>
    /// <typeparam name="T">Type of the value.</typeparam>
    /// <param name="error">Why the operation failed.</param>
    /// <returns>A failure.</returns>
    public static Result<T> Failure<T>(Error error) => Result<T>.Failure(error);
}

/// <summary>Outcome of an operation that returns a value or fails for expected reasons.</summary>
/// <typeparam name="T">Type of the value.</typeparam>
public sealed class Result<T> : Result
{
    private readonly T? _value;

    private Result(T? value, Error? error)
        : base(error)
    {
        _value = value;
    }

    /// <summary>Gets the value of a successful result.</summary>
    /// <exception cref="InvalidOperationException">The result is a failure.</exception>
    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Cannot read the value of a failed result ({Error}).");

    /// <summary>Creates a successful result.</summary>
    /// <param name="value">The value.</param>
    /// <returns>A success.</returns>
    public static Result<T> Success(T value) => new(value, null);

    /// <summary>Creates a failed result.</summary>
    /// <param name="error">Why the operation failed.</param>
    /// <returns>A failure.</returns>
    public static new Result<T> Failure(Error error) => new(default, error ?? throw new ArgumentNullException(nameof(error)));
}
