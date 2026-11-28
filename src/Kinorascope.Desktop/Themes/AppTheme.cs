using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Kinorascope.Desktop.Themes;

/// <summary>
/// The one place that switches the look (like swapping one CSS file for another): WPF-UI's theme, its accent, the app's own
/// palette (<c>Themes/Palette.Light.xaml</c> / <c>Palette.Dark.xaml</c> — the same keys, swapped as a whole) and the backdrop of every open
/// window. Views use the palette with <c>{DynamicResource …}</c> and follow at once; code takes a brush with <see cref="Brush"/>, which
/// changes its colour in place on the next switch. Runs on the UI thread.
/// </summary>
public static class AppTheme
{
    private const string LightPalette = "/Kinorascope;component/Themes/Palette.Light.xaml";
    private const string DarkPalette = "/Kinorascope;component/Themes/Palette.Dark.xaml";

    // What WPF-UI's accent manager writes into the application's own resources (it does so once at start, too): kept as found before the
    // first switch and put back for the light theme, so the light accent stays the one the app was built with (recomputed by WPF-UI it
    // would change — #0067C0 → #006ABB; removed, the theme dictionary's own #003E92 shows — both measured).
    private static readonly string[] AccentKeys =
    [
        "TextOnAccentFillColorPrimary", "TextOnAccentFillColorSecondary", "TextOnAccentFillColorDisabled", "TextOnAccentFillColorSelectedText",
        "AccentTextFillColorDisabled", "SystemAccentColor", "SystemAccentColorPrimary", "SystemAccentColorSecondary", "SystemAccentColorTertiary",
        "SystemAccentBrush", "SystemFillColorAttentionBrush", "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush",
        "AccentTextFillColorTertiaryBrush", "AccentFillColorSelectedTextBackgroundBrush", "AccentFillColorDefault", "AccentFillColorDefaultBrush",
        "AccentFillColorSecondary", "AccentFillColorSecondaryBrush", "AccentFillColorTertiary", "AccentFillColorTertiaryBrush",
    ];

    private static readonly Dictionary<string, SolidColorBrush> Live = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Color> Snapshot = new(StringComparer.Ordinal);
    private static Color? _baseAccent;
    private static Dictionary<string, object>? _builtAccent;

    /// <summary>Raised on the UI thread after a switch (for anything drawn in code that holds no resource reference).</summary>
    public static event EventHandler? Changed;

    /// <summary>Gets a value indicating whether the dark theme shows.</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Shows the light or the dark theme.</summary>
    /// <param name="dark">Whether the dark theme shows.</param>
    public static void Apply(bool dark)
    {
        var app = System.Windows.Application.Current;
        if (app is null)
        {
            return;
        }

        // The accent the app was built with (the light dictionary's, before anything changed it); the dark variants are computed from it.
        // WPF-UI's theme manager writes its accent into the application's resources when it is first used (the main window uses it on
        // creation): used here first, so the accent as the app always showed it is what is kept.
        _ = ApplicationThemeManager.GetAppTheme();
        _baseAccent ??= app.TryFindResource("SystemAccentColor") is Color accent ? accent : null;
        _builtAccent ??= AccentKeys.Where(app.Resources.Contains).ToDictionary(key => key, key => app.Resources[key], StringComparer.Ordinal);
        var theme = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, updateAccent: false);
        if (dark && _baseAccent is { } baseAccent)
        {
            ApplicationAccentColorManager.Apply(baseAccent, ApplicationTheme.Dark);
        }
        else if (!dark)
        {
            foreach (var key in AccentKeys)
            {
                if (_builtAccent.TryGetValue(key, out var value))
                {
                    app.Resources[key] = value;
                }
                else
                {
                    app.Resources.Remove(key);
                }
            }
        }

        var palette = SwapPalette(app.Resources, dark);
        lock (Snapshot)
        {
            Snapshot.Clear();
            foreach (var key in palette.Keys.OfType<string>())
            {
                if (palette[key] is SolidColorBrush brush)
                {
                    Snapshot[key] = brush.Color;
                }
            }
        }

        foreach (var (key, brush) in Live)
        {
            if (app.TryFindResource(key) is SolidColorBrush current)
            {
                brush.Color = current.Color;
            }
        }

        // WPF-UI renews only the main window's backdrop and title bar; the others (compare, guide, details) are renewed here.
        foreach (var window in app.Windows.OfType<Window>().Where(window => !ReferenceEquals(window, app.MainWindow)))
        {
            WindowBackgroundManager.UpdateBackground(window, theme, WindowBackdropType.Mica);
        }

        IsDark = dark;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// A brush of a palette role for code (converters, view models): on the UI thread one shared brush per role, whose colour changes in
    /// place on the next switch — every binding that holds it follows; elsewhere a frozen brush of the colour as it is now.
    /// </summary>
    /// <param name="key">The role (<see cref="ThemeKeys"/>).</param>
    /// <returns>The brush.</returns>
    public static Brush Brush(string key)
    {
        var app = System.Windows.Application.Current;
        if (app is null || !app.Dispatcher.CheckAccess())
        {
            lock (Snapshot)
            {
                return Snapshot.TryGetValue(key, out var color) ? Frozen(color) : Brushes.Transparent;
            }
        }

        if (!Live.TryGetValue(key, out var brush))
        {
            brush = new SolidColorBrush(app.TryFindResource(key) is SolidColorBrush found ? found.Color : default);
            Live[key] = brush;
        }

        return brush;
    }

    private static ResourceDictionary SwapPalette(ResourceDictionary resources, bool dark)
    {
        var palette = new ResourceDictionary { Source = new Uri(dark ? DarkPalette : LightPalette, UriKind.Relative) };
        var merged = resources.MergedDictionaries;
        var index = merged.ToList().FindIndex(dictionary => dictionary.Source?.OriginalString.Contains("Themes/Palette.", StringComparison.OrdinalIgnoreCase) == true);
        if (index < 0)
        {
            merged.Add(palette);
        }
        else
        {
            merged[index] = palette;
        }

        return palette;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
