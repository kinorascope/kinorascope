namespace Kinorascope.Application.Abstractions;

/// <summary>
/// Encrypts small secrets (the TMDB key) for the current Windows user before they are stored in <c>settings.json</c>. A secret
/// is never written or logged in plain text.
/// </summary>
public interface ISecretProtector
{
    /// <summary>Encrypts a secret.</summary>
    /// <param name="secret">The secret.</param>
    /// <returns>The protected value (base64).</returns>
    string Protect(string secret);

    /// <summary>Decrypts a protected value.</summary>
    /// <param name="protectedValue">The protected value.</param>
    /// <returns>The secret, or <see langword="null"/> when the value is empty or cannot be decrypted (other user / machine).</returns>
    string? Unprotect(string? protectedValue);
}
