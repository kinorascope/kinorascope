using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Settings;

namespace Kinorascope.Application.Tests;

/// <summary>The online services of a test: every known service built in, each on unless the test's settings turn it off.</summary>
internal static class TestServices
{
    /// <summary>Returns the registry over every known service.</summary>
    /// <param name="settings">The settings (services turned off, the order), or <see langword="null"/> for the defaults.</param>
    /// <returns>The registry.</returns>
    public static OnlineServiceRegistry Registry(ISettingsStore? settings = null) =>
        new(new EditionInfo(AppEdition.Full, KnownServices.All), settings ?? new FakeSettings());

    /// <summary>Returns the reference databases of a test.</summary>
    /// <param name="shows">The show source, or <see langword="null"/>.</param>
    /// <param name="films">The film source, or <see langword="null"/>.</param>
    /// <param name="settings">The settings, or <see langword="null"/> for the defaults.</param>
    /// <returns>The sources.</returns>
    public static MetadataSources Sources(ISeriesMetadataSource? shows = null, IFilmMetadataSource? films = null, ISettingsStore? settings = null) =>
        new(shows is null ? [] : [shows], films is null ? [] : [films], Registry(settings));
}
