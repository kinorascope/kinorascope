using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;

namespace Kinorascope.Infrastructure.Security;

/// <summary>
/// Protects secrets with Windows DPAPI for the current user (<see cref="DataProtectionScope.CurrentUser"/>): the value in
/// <c>settings.json</c> can only be decrypted by the same Windows account — a copied data folder on another account or
/// machine asks for the key again.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed class DpapiSecretProtector(ILogger<DpapiSecretProtector> logger) : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Kinorascope.Secret.v1");

    /// <inheritdoc />
    public string Protect(string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret.Trim()), Entropy, DataProtectionScope.CurrentUser));
    }

    /// <inheritdoc />
    public string? Unprotect(string? protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            logger.LogWarning("A stored secret cannot be decrypted for this Windows user ({Error}); enter it again in Settings", ex.GetType().Name);
            return null;
        }
    }
}
