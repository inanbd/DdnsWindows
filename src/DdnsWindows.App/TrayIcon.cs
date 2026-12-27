using System.ComponentModel;
using System.Windows;
using DdnsWindows.App.ViewModels;
using Forms = System.Windows.Forms;

namespace DdnsWindows.App;

internal sealed class TrayIcon : IDisposable
{
    /// <summary>Windows refuses longer texts.</summary>
    private const int MaxTooltipLength = 127;

    private readonly MainViewModel _viewModel;
    private readonly System.Drawing.Icon _normal = Load("app");
    private readonly System.Drawing.Icon _error = Load("tray-error");
    private readonly System.Drawing.Icon _offline = Load("tray-offline");
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _copyAddress;
    private readonly Forms.ToolStripMenuItem _checkNow;
    private bool _hadFailures;

    public TrayIcon(MainViewModel viewModel, Action open, Action exit)
    {
        _viewModel = viewModel;
        var openItem = new Forms.ToolStripMenuItem("Open DdnsWindows", null, (_, _) => open());
        openItem.Font = new System.Drawing.Font(openItem.Font, System.Drawing.FontStyle.Bold);
        _checkNow = new Forms.ToolStripMenuItem("Check now", null, (_, _) => viewModel.CheckNowCommand.Execute(null));
        _copyAddress = new Forms.ToolStripMenuItem("Copy IPv4 address", null, (_, _) => viewModel.IPv4.CopyCommand.Execute(null));

        var menu = new Forms.ContextMenuStrip();
        menu.Items.AddRange(
        [
            openItem, _checkNow, _copyAddress, new Forms.ToolStripSeparator(),
            new Forms.ToolStripMenuItem("Close tray icon", null, (_, _) => exit()) { ToolTipText = "The service keeps updating your records." },
        ]);

        _icon = new Forms.NotifyIcon { ContextMenuStrip = menu };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                open();
            }
        };
        _icon.BalloonTipClicked += (_, _) => open();
        viewModel.PropertyChanged += OnViewModelChanged;
        Refresh();
        _icon.Visible = true;
    }

    public void Dispose()
    {
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _normal.Dispose();
        _error.Dispose();
        _offline.Dispose();
    }

    private static System.Drawing.Icon Load(string name)
    {
        using var stream = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{name}.ico")).Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UpdateNotice) && _viewModel.UpdateNotice is { } notice)
        {
            _icon.ShowBalloonTip(10_000, "Update available", notice, Forms.ToolTipIcon.Info);
        }

        if (e.PropertyName is nameof(MainViewModel.Summary) or nameof(MainViewModel.IsConnected) or nameof(MainViewModel.HasFailures))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        var text = "DdnsWindows\n" + _viewModel.Summary;
        _icon.Text = text.Length <= MaxTooltipLength ? text : text[..(MaxTooltipLength - 1)] + "…";
        _icon.Icon = !_viewModel.IsConnected ? _offline : _viewModel.HasFailures ? _error : _normal;
        _checkNow.Enabled = _viewModel.IsConnected;
        _copyAddress.Enabled = _viewModel.IPv4.HasAddress;

        if (_viewModel.IsConnected && _viewModel.HasFailures != _hadFailures)
        {
            _hadFailures = _viewModel.HasFailures;
            if (_hadFailures)
            {
                _icon.ShowBalloonTip(10_000, "A DNS record could not be updated", _viewModel.Summary, Forms.ToolTipIcon.Warning);
            }
        }
    }
}
