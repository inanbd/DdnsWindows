using System.Windows;
using System.Windows.Threading;
using DdnsWindows.App.ViewModels;
using DdnsWindows.App.Views;

namespace DdnsWindows.App;

public partial class App : Application
{
    private const string InstanceName = @"Local\DdnsWindows.App";

    private Mutex? _instance;
    private EventWaitHandle? _showRequest;
    private MainViewModel? _viewModel;
    private MainWindow? _window;
    private TrayIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Used by the setup program.
        if (e.Args.Contains("--disable-startup"))
        {
            StartupEntry.IsEnabled = false;
            ThemeSetting.Forget();
            Shutdown();
            return;
        }

        if (e.Args.Contains("--enable-startup"))
        {
            StartupEntry.IsEnabled = true;
        }

        var startHidden = e.Args.Contains("--tray");
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
        _instance = new Mutex(true, InstanceName, out var isFirst);
        if (!isFirst)
        {
            if (!startHidden)
            {
                _showRequest.Set();
            }

            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        ThemeSetting.Apply();
        _viewModel = new MainViewModel();
        _tray = new TrayIcon(_viewModel, ShowWindow, Shutdown);
        _viewModel.Start();
        if (!startHidden)
        {
            ShowWindow();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _instance?.Dispose();
        _showRequest?.Dispose();
        base.OnExit(e);
    }

    private void ShowWindow()
    {
        // Created on first use, so that sitting in the tray costs little memory.
        _window ??= new MainWindow(_viewModel!);
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Something went wrong in this window. Your DNS records are still being updated by the service.\n\n{e.Exception}",
            "DdnsWindows", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
