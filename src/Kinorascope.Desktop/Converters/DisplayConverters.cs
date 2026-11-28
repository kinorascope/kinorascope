using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Themes;

namespace Kinorascope.Desktop.Converters;

/// <summary>Formatting helpers shared by converters and view models (display only).</summary>
public static class DisplayFormat
{
    /// <summary>Formats a score with one decimal, or a dash.</summary>
    /// <param name="score">The score.</param>
    /// <returns>The text.</returns>
    public static string Score(QualityScore? score) => score?.ToString() ?? Strings.Common_None;

    /// <summary>Formats bytes as GB/MB.</summary>
    /// <param name="bytes">Bytes.</param>
    /// <returns>The text.</returns>
    public static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / (double)(1L << 30)).ToString("0.0 'GB'", CultureInfo.CurrentCulture)
        : (bytes / (double)(1L << 20)).ToString("0 'MB'", CultureInfo.CurrentCulture);

    /// <summary>Formats seconds as h:mm.</summary>
    /// <param name="seconds">Seconds.</param>
    /// <returns>The text.</returns>
    public static string Duration(double? seconds) => seconds is { } s
        ? TimeSpan.FromSeconds(s).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.CurrentCulture)
        : Strings.Common_None;

    /// <summary>Returns the localised display name of an enum value (resource key <c>Prefix_Value</c>).</summary>
    /// <param name="prefix">Resource key prefix.</param>
    /// <param name="value">Enum value.</param>
    /// <returns>The display name (falls back to the value name).</returns>
    public static string Enum(string prefix, object? value) => value is null
        ? Strings.Common_None
        : Strings.ResourceManager.GetString($"{prefix}_{value}", CultureInfo.CurrentUICulture) ?? value.ToString() ?? string.Empty;

    /// <summary>Lists what the AI saw in the frames, in words (<c>heavy blur, interlacing</c>).</summary>
    /// <param name="flags">The flags.</param>
    /// <returns>The flags separated by commas, or an empty text for none.</returns>
    public static string Flags(QualityFlags flags) => string.Join(", ",
        System.Enum.GetValues<QualityFlags>().Where(flag => flag != QualityFlags.None && flags.HasFlag(flag)).Select(flag => Enum("Flag", flag)));

    /// <summary>Returns the semantic colour of a quality tier — the theme's role.</summary>
    /// <param name="tier">The tier, or <see langword="null"/> when not scored.</param>
    /// <returns>The theme's brush of the tier; on the UI thread its colour follows a new theme in place.</returns>
    public static Brush TierBrush(QualityTier? tier) => AppTheme.Brush(tier switch
    {
        QualityTier.Unwatchable => ThemeKeys.TierUnwatchable,
        QualityTier.Bad => ThemeKeys.TierBad,
        QualityTier.Poor => ThemeKeys.TierPoor,
        QualityTier.Standard => ThemeKeys.TierStandard,
        QualityTier.Good => ThemeKeys.TierGood,
        QualityTier.Excellent => ThemeKeys.TierExcellent,
        _ => ThemeKeys.TierUnknown,
    });
}

/// <summary>Converts a <see cref="QualityTier"/> (or <see langword="null"/>) into its badge brush.</summary>
[ValueConversion(typeof(QualityTier), typeof(Brush))]
public sealed class TierToBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => DisplayFormat.TierBrush(value as QualityTier?);

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Converts an enum value into its display name; the parameter is the resource key prefix (e.g. <c>Tier</c>).</summary>
public sealed class EnumDisplayConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        DisplayFormat.Enum(parameter as string ?? string.Empty, value);

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Converts <see cref="QualityFlags"/> into words (<see cref="DisplayFormat.Flags"/>).</summary>
public sealed class QualityFlagsConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is QualityFlags flags ? DisplayFormat.Flags(flags) : string.Empty;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Converts an <see cref="X265Preset"/> into the name x265 uses (<c>veryslow</c>, <c>slow</c> — <see cref="QualityPolicy.Name"/>); the parameter
/// <c>Av1</c> adds the SVT-AV1 preset it stands for (<c>slow (AV1 preset 4)</c>).
/// </summary>
public sealed class PresetNameConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is X265Preset preset
        ? string.Equals(parameter as string, "Av1", StringComparison.OrdinalIgnoreCase)
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_PresetWithAv1, QualityPolicy.Name(preset), QualityPolicy.SvtAv1Preset(preset))
            : QualityPolicy.Name(preset)
        : string.Empty;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Converts an x265 tune of the encode editor into its name: a tune as x265 names it (<c>grain</c>, <c>animation</c>), no tune (the empty
/// value) as <see cref="Strings.Encode_TuneNone"/> — the list never shows an empty line.
/// </summary>
public sealed class TuneNameConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } tune ? tune : Strings.Encode_TuneNone;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Converts a nullable <see cref="QualityScore"/> into text with one decimal.</summary>
public sealed class ScoreConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => DisplayFormat.Score(value as QualityScore?);

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Formats a UTC <see cref="DateTime"/> as local time in the user's regional format (<c>g</c>). WPF bindings format with
/// the element language (en-US by default) and would show the stored UTC value.
/// </summary>
public sealed class LocalTimeConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DateTime utc => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString(parameter as string ?? "g", CultureInfo.CurrentCulture),
        _ => string.Empty,
    };

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary><see langword="null"/>/empty/false → Collapsed, otherwise Visible. Parameter <c>invert</c> inverts.</summary>
public sealed class VisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            int i => i != 0,
            System.Collections.ICollection c => c.Count > 0,
            _ => true,
        };
        if (string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase))
        {
            visible = !visible;
        }

        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Loads an image from a path without locking the file (OnLoad cache). The parameter is the decode width in pixels
/// (keeps memory low for thumbnails in the grid). Small decodes (thumbnails, ≤ <see cref="CachedWidthLimit"/> px) are kept in a
/// bounded least-recently-used cache, so scrolling the 13,600-row catalogue back and forth does not decode the same JPEGs again;
/// large frames are never cached.
/// </summary>
public sealed class ImagePathConverter : IValueConverter
{
    /// <summary>Largest decode width that is cached.</summary>
    public const int CachedWidthLimit = 400;

    /// <summary>Cached thumbnails (≈ 40 KB each at 136 px).</summary>
    public const int CacheCapacity = 800;

    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image)>> Cache = [];
    private static readonly LinkedList<(string Key, BitmapSource Image)> Recency = new();
    private static readonly Lock CacheGate = new();

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var width = int.TryParse(parameter as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) && w > 0 ? w : 0;
        var cacheable = width is > 0 and <= CachedWidthLimit;
        var key = cacheable ? string.Create(CultureInfo.InvariantCulture, $"{width}|{path}") : string.Empty;
        if (cacheable && TryGetCached(key) is { } cached)
        {
            return cached;
        }

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.UriSource = new Uri(path, UriKind.Absolute);
            if (width > 0)
            {
                image.DecodePixelWidth = width;
            }

            image.EndInit();
            image.Freeze();
            if (cacheable)
            {
                AddToCache(key, image);
            }

            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static BitmapSource? TryGetCached(string key)
    {
        lock (CacheGate)
        {
            if (!Cache.TryGetValue(key, out var node))
            {
                return null;
            }

            Recency.Remove(node);
            Recency.AddFirst(node);
            return node.Value.Image;
        }
    }

    private static void AddToCache(string key, BitmapSource image)
    {
        lock (CacheGate)
        {
            if (Cache.ContainsKey(key))
            {
                return;
            }

            Cache[key] = Recency.AddFirst((key, image));
            while (Cache.Count > CacheCapacity && Recency.Last is { } oldest)
            {
                Recency.RemoveLast();
                Cache.Remove(oldest.Value.Key);
            }
        }
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Two-way enum ↔ bool for radio buttons: <see langword="true"/> when the value's name equals the parameter.</summary>
public sealed class EnumMatchConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not null && string.Equals(value.ToString(), parameter as string, StringComparison.Ordinal);

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is string name ? System.Enum.Parse(targetType, name) : Binding.DoNothing;
}

/// <summary>Enum → Visible when the value's name equals the parameter (<c>!Name</c>: when it differs), otherwise Collapsed.</summary>
public sealed class EnumMatchVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var name = parameter as string ?? string.Empty;
        var invert = name.StartsWith('!');
        var match = value is not null && string.Equals(value.ToString(), invert ? name[1..] : name, StringComparison.Ordinal);
        return match != invert ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
