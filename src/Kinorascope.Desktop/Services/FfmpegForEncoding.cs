using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Infrastructure.Media.Tools;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// Before the encode queue starts: encodes need FFmpeg 9 or newer (FFmpeg 8 played the AAC sound of an MP4 film about 43 ms late in the
/// encode). An older FFmpeg found on the PATH is named, and the newest tested release is downloaded into the app's tools folder on one
/// click, after the same details Settings → Media tools shows; the app uses it from then on and the user's own FFmpeg stays as it is.
/// An FFmpeg path entered in Settings wins over the tools folder, so then the user is only told what to change.
/// </summary>
/// <param name="tools">Finds and downloads the helper tools.</param>
/// <param name="dataFolder">The data folder (its tools folder).</param>
/// <param name="dialogs">Dialogs.</param>
/// <param name="toasts">Toasts.</param>
/// <param name="activities">The running activities (the notification-area panel names the download).</param>
/// <param name="logger">Logger.</param>
public sealed class FfmpegForEncoding(
    IHelperToolCatalog tools,
    IDataFolder dataFolder,
    DialogService dialogs,
    ToastService toasts,
    ActivityBoard activities,
    ILogger<FfmpegForEncoding> logger)
{
    private const string Name = "FFmpeg";

    /// <summary>Checks the FFmpeg the encodes would use and, when it is too old, offers to download a newer one.</summary>
    /// <returns><see langword="true"/> when the queue may start.</returns>
    public async Task<bool> EnsureAsync()
    {
        var ffmpeg = await FindAsync().ConfigureAwait(true);
        if (ffmpeg.Path is null || !FfmpegVersionPolicy.IsTooOldForEncoding(ffmpeg.Version))
        {
            return true; // a missing FFmpeg is reported by the encode itself
        }

        var minimum = FfmpegVersionPolicy.MinimumMajorForEncoding;
        logger.LogWarning("Start queue: FFmpeg {Version} ({Source}: {Path}) is too old to encode with — encodes need {Minimum} or newer",
            ffmpeg.Version, ffmpeg.Source, ffmpeg.Path, minimum);
        if (ffmpeg.Source == "Settings")
        {
            toasts.Show(ToastKind.Warning, Strings.Encode_FfmpegOldTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_FfmpegOldInSettings, ffmpeg.Version, minimum));
            return false;
        }

        var lookup = await Task.Run(() => tools.LookUpAsync(HelperTool.Ffmpeg, CancellationToken.None)).ConfigureAwait(true);
        if (lookup.IsFailure || lookup.Value.Release is not { } release)
        {
            var reason = lookup.IsFailure
                ? lookup.Error!.Message
                : string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolNoTestedRelease, Name, HelperToolReleasePolicy.TestedFfmpegMajor);
            logger.LogWarning("Start queue: no FFmpeg to download — {Reason}", reason);
            toasts.Show(ToastKind.Warning, Strings.Encode_FfmpegOldTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_FfmpegOldNoRelease, ffmpeg.Version, minimum, reason));
            return false;
        }

        var details = string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolDownloadQuestion, Name, release.Version, release.Source,
            release.Url.AbsoluteUri, release.SizeBytes is { } size ? $"{size / 1048576.0:0.0} MB" : "?",
            release.Sha256 is null ? Strings.Settings_ToolNoChecksum : Strings.Settings_ToolChecksum, dataFolder.ToolsRoot);
        var question = string.Format(CultureInfo.CurrentCulture, Strings.Encode_FfmpegOldQuestion, ffmpeg.Version, ffmpeg.Path, minimum, release.Version, details);
        if (!await dialogs.ConfirmAsync(Strings.Encode_FfmpegOldTitle, question,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_FfmpegOldDownload, release.Version), Strings.Common_Cancel).ConfigureAwait(true))
        {
            logger.LogInformation("Start queue: FFmpeg {Version} not downloaded — the queue did not start", release.Version);
            return false;
        }

        using (var activity = activities.Begin(ActivityKind.ToolDownload, Name))
        {
            toasts.Show(ToastKind.Info, Strings.Encode_FfmpegOldTitle, string.Format(CultureInfo.CurrentCulture, Strings.Encode_FfmpegDownloading, release.Version));
            var progress = new Progress<long>(bytes =>
                activity.Report(string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolDownloading, Name, bytes / 1048576.0)));
            var installed = await Task.Run(() => tools.InstallAsync(release, progress, CancellationToken.None)).ConfigureAwait(true);
            if (installed.IsFailure)
            {
                logger.LogWarning("Start queue: FFmpeg {Version} could not be installed — {Reason}", release.Version, installed.Error!.Message);
                toasts.Show(ToastKind.Error, Name, installed.Error.Message);
                return false;
            }

            logger.LogInformation("FFmpeg {Version} installed by the user's click at Start queue from {Url}", release.Version, release.Url);
            toasts.Show(ToastKind.Success, Name,
                string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolInstalled, Name, release.Version, installed.Value.Path));
        }

        var now = await FindAsync().ConfigureAwait(true);
        if (FfmpegVersionPolicy.IsTooOldForEncoding(now.Version))
        {
            toasts.Show(ToastKind.Warning, Strings.Encode_FfmpegOldTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_FfmpegStillOld, now.Version, minimum));
            return false;
        }

        return true;
    }

    private async Task<HelperToolStatus> FindAsync() =>
        (await Task.Run(() => tools.FindAllAsync(CancellationToken.None)).ConfigureAwait(true)).First(status => status.Tool == HelperTool.Ffmpeg);
}
