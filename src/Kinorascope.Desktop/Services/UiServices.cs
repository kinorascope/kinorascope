using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// Runs a use-case handler in its own DI scope (one EF Core context per operation) — the WPF counterpart of a
/// request scope.
/// </summary>
/// <param name="scopeFactory">The scope factory.</param>
public sealed class UseCaseRunner(IServiceScopeFactory scopeFactory)
{
    /// <summary>Resolves <typeparamref name="THandler"/> in a new scope and runs the action.</summary>
    /// <typeparam name="THandler">Handler type.</typeparam>
    /// <typeparam name="TResult">Result type.</typeparam>
    /// <param name="action">What to do with the handler.</param>
    /// <returns>The result.</returns>
    public async Task<TResult> RunAsync<THandler, TResult>(Func<THandler, Task<TResult>> action)
        where THandler : notnull
    {
        ArgumentNullException.ThrowIfNull(action);
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(true))
        {
            return await action(scope.ServiceProvider.GetRequiredService<THandler>()).ConfigureAwait(true);
        }
    }

    /// <summary>Resolves <typeparamref name="THandler"/> in a new scope and runs an action without a result.</summary>
    /// <typeparam name="THandler">Handler type.</typeparam>
    /// <param name="action">What to do with the handler.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync<THandler>(Func<THandler, Task> action)
        where THandler : notnull
    {
        ArgumentNullException.ThrowIfNull(action);
        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(true))
        {
            await action(scope.ServiceProvider.GetRequiredService<THandler>()).ConfigureAwait(true);
        }
    }
}

/// <summary>Severity of a toast.</summary>
public enum ToastKind
{
    /// <summary>Information.</summary>
    Info = 0,

    /// <summary>Success.</summary>
    Success = 1,

    /// <summary>Warning.</summary>
    Warning = 2,

    /// <summary>Error.</summary>
    Error = 3,
}

/// <summary>One toast card (coloured stripe, glyph, title, message).</summary>
/// <param name="Kind">Severity.</param>
/// <param name="Title">Title.</param>
/// <param name="Message">Message.</param>
public sealed record Toast(ToastKind Kind, string Title, string Message)
{
    /// <summary>Gets the glyph (Segoe Fluent Icons).</summary>
    public string Glyph => Kind switch
    {
        ToastKind.Success => "",
        ToastKind.Warning => "",
        ToastKind.Error => "",
        _ => "",
    };
}

/// <summary>In-window toasts (bottom-right). Dismissed automatically after a few seconds or by clicking.</summary>
public sealed class ToastService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(6);

    /// <summary>Gets the visible toasts.</summary>
    public ObservableCollection<Toast> Toasts { get; } = [];

    /// <summary>Shows a toast (thread-safe).</summary>
    /// <param name="kind">Severity.</param>
    /// <param name="title">Title.</param>
    /// <param name="message">Message.</param>
    public void Show(ToastKind kind, string title, string message)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        dispatcher.InvokeAsync(() =>
        {
            var toast = new Toast(kind, title, message);
            Toasts.Add(toast);
            while (Toasts.Count > 4)
            {
                Toasts.RemoveAt(0);
            }

            var timer = new DispatcherTimer { Interval = kind == ToastKind.Error ? Lifetime * 2 : Lifetime };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Toasts.Remove(toast);
            };
            timer.Start();
        });
    }

    /// <summary>Removes a toast.</summary>
    /// <param name="toast">The toast.</param>
    public void Dismiss(Toast toast) => Toasts.Remove(toast);
}

/// <summary>Dialogs and shell integration (folder picker, confirmations, Explorer, default player). All read-only towards the media.</summary>
/// <param name="logger">Logger.</param>
public sealed class DialogService(ILogger<DialogService> logger)
{
    private const double RichContentWidth = 700;

    /// <summary>Asks a yes/no question with the Fluent message box.</summary>
    /// <param name="title">Title.</param>
    /// <param name="content">The question text, or a model rendered by its data template (e.g. the removal list).</param>
    /// <param name="yes">Text of the primary button.</param>
    /// <param name="no">Text of the close button.</param>
    /// <returns><see langword="true"/> when the user confirmed.</returns>
    public async Task<bool> ConfirmAsync(string title, object content, string yes, string no)
    {
        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = content,
            PrimaryButtonText = yes,
            PrimaryButtonAppearance = ControlAppearance.Primary,
            CloseButtonText = no,
            Owner = System.Windows.Application.Current?.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        if (content is not string)
        {
            // The Fluent message box is sized for a short question; a list needs the width of its template (640 + padding).
            dialog.MinWidth = RichContentWidth;
            dialog.MaxWidth = RichContentWidth;
        }

        return await dialog.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    /// <summary>Asks the user to choose between two ways (or cancel) with the Fluent message box.</summary>
    /// <param name="title">Title.</param>
    /// <param name="text">The question.</param>
    /// <param name="first">Text of the primary (recommended) choice.</param>
    /// <param name="second">Text of the other choice.</param>
    /// <param name="cancel">Text of the close button.</param>
    /// <returns>1 for the first choice, 2 for the second, <see langword="null"/> when cancelled.</returns>
    public async Task<int?> ChooseAsync(string title, string text, string first, string second, string cancel)
    {
        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = text,
            PrimaryButtonText = first,
            PrimaryButtonAppearance = ControlAppearance.Primary,
            SecondaryButtonText = second,
            CloseButtonText = cancel,
            Owner = System.Windows.Application.Current?.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            MinWidth = 560,
        };
        return await dialog.ShowDialogAsync() switch
        {
            Wpf.Ui.Controls.MessageBoxResult.Primary => 1,
            Wpf.Ui.Controls.MessageBoxResult.Secondary => 2,
            _ => null,
        };
    }

    /// <summary>
    /// Asks the user to choose between two ways (or close) with a model rendered by its data template; a way may be off (its button greyed).
    /// </summary>
    /// <param name="title">Title.</param>
    /// <param name="content">A model rendered by its data template.</param>
    /// <param name="first">Text of the primary choice.</param>
    /// <param name="firstEnabled">Whether the primary choice can be taken.</param>
    /// <param name="second">Text of the other choice.</param>
    /// <param name="secondEnabled">Whether the other choice can be taken.</param>
    /// <param name="close">Text of the close button.</param>
    /// <returns>1 for the first choice, 2 for the second, <see langword="null"/> when closed.</returns>
    public async Task<int?> ChooseAsync(string title, object content, string first, bool firstEnabled, string second, bool secondEnabled, string close)
    {
        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = content,
            PrimaryButtonText = first,
            PrimaryButtonAppearance = ControlAppearance.Primary,
            IsPrimaryButtonEnabled = firstEnabled,
            SecondaryButtonText = second,
            IsSecondaryButtonEnabled = secondEnabled,
            CloseButtonText = close,
            Owner = System.Windows.Application.Current?.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            MinWidth = RichContentWidth,
            MaxWidth = RichContentWidth,
        };
        return await dialog.ShowDialogAsync() switch
        {
            Wpf.Ui.Controls.MessageBoxResult.Primary => 1,
            Wpf.Ui.Controls.MessageBoxResult.Secondary => 2,
            _ => null,
        };
    }

    /// <summary>Opens a new e-mail in the user's mail program (a <c>mailto:</c> link only).</summary>
    /// <param name="mail">The link.</param>
    /// <returns><see langword="true"/> when Windows took the link.</returns>
    public bool OpenMail(Uri mail)
    {
        ArgumentNullException.ThrowIfNull(mail);
        if (mail.Scheme != Uri.UriSchemeMailto)
        {
            logger.LogWarning("Refused to open the non-mailto link {Scheme}", mail.Scheme);
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(mail.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "No mail program opened the report");
            return false;
        }
    }

    /// <summary>Lets the user pick a folder.</summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="initialFolder">Initial folder.</param>
    /// <returns>The folder, or <see langword="null"/> when cancelled.</returns>
    public static string? PickFolder(string title, string? initialFolder)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder))
        {
            dialog.InitialDirectory = initialFolder;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    /// <summary>Opens a folder (or selects a file) in Windows Explorer.</summary>
    /// <param name="path">Folder or file path.</param>
    public void OpenInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path }, UseShellExecute = false });
            }
            else if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false });
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Cannot open {Path} in Explorer", path);
        }
    }

    /// <summary>
    /// Opens one of the app's own log files with the app Windows uses for it (Notepad by default) — only read there, never written by the
    /// app. A missing file opens its folder; a file of another type, or one Windows has no app for, is selected in Explorer instead.
    /// </summary>
    /// <param name="path">The log file.</param>
    public void OpenLogFile(string path)
    {
        if (!File.Exists(path))
        {
            OpenInExplorer(Path.GetDirectoryName(path) ?? path);
            return;
        }

        if (!string.Equals(Path.GetExtension(path), ".log", StringComparison.OrdinalIgnoreCase))
        {
            OpenInExplorer(path);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Cannot open the log {Path}; showing it in Explorer", path);
            OpenInExplorer(path);
        }
    }

    /// <summary>Opens a media file in the system default player.</summary>
    /// <param name="path">File path.</param>
    public void Play(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Cannot play {Path}", path);
        }
    }

    /// <summary>Opens a web page (TMDB / IMDb) in the default browser; only https links are opened.</summary>
    /// <param name="page">The page.</param>
    public void OpenWebPage(Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Scheme != Uri.UriSchemeHttps)
        {
            logger.LogWarning("Refused to open the non-https link {Url}", page);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Cannot open {Url}", page);
        }
    }

    /// <summary>Opens the compare window of a test segment (owned by the main window, not modal).</summary>
    /// <param name="model">The compare view model.</param>
    public static void ShowCompare(ViewModels.CompareViewModel model)
    {
        var window = new Views.CompareWindow(model) { Owner = System.Windows.Application.Current?.MainWindow };
        window.Show();
    }

    /// <summary>Opens the settings guide of the Encode page (owned by the main window, not modal).</summary>
    /// <param name="model">The guide view model.</param>
    public static void ShowGuide(ViewModels.EncodeGuideViewModel model)
    {
        var window = new Views.EncodeGuideWindow(model) { Owner = System.Windows.Application.Current?.MainWindow };
        window.Show();
    }

    /// <summary>Opens the encode monitor (owned by the main window, not modal).</summary>
    /// <param name="model">The monitor view model.</param>
    public static void ShowMonitor(ViewModels.EncodeMonitorViewModel model)
    {
        var window = new Views.EncodeMonitorWindow(model) { Owner = System.Windows.Application.Current?.MainWindow };
        window.Show();
    }

    /// <summary>Copies text to the clipboard.</summary>
    /// <param name="text">The text.</param>
    public static void CopyToClipboard(string text) => Clipboard.SetText(text);
}
