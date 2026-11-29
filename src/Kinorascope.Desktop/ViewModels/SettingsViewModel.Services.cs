using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Settings → <i>Online services</i>: each built-in service on / off, the order per capability, what works.</summary>
public sealed partial class SettingsViewModel
{
    private OnlineServiceRegistry? _registry;

    /// <summary>Gets the services the edition built in, with their switches.</summary>
    public ObservableCollection<ServiceRow> ServiceRows { get; } = [];

    /// <summary>Gets the capabilities more than one built-in service supplies, with their order.</summary>
    public ObservableCollection<ServiceOrderRow> OrderRows { get; } = [];

    /// <summary>Gets the features the edition offers and whether they work with the services turned on.</summary>
    public ObservableCollection<FeatureRow> FeatureRows { get; } = [];

    /// <summary>Gets a value indicating whether any capability has an order to choose.</summary>
    public bool HasOrderRows => OrderRows.Count > 0;

    /// <summary>Fills the services' rows from the edition and the settings being edited.</summary>
    /// <param name="registry">The registry of the services.</param>
    private void InitializeServices(OnlineServiceRegistry registry)
    {
        _registry = registry;
        FillServices();
    }

    private void FillServices()
    {
        if (_registry is not { } registry)
        {
            return;
        }

        ServiceRows.Clear();
        foreach (var plugin in registry.BuiltIn)
        {
            var usedFor = FeatureNeeds.Features.Where(feature => registry.Edition.Offers(feature) && registry.Users(feature).Contains(plugin.Id))
                .Select(ServiceTexts.Feature).ToList();
            ServiceRows.Add(new ServiceRow(
                plugin.Id,
                ServiceTexts.Name(plugin.Id),
                ServiceTexts.Sends(plugin.Id),
                usedFor.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Services_UsedFor, string.Join(", ", usedFor)) : Strings.Services_UsedForNothing,
                registry.IsOn(plugin.Id, Settings),
                SetServiceOn));
        }

        OrderRows.Clear();
        foreach (var capability in Enum.GetValues<ServiceCapability>())
        {
            var supplying = registry.BuiltIn.Where(plugin => plugin.Capabilities.Contains(capability)).Select(plugin => plugin.Id).ToList();
            if (supplying.Count < 2)
            {
                continue;
            }

            var order = ServiceOrderPolicy.Order(supplying, Settings.Services.Order.GetValueOrDefault(capability.ToString()), _ => true);
            OrderRows.Add(new ServiceOrderRow(capability, ServiceTexts.Capability(capability), order, SaveOrder));
        }

        OnPropertyChanged(nameof(HasOrderRows));
        FillFeatures();
    }

    private void FillFeatures()
    {
        if (_registry is not { } registry)
        {
            return;
        }

        FeatureRows.Clear();
        foreach (var feature in FeatureNeeds.Features.Where(registry.Edition.Offers))
        {
            var contributors = registry.Contributors(feature);
            var works = registry.State(feature, Settings) == FeatureState.Available;
            FeatureRows.Add(new FeatureRow(
                ServiceTexts.Feature(feature),
                string.Format(CultureInfo.CurrentCulture, Strings.Services_FeatureServices, ServiceTexts.Names(registry.Users(feature))),
                works ? Strings.Services_FeatureWorks : string.Format(CultureInfo.CurrentCulture, Strings.Services_FeatureOff, ServiceTexts.Names(contributors, " / ")),
                works));
        }
    }

    /// <summary>A switch changed: the service goes on the edited settings' list (Plex has its own setting), the features follow.</summary>
    private void SetServiceOn(ServiceId service, bool on)
    {
        if (service == ServiceId.Plex)
        {
            Settings.Metadata.UsePlexIds = on;
        }
        else
        {
            Settings.Services.Off.RemoveAll(id => id == service.Value);
            if (!on)
            {
                Settings.Services.Off.Add(service.Value);
            }
        }

        FillFeatures();
    }

    private void SaveOrder(ServiceCapability capability, IReadOnlyList<ServiceId> order) =>
        Settings.Services.Order[capability.ToString()] = [.. order.Select(service => service.Value)];
}

/// <summary>One built-in service in Settings → <i>Online services</i>.</summary>
public sealed partial class ServiceRow : ObservableObject
{
    private readonly Action<ServiceId, bool> _changed;

    /// <summary>Initializes a new instance of the <see cref="ServiceRow"/> class.</summary>
    /// <param name="id">The service.</param>
    /// <param name="name">Its name.</param>
    /// <param name="sendsText">What it sends.</param>
    /// <param name="usedForText">What it is used for.</param>
    /// <param name="isOn">Whether it is on.</param>
    /// <param name="changed">Called when the switch changes.</param>
    public ServiceRow(ServiceId id, string name, string sendsText, string usedForText, bool isOn, Action<ServiceId, bool> changed)
    {
        Id = id;
        Name = name;
        SendsText = sendsText;
        UsedForText = usedForText;
        _changed = changed;
        IsOn = isOn;
    }

    /// <summary>Gets the service.</summary>
    public ServiceId Id { get; }

    /// <summary>Gets its name.</summary>
    public string Name { get; }

    /// <summary>Gets what it sends.</summary>
    public string SendsText { get; }

    /// <summary>Gets what it is used for.</summary>
    public string UsedForText { get; }

    /// <summary>Gets or sets a value indicating whether it is on.</summary>
    [ObservableProperty]
    public partial bool IsOn { get; set; }

    partial void OnIsOnChanged(bool value) => _changed?.Invoke(Id, value);
}

/// <summary>The order of the services that supply one capability.</summary>
public sealed partial class ServiceOrderRow : ObservableObject
{
    private readonly Action<ServiceCapability, IReadOnlyList<ServiceId>> _saved;

    /// <summary>Initializes a new instance of the <see cref="ServiceOrderRow"/> class.</summary>
    /// <param name="capability">The capability.</param>
    /// <param name="name">Its name.</param>
    /// <param name="order">The services in order.</param>
    /// <param name="saved">Called with the new order.</param>
    public ServiceOrderRow(ServiceCapability capability, string name, IReadOnlyList<ServiceId> order, Action<ServiceCapability, IReadOnlyList<ServiceId>> saved)
    {
        Capability = capability;
        Name = name;
        _saved = saved;
        foreach (var service in order)
        {
            Services.Add(new ServiceOrderItem(service, ServiceTexts.Name(service)));
        }
    }

    /// <summary>Gets the capability.</summary>
    public ServiceCapability Capability { get; }

    /// <summary>Gets its name.</summary>
    public string Name { get; }

    /// <summary>Gets the services in order.</summary>
    public ObservableCollection<ServiceOrderItem> Services { get; } = [];

    [RelayCommand]
    private void MoveUp(ServiceOrderItem? item) => Move(item, -1);

    [RelayCommand]
    private void MoveDown(ServiceOrderItem? item) => Move(item, +1);

    private void Move(ServiceOrderItem? item, int step)
    {
        if (item is null || Services.IndexOf(item) is var index && (index < 0 || index + step < 0 || index + step >= Services.Count))
        {
            return;
        }

        Services.Move(index, index + step);
        _saved(Capability, [.. Services.Select(service => service.Id)]);
    }
}

/// <summary>One service in an order.</summary>
/// <param name="Id">The service.</param>
/// <param name="Name">Its name.</param>
public sealed record ServiceOrderItem(ServiceId Id, string Name);

/// <summary>One feature and whether it works with the services turned on.</summary>
/// <param name="Name">The feature.</param>
/// <param name="ServicesText">The services it uses.</param>
/// <param name="StateText">Works, or which service to turn on.</param>
/// <param name="Works">Whether it works.</param>
public sealed record FeatureRow(string Name, string ServicesText, string StateText, bool Works);
