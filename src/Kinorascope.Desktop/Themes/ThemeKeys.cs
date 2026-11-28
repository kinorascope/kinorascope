namespace Kinorascope.Desktop.Themes;

/// <summary>
/// The names of the palette's colour roles used from code — the same keys as in <c>Palette.Light.xaml</c> and
/// <c>Palette.Dark.xaml</c>; XAML names them directly with <c>{DynamicResource …}</c>.
/// </summary>
public static class ThemeKeys
{
    /// <summary>The charts' colours (<see cref="ChartPalette"/>).</summary>
    public const string ChartPalette = "AppChartPalette";

    /// <summary>One series of bars.</summary>
    public const string ChartBar = "AppChartBarBrush";

    /// <summary>Quality tier: unwatchable.</summary>
    public const string TierUnwatchable = "AppTierUnwatchableBrush";

    /// <summary>Quality tier: bad.</summary>
    public const string TierBad = "AppTierBadBrush";

    /// <summary>Quality tier: poor.</summary>
    public const string TierPoor = "AppTierPoorBrush";

    /// <summary>Quality tier: standard.</summary>
    public const string TierStandard = "AppTierStandardBrush";

    /// <summary>Quality tier: good.</summary>
    public const string TierGood = "AppTierGoodBrush";

    /// <summary>Quality tier: excellent.</summary>
    public const string TierExcellent = "AppTierExcellentBrush";

    /// <summary>Not scored.</summary>
    public const string TierUnknown = "AppTierUnknownBrush";

    /// <summary>State: all is well.</summary>
    public const string StatusSuccess = "AppStatusSuccessBrush";

    /// <summary>State: near a limit.</summary>
    public const string StatusWarning = "AppStatusWarningBrush";

    /// <summary>State: over a limit or failed.</summary>
    public const string StatusError = "AppStatusErrorBrush";
}
