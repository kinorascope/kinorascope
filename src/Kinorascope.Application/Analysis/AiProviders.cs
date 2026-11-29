using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Analysis;

/// <summary>
/// The AI providers the edition built in, as the user set them: the ones turned on, in the user's order for
/// <see cref="ServiceCapability.VisionAssessment"/> (by default the Anthropic API, then Claude Code), and each one's guard
/// before a call (Claude Code: the plan's ceilings; the API: its spending limits). Every adapter adds its <see cref="IVisionQualityAssessor"/>.
/// </summary>
/// <param name="assessors">Every registered assessor.</param>
/// <param name="guards">Every provider's guard.</param>
/// <param name="registry">The services, their switches and their order.</param>
public sealed class AiProviders(IEnumerable<IVisionQualityAssessor> assessors, IEnumerable<IAiCallGuard> guards, OnlineServiceRegistry registry)
{
    private readonly IReadOnlyList<IVisionQualityAssessor> _assessors = [.. assessors];
    private readonly IReadOnlyList<IAiCallGuard> _guards = [.. guards];

    /// <summary>Returns the providers turned on that can be asked (<see cref="IVisionQualityAssessor.IsConfigured"/>), in order.</summary>
    /// <returns>The providers (empty when none can).</returns>
    public IReadOnlyList<IVisionQualityAssessor> Ready() =>
        [.. registry.Order(ServiceCapability.VisionAssessment)
            .Select(service => _assessors.FirstOrDefault(assessor => assessor.Service == service))
            .OfType<IVisionQualityAssessor>()
            .Where(assessor => assessor.IsConfigured)];

    /// <summary>Checks a call with its provider's guard; a provider without one may always be asked.</summary>
    /// <param name="service">The provider.</param>
    /// <param name="request">The call.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it may.</returns>
    public Task<AiCallPermission> CheckAsync(ServiceId service, VisionAssessmentRequest request, CancellationToken cancellationToken) =>
        _guards.FirstOrDefault(guard => guard.Service == service) is { } guard
            ? guard.CheckAsync(request, cancellationToken)
            : Task.FromResult(AiCallPermission.Allowed);
}
