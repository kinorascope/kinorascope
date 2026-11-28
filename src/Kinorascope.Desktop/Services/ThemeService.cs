using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Kinorascope.Application.Settings;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Themes;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// The user's theme: the stored choice (light / dark / follow Windows), the switch at the foot of the navigation rail and
/// Settings → General; shows it through <see cref="AppTheme"/> and follows Windows' app mode while the choice is <see cref="ThemeChoice.System"/>.
/// </summary>
public sealed partial class ThemeService : ObservableObject, IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private readonly ISettingsStore _settings;
    private readonly ILogger<ThemeService> _logger;
    private bool _watching;

    /// <summary>Initializes a new instance of the <see cref="ThemeService"/> class.</summary>
    /// <param name="settings">Settings.</param>
    /// <param name="logger">Logger.</param>
    public ThemeService(ISettingsStore settings, ILogger<ThemeService> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _logger = logger;
        Choice = settings.Current.General.Theme;
    }

    /// <summary>Gets the user's choice.</summary>
    public ThemeChoice Choice
    {
        get;
        private set => SetProperty(ref field, value);
    }

    /// <summary>Gets or sets a value indicating whether the dark theme shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwitchText))]
    [NotifyPropertyChangedFor(nameof(SwitchGlyph))]
    public partial bool IsDark { get; set; }

    /// <summary>Gets the switch's label: the theme it switches to.</summary>
    public string SwitchText => IsDark ? Strings.Theme_SwitchToLight : Strings.Theme_SwitchToDark;

    /// <summary>Gets the switch's glyph: a sun in the dark theme, a moon in the light one (Segoe Fluent Icons).</summary>
    public string SwitchGlyph => IsDark ? "" : "";

    /// <summary>Shows the stored theme (before the main window opens) and starts following Windows.</summary>
    public void Start()
    {
        Choice = _settings.Current.General.Theme;
        Show();
        if (!_watching)
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _watching = true;
        }

        _logger.LogInformation("Theme {Choice} ({Shown})", Choice, IsDark ? "dark" : "light");
    }

    /// <summary>Shows and stores a choice.</summary>
    /// <param name="choice">The choice.</param>
    /// <param name="origin">Where the user chose it, for the log.</param>
    /// <returns>A task.</returns>
    public async Task ChooseAsync(ThemeChoice choice, string origin)
    {
        if (choice == Choice)
        {
            return;
        }

        var before = Choice;
        Choice = choice;
        Show();
        var current = _settings.Current;
        current.General.Theme = choice;
        await _settings.SaveAsync(current).ConfigureAwait(true);
        _logger.LogInformation("Theme {Before} → {Choice} ({Shown}, {Origin})", before, choice, IsDark ? "dark" : "light", origin);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_watching)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _watching = false;
        }
    }

    /// <summary>Whether Windows shows apps dark (Settings → Personalisation → Colours → app mode).</summary>
    /// <returns><see langword="true"/> for dark.</returns>
    private static bool WindowsAppsDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
    }

    [RelayCommand]
    private Task SwitchAsync() => ChooseAsync(ThemePolicy.Toggle(Choice, WindowsAppsDark()), "navigation rail");

    private void Show()
    {
        var dark = ThemePolicy.IsDark(Choice, WindowsAppsDark());
        AppTheme.Apply(dark);
        IsDark = dark;
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (Choice != ThemeChoice.System || e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Color))
        {
            return;
        }

        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var dark = ThemePolicy.IsDark(Choice, WindowsAppsDark());
            if (dark != IsDark)
            {
                Show();
                _logger.LogInformation("Theme follows Windows: {Shown}", dark ? "dark" : "light");
            }
        });
    }
}
