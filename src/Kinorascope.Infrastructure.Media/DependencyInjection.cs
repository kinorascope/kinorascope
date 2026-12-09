using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Transcoding;
using Kinorascope.Infrastructure.Media.Capture;
using Kinorascope.Infrastructure.Media.Probing;
using Kinorascope.Infrastructure.Media.Tools;
using Kinorascope.Infrastructure.Media.Transcoding;

namespace Kinorascope.Infrastructure.Media;

/// <summary>Registers the FFprobe/FFmpeg adapters.</summary>
public static class DependencyInjection
{
    /// <summary>Adds the media adapters.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddKinorascopeMedia(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<FfmpegToolLocator>();
        services.AddSingleton<IMediaProbe, FfprobeMediaProbe>();
        services.AddSingleton<IMediaFileInspector, FfprobeFileInspector>();
        services.AddSingleton<IFrameCaptureService, FfmpegFrameCaptureService>();

        // Re-encoding to H.265
        services.AddSingleton<HelperToolLocator>();
        services.AddSingleton<HelperToolCatalog>();
        services.AddSingleton<IHelperToolCatalog>(provider => provider.GetRequiredService<HelperToolCatalog>());
        services.AddSingleton<IDownloadedToolStore, DownloadedToolStore>();
        services.AddSingleton<ITranscodeSourceProbe, FfprobeTranscodeSourceProbe>();
        services.AddSingleton<ITranscoder, FfmpegTranscoder>();
        services.AddSingleton<ITranscodeVerifier, FfmpegTranscodeVerifier>();
        services.AddSingleton<ISegmentEncoder, FfmpegSegmentEncoder>();
        services.AddSingleton<ISuggestSampleStore, JsonSuggestSampleStore>();
        services.AddSingleton<Application.Health.IFileHealthChecker, Health.FfmpegFileHealthChecker>();
        services.AddSingleton<Application.Health.IRemuxer, Health.FfmpegRemuxer>();
        services.AddSingleton<Application.Bitrate.IBitrateProfiler, Bitrate.FfmpegBitrateProfiler>();
        return services;
    }
}
