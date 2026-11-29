using Kinorascope.Domain.Common;

namespace Kinorascope.Application.OnlineServices;

/// <summary>The edition the app was built as.</summary>
public enum AppEdition
{
    /// <summary>The Store edition — the default build: no TMDB, no Claude Code.</summary>
    Store = 0,

    /// <summary>The Full edition: everything (the developer's own builds; a self-build with <c>-p:KinorascopeEdition=Full</c>).</summary>
    Full = 1,
}

/// <summary>
/// The edition and the services it built in (one <see cref="ServicePlugin"/> per adapter registered), and from them which features
/// the edition can offer at all. A feature no built-in service can serve is not part of the edition — its page and settings are hidden.
/// </summary>
public sealed class EditionInfo
{
    /// <summary>Initializes a new instance of the <see cref="EditionInfo"/> class.</summary>
    /// <param name="edition">The edition (set by the composition root from the build's constant).</param>
    /// <param name="services">The services registered by the adapters built in.</param>
    public EditionInfo(AppEdition edition, IEnumerable<ServicePlugin> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Edition = edition;
        Services = services.GroupBy(service => service.Id).Select(group => group.First()).ToList();
    }

    /// <summary>Gets the edition.</summary>
    public AppEdition Edition { get; }

    /// <summary>Gets the services built in, one per id.</summary>
    public IReadOnlyList<ServicePlugin> Services { get; }

    /// <summary>Returns whether a service is built in.</summary>
    /// <param name="id">The service.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool Has(ServiceId id) => Services.Any(service => service.Id == id);

    /// <summary>Returns whether the edition can offer a feature at all (some built-in services together serve it).</summary>
    /// <param name="feature">The feature.</param>
    /// <returns><see langword="true"/> when it can.</returns>
    public bool Offers(AppFeature feature) => FeatureNeeds.IsServed(feature, Services);
}
