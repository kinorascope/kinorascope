using Microsoft.Extensions.Logging;
using Kinorascope.Application.Usage;

namespace Kinorascope.Infrastructure.AnthropicApi;

/// <summary>Tests an Anthropic API key by listing the models — a call the API does not charge for.</summary>
/// <param name="clients">The key and the SDK client.</param>
/// <param name="logger">Logger.</param>
public sealed class AnthropicApiKeyTester(AnthropicApiClients clients, ILogger<AnthropicApiKeyTester> logger) : IApiKeyTester
{
    /// <inheritdoc />
    public async Task<ApiKeyTestResult> TestAsync(string? candidateKey, CancellationToken cancellationToken)
    {
        var key = string.IsNullOrWhiteSpace(candidateKey) ? clients.CurrentKey() : candidateKey.Trim();
        if (key is null)
        {
            return new ApiKeyTestResult(false, "No key to test — type one first.");
        }

        try
        {
            var page = await clients.For(key, TimeSpan.FromSeconds(30)).Models.List(cancellationToken: cancellationToken).ConfigureAwait(false);
            var models = page.Items.Select(model => model.ID).Where(id => id.StartsWith("claude-", StringComparison.Ordinal)).ToList();
            logger.LogInformation("Anthropic API key tested: accepted, {Models} models listed", models.Count);
            return new ApiKeyTestResult(true, $"The key works: {models.Count} models available.");
        }
        catch (Exception ex) when (AnthropicApiVisionAssessor.Classify(ex) is { } failure)
        {
            logger.LogInformation("Anthropic API key tested: {Failure} {Message}", failure.Kind, failure.Message);
            return new ApiKeyTestResult(false, failure.Message);
        }
    }
}
