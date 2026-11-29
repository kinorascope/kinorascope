using Anthropic;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Settings;

namespace Kinorascope.Infrastructure.AnthropicApi;

/// <summary>
/// The user's key and the SDK client made from it. The key is the one stored in Settings (DPAPI) — or <c>KINORASCOPE_ANTHROPIC_KEY</c> for
/// tooling; nothing else is read: the client is always made with that key, so the SDK reads no credential from the environment. One client
/// per key and timeout, made again when either changes.
/// </summary>
/// <param name="settings">The settings (the encrypted key).</param>
/// <param name="protector">DPAPI.</param>
public sealed class AnthropicApiClients(ISettingsStore settings, ISecretProtector protector) : IDisposable
{
    /// <summary>The variable a tool sets the key with (never the user's <c>ANTHROPIC_API_KEY</c>).</summary>
    public const string KeyOverrideVariable = "KINORASCOPE_ANTHROPIC_KEY";

    private readonly Lock _gate = new();
    private (string Key, TimeSpan Timeout, AnthropicClient Client)? _current;

    /// <summary>Gets or sets the HTTP client the SDK sends through — tests answer in the API's format without the network; the SDK's own otherwise.</summary>
    public Func<HttpClient>? HttpClientFactory { get; set; }

    /// <summary>Gets or sets how often the SDK retries a passing failure (429, 5xx, the network) on its own — tests set 0.</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>Returns the key, when one is set.</summary>
    /// <returns>The key, or <see langword="null"/>.</returns>
    public string? CurrentKey()
    {
        var overrideKey = Environment.GetEnvironmentVariable(KeyOverrideVariable);
        return !string.IsNullOrWhiteSpace(overrideKey) ? overrideKey.Trim() : NullIfBlank(protector.Unprotect(settings.Current.AnthropicApi.KeyProtected));
    }

    /// <summary>Returns the client for a key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="timeout">The time one call may take.</param>
    /// <returns>The client (shared — never disposed by the caller).</returns>
    public AnthropicClient For(string key, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            if (_current is { } current && current.Key == key && current.Timeout == timeout)
            {
                return current.Client;
            }

            // The previous client is not disposed here: a call of another worker may still run on it (the GC takes it afterwards).
            var client = HttpClientFactory is { } factory
                ? new AnthropicClient { ApiKey = key, Timeout = timeout, MaxRetries = MaxRetries, HttpClient = factory() }
                : new AnthropicClient { ApiKey = key, Timeout = timeout, MaxRetries = MaxRetries };
            _current = (key, timeout, client);
            return client;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _current?.Client.Dispose();
            _current = null;
        }
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
