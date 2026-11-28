using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Logging;
using Kinorascope.Desktop.Composition;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Desktop.ViewModels;
using Kinorascope.Desktop.Views;

namespace Kinorascope.Desktop;

/// <summary>WPF application: resolves the data folder, builds the host, initialises the database and shows the shell.</summary>
public partial class App
{
    private const string InstanceMutexName = @"Local\Kinorascope.SingleInstance";
    private const string ActivateEventName = @"Local\Kinorascope.Activate";
    private IHost? _host;
    private ILogger _logger = NullLogger.Instance;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;

    /// <inheritdoc />
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();

        // One instance: a second start (e.g. while the first one runs hidden in the tray) only shows the first window.
        _instanceMutex = new Mutex(true, InstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            try
            {
                using var activate = EventWaitHandle.OpenExisting(ActivateEventName);
                activate.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // The first instance is still starting.
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateEvent,
            (_, _) => Dispatcher.InvokeAsync(() => (MainWindow as MainWindow)?.ShowFromTray()), null, Timeout.Infinite, executeOnlyOnce: false);
        try
        {
            var layout = await ResolveDataFolderAsync().ConfigureAwait(true);
            if (layout is null)
            {
                Shutdown(0);
                return;
            }

            _host = AppHost.Build(layout);
            _logger = _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger<App>();
            await AppHost.InitializeAsync(_host, CancellationToken.None).ConfigureAwait(true);
            await _host.StartAsync().ConfigureAwait(true);
            _host.Services.GetRequiredService<ThemeService>().Start();

            var window = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();
            await _host.Services.GetRequiredService<ShellViewModel>().InitializeAsync().ConfigureAwait(true);

            // The taskbar asked for the icon while the start kept this thread busy — let it ask again now that the thread is idle.
            await Dispatcher.InvokeAsync(window.RefreshTaskbarIcon, DispatcherPriority.ApplicationIdle);
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Startup failed");
            System.Windows.MessageBox.Show(string.Format(CultureInfo.CurrentCulture, Strings.Startup_Fatal, ex.Message), Strings.App_Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            // Blocking on purpose: the process ends when OnExit returns, and the job runner must re-queue its in-flight items
            // and stop the Claude CLI child process first. Runs on the thread pool, bounded by the host timeout.
            var host = _host;
            Task.Run(() => host.StopAsync(TimeSpan.FromSeconds(10))).GetAwaiter().GetResult();
            host.Dispose();
        }

        _activateWait?.Unregister(null);
        _activateEvent?.Dispose();
        if (_instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
        }

        LoggingSetup.Shutdown();
        base.OnExit(e);
    }

    /// <summary>
    /// Reads the configured data folder — at the first start the user chooses it (the proposal or an own folder, an existing data folder
    /// is taken as it is); when its drive is missing, lets the user retry or choose another folder (never falls back
    /// silently).
    /// </summary>
    private static async Task<DataFolderLayout?> ResolveDataFolderAsync()
    {
        var root = DataFolderBootstrap.ReadConfiguredRoot() ?? await ChooseFirstDataFolderAsync().ConfigureAwait(true);
        if (root is null)
        {
            return null;
        }

        while (!Directory.Exists(Path.GetPathRoot(root)))
        {
            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = Strings.Startup_DataFolderMissingTitle,
                Content = string.Format(CultureInfo.CurrentCulture, Strings.Startup_DataFolderMissing, root),
                PrimaryButtonText = Strings.Startup_ChooseFolder,
                SecondaryButtonText = Strings.Startup_Retry,
                CloseButtonText = Strings.Common_Close,
            };
            var answer = await dialog.ShowDialogAsync().ConfigureAwait(true);
            if (answer == Wpf.Ui.Controls.MessageBoxResult.None)
            {
                return null;
            }

            if (answer == Wpf.Ui.Controls.MessageBoxResult.Primary && DialogService.PickFolder(Strings.Settings_DataFolder, null) is { } chosen &&
                !await RefusedAsAppDataAsync(chosen).ConfigureAwait(true))
            {
                await RememberDataFolderAsync(chosen).ConfigureAwait(true);
                root = chosen;
            }
        }

        return new DataFolderLayout(root);
    }

    /// <summary>
    /// The first start (no data folder chosen yet): proposes <see cref="DataFolderLayout.ProposedRoot"/> or lets the user choose a folder
    /// — an existing Kinorascope data folder is used as it is. The choice is remembered.
    /// </summary>
    /// <returns>The chosen folder, or <see langword="null"/> when the user closed the question.</returns>
    private static async Task<string?> ChooseFirstDataFolderAsync()
    {
        while (true)
        {
            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = Strings.Startup_FirstFolderTitle,
                Content = string.Format(CultureInfo.CurrentCulture, Strings.Startup_FirstFolder, DataFolderLayout.ProposedRoot),
                PrimaryButtonText = Strings.Startup_UseProposed,
                SecondaryButtonText = Strings.Startup_ChooseFolder,
                CloseButtonText = Strings.Common_Close,
            };
            var answer = await dialog.ShowDialogAsync().ConfigureAwait(true);
            var chosen = answer switch
            {
                Wpf.Ui.Controls.MessageBoxResult.Primary => DataFolderLayout.ProposedRoot,
                Wpf.Ui.Controls.MessageBoxResult.Secondary => DialogService.PickFolder(Strings.Settings_DataFolder, null),
                _ => null,
            };
            if (answer == Wpf.Ui.Controls.MessageBoxResult.None)
            {
                return null;
            }

            if (chosen is not null && !await RefusedAsAppDataAsync(chosen).ConfigureAwait(true))
            {
                await RememberDataFolderAsync(chosen).ConfigureAwait(true);
                return chosen;
            }
        }
    }

    /// <summary>
    /// Refuses a data folder inside AppData with a message (<see cref="DataFolderBootstrap.IsInsideAppData"/>: the tools the app starts would
    /// not see its files there in the Microsoft Store app).
    /// </summary>
    /// <param name="folder">The folder chosen.</param>
    /// <returns><see langword="true"/> when the folder was refused (the user chooses again).</returns>
    private static async Task<bool> RefusedAsAppDataAsync(string folder)
    {
        if (!DataFolderBootstrap.IsInsideAppData(folder))
        {
            return false;
        }

        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = Strings.DataFolder_InAppDataTitle,
            Content = string.Format(CultureInfo.CurrentCulture, Strings.DataFolder_InAppData, folder),
            CloseButtonText = Strings.Common_Close,
        };
        await dialog.ShowDialogAsync().ConfigureAwait(true);
        return true;
    }

    private static Task RememberDataFolderAsync(string folder)
    {
        var fileSystem = new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance));
        return fileSystem.WriteAllTextAtomicAsync(DataFolderBootstrap.BootstrapPath, DataFolderBootstrap.Serialize(folder), CancellationToken.None);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _logger.LogError(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            _logger.LogCritical(args.ExceptionObject as Exception, "Unhandled exception (terminating: {IsTerminating})", args.IsTerminating);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger.LogError(e.Exception, "Unhandled UI exception");
        _host?.Services.GetService<ToastService>()?.Show(ToastKind.Error, Strings.Common_Error,
            string.Format(CultureInfo.CurrentCulture, Strings.Error_Unexpected, e.Exception.Message));
        e.Handled = true;
    }
}
