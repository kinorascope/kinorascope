using Kinorascope.Application.Settings;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.OnlineServices;

/// <summary>Whether a feature can work with the services the edition built in and the user turned on.</summary>
public enum FeatureState
{
    /// <summary>Some services turned on serve it.</summary>
    Available = 0,

    /// <summary>The edition can serve it, but every service that could is turned off.</summary>
    TurnedOff = 1,

    /// <summary>No service the edition built in can serve it.</summary>
    NotInEdition = 2,
}

/// <summary>
/// The order in which services answer for one capability: the user's saved order first (the services in it that exist and
/// are on), then the other services that supply the capability in the default order. Pure.
/// </summary>
public static class ServiceOrderPolicy
{
    /// <summary>The default order where the user saved none: Anthropic's API before Claude Code, TMDB before the free
    /// services, Plex last.</summary>
    public static IReadOnlyList<ServiceId> DefaultOrder { get; } =
        [ServiceId.AnthropicApi, ServiceId.ClaudeCode, ServiceId.Tmdb, ServiceId.TvMaze, ServiceId.Wikidata, ServiceId.Plex];

    /// <summary>Orders the services that supply a capability.</summary>
    /// <param name="supplying">The services that supply it (built in).</param>
    /// <param name="saved">The user's saved order (service ids), or <see langword="null"/>.</param>
    /// <param name="isOn">Whether a service is on.</param>
    /// <returns>The services that are on, in order.</returns>
    public static IReadOnlyList<ServiceId> Order(IEnumerable<ServiceId> supplying, IEnumerable<string>? saved, Func<ServiceId, bool> isOn)
    {
        ArgumentNullException.ThrowIfNull(supplying);
        ArgumentNullException.ThrowIfNull(isOn);
        var available = supplying.Distinct().ToList();
        var ordered = new List<ServiceId>();
        foreach (var id in saved ?? [])
        {
            var match = available.FirstOrDefault(service => service.Value == id);
            if (match.Value.Length > 0 && !ordered.Contains(match))
            {
                ordered.Add(match);
            }
        }

        ordered.AddRange(available.Where(service => !ordered.Contains(service)).OrderBy(Rank));
        return ordered.Where(isOn).ToList();
    }

    private static int Rank(ServiceId service)
    {
        var index = DefaultOrder.ToList().IndexOf(service);
        return index < 0 ? int.MaxValue : index;
    }
}

/// <summary>
/// The services the edition built in, which of them the user turned on, their order per capability and from that which features
/// work. Plex is on when Settings → <i>Film ids from Plex</i> is; every other built-in service is on unless the user turned it off.
/// Reads the settings each time — a saved change counts at once.
/// </summary>
/// <param name="edition">The edition and its built-in services.</param>
/// <param name="settings">The settings (services turned off, the order).</param>
public sealed class OnlineServiceRegistry(EditionInfo edition, ISettingsStore settings)
{
    /// <summary>Gets the services the edition built in, in the default order.</summary>
    public IReadOnlyList<ServicePlugin> BuiltIn { get; } = [.. edition.Services.OrderBy(service => ServiceOrderPolicy.DefaultOrder.ToList().IndexOf(service.Id) is var i && i < 0 ? int.MaxValue : i)];

    /// <summary>Gets the edition.</summary>
    public EditionInfo Edition => edition;

    /// <summary>Returns whether a service is built in and turned on.</summary>
    /// <param name="service">The service.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsOn(ServiceId service) => IsOn(service, settings.Current);

    /// <summary>Returns whether a service is built in and turned on in the given settings (Settings' page before saving).</summary>
    /// <param name="service">The service.</param>
    /// <param name="current">The settings.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsOn(ServiceId service, AppSettings current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return edition.Has(service) &&
               (service == ServiceId.Plex ? current.Metadata.UsePlexIds : !current.Services.Off.Contains(service.Value, StringComparer.Ordinal));
    }

    /// <summary>Returns whether the user turned a built-in service off (a service the edition lacks is not "turned off").</summary>
    /// <param name="service">The service.</param>
    /// <returns><see langword="true"/> when it is built in and off.</returns>
    public bool IsTurnedOff(ServiceId service) => edition.Has(service) && !IsOn(service);

    /// <summary>Returns the services that answer for a capability, in order (only the ones turned on).</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The services.</returns>
    public IReadOnlyList<ServiceId> Order(ServiceCapability capability) => Order(capability, settings.Current);

    /// <summary>Returns the services that answer for a capability in the given settings, in order (only the ones turned on).</summary>
    /// <param name="capability">The capability.</param>
    /// <param name="current">The settings.</param>
    /// <returns>The services.</returns>
    public IReadOnlyList<ServiceId> Order(ServiceCapability capability, AppSettings current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return ServiceOrderPolicy.Order(
            BuiltIn.Where(service => service.Capabilities.Contains(capability)).Select(service => service.Id),
            current.Services.Order.GetValueOrDefault(capability.ToString()),
            service => IsOn(service, current));
    }

    /// <summary>Returns whether a feature works with the services turned on.</summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The state.</returns>
    public FeatureState State(AppFeature feature) => State(feature, settings.Current);

    /// <summary>Returns whether a feature works with the services turned on in the given settings.</summary>
    /// <param name="feature">The feature.</param>
    /// <param name="current">The settings.</param>
    /// <returns>The state.</returns>
    public FeatureState State(AppFeature feature, AppSettings current) =>
        !edition.Offers(feature) ? FeatureState.NotInEdition
        : FeatureNeeds.IsServed(feature, BuiltIn.Where(service => IsOn(service.Id, current))) ? FeatureState.Available
        : FeatureState.TurnedOff;

    /// <summary>Returns the built-in services a feature can work with (to name in a "turn on …" hint).</summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The services.</returns>
    public IReadOnlyList<ServiceId> Contributors(AppFeature feature) => FeatureNeeds.Contributors(feature, BuiltIn);

    /// <summary>Returns the built-in services a feature uses when they are on (Settings' <i>Used for</i>).</summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The services.</returns>
    public IReadOnlyList<ServiceId> Users(AppFeature feature) => FeatureNeeds.Users(feature, BuiltIn);
}
