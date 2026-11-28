namespace Kinorascope.Domain.Common;

/// <summary>
/// Thrown when a domain invariant would be violated. Indicates a programming error or invalid input that should
/// have been validated earlier; expected business failures use <see cref="Result"/> instead.
/// </summary>
public sealed class DomainException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="DomainException"/> class.</summary>
    public DomainException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="DomainException"/> class.</summary>
    /// <param name="message">Description of the violated invariant.</param>
    public DomainException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="DomainException"/> class.</summary>
    /// <param name="message">Description of the violated invariant.</param>
    /// <param name="innerException">The underlying exception.</param>
    public DomainException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
