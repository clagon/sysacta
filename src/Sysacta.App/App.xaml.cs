using System.IO;
using System.Windows;
using System.Windows.Threading;
using Sysacta.App.Platform;
using Sysacta.Infrastructure;

namespace Sysacta.App;

/// <summary>
/// Process lifecycle: single instance → open database → tray → optional window → optional server start.
/// Closing the window only hides it; <see cref="ExitAsync"/> (tray "終了") stops the server and releases resources.
/// </summary>
public partial class App : Application
{
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromHours(6);

    private SingleInstance? _instance;
    /// <summary>Held for the whole process lifetime, also when startup fails after taking it (S3-008).</summary>
    private Infrastructure.DataDirectoryLock? _dataLock;
    private SysactaRuntime? _runtime;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private DispatcherTimer? _maintenance;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _instance = SingleInstance.TryAcquire(() => Dispatcher.BeginInvoke(() => ShowMainWindow()));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            // The session's objects belong to an instance with another privilege level (or cannot be created): never
            // touch that instance or the data, just explain.
            System.Windows.MessageBox.Show(StartupText.OtherInstance, "Sysacta", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
            return;
        }

        if (_instance is null)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            // Keep the tray app alive; never show stack traces or messages (they may contain paths). The type name
            // alone helps a bug report.
            args.Handled = true;
            System.Windows.MessageBox.Show($"予期しないエラーが発生しました。操作をやり直してください。\n({args.Exception.GetType().Name})", "Sysacta", MessageBoxButton.OK, MessageBoxImage.Warning);
        };

        try
        {
            // Ownership of the data directory first (S3-008): nothing is opened, migrated or recovered without it. It is
            // never released: process exit closes the handle, also after a failure below or a hung native call.
            _dataLock = await Task.Run(() => DataDirectoryLock.Acquire(SysactaDatabase.DefaultDirectory, DataDirectoryLock.StartupRetry));
            var owner = _dataLock;
            _runtime = await Task.Run(() => new SysactaRuntime(owner));
        }
        catch (DataDirectoryLockException ex)
        {
            System.Windows.MessageBox.Show(StartupText.ForLockFailure(ex.Failure), "Sysacta", MessageBoxButton.OK, MessageBoxImage.Warning);
            _instance.Dispose();
            Shutdown(1);
            return;
        }
        catch (Exception ex)
        {
            // InvalidOperationException carries Sysacta's own text (e.g. "database schema is newer"); other messages may
            // contain paths and are replaced.
            var detail = ex is InvalidOperationException ? ex.Message : ViewModels.PageViewModel.SafeMessage(ex);
            System.Windows.MessageBox.Show($"Sysacta を起動できませんでした。\n\n{detail}", "Sysacta", MessageBoxButton.OK, MessageBoxImage.Error);
            _instance.Dispose();
            Shutdown(1);
            return;
        }

        // Does not wait: a failed or hung registration only affects notification_send.
        _runtime.Notifications.RegisterInBackground();

        // Tray first: it is the only way to reach a hidden app, so later (cosmetic) failures must not prevent it.
        _tray = new TrayIcon(_runtime, ShowMainWindow, () => _ = ExitAsync());
        _window = new MainWindow(_runtime);
        try
        {
            ThemeController.Apply(_runtime.Settings.Theme, _window);
        }
        catch (InvalidOperationException)
        {
            // Theme is cosmetic; keep starting with the default theme.
        }

        if (!e.Args.Contains(AutoStart.MinimizedArgument, StringComparer.OrdinalIgnoreCase))
        {
            ShowMainWindow();
        }

        if (_runtime.Settings.StartServerOnLaunch && await _runtime.StartServerAsync() is { } error)
        {
            _tray.ShowWarning("MCPサーバーを起動できませんでした", error);
        }

        _maintenance = new DispatcherTimer { Interval = MaintenanceInterval };
        _maintenance.Tick += (_, _) => PurgeAuditLog();
        _maintenance.Start();
        PurgeAuditLog();
    }

    /// <summary>Shows the console, optionally on a specific page.</summary>
    public void ShowMainWindow(Type? page = null)
    {
        if (_window is null || _exiting)
        {
            return;
        }

        _window.ShowAndActivate(page);
    }

    public async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _maintenance?.Stop();
        _window?.CloseForExit();
        _tray?.Dispose();
        if (_runtime is not null)
        {
            await _runtime.DisposeAsync();
        }

        _instance?.Dispose();
        Shutdown();
    }

    private void PurgeAuditLog()
    {
        if (_runtime is not { } runtime)
        {
            return;
        }

        var days = runtime.Settings.AuditRetentionDays;
        _ = Task.Run(() =>
        {
            try
            {
                runtime.Audit.Maintain(days, DateTimeOffset.UtcNow); // retention, size limits, WAL (SEC-06)
            }
            catch (Exception)
            {
                // Retried on the next maintenance tick.
            }
        });
    }
}
