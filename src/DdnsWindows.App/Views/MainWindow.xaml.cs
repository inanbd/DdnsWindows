using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DdnsWindows.App.ViewModels;
using DdnsWindows.Core;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Core.Models;

namespace DdnsWindows.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        viewModel.InstallMessage += message => MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Information);
        IsVisibleChanged += (_, _) => viewModel.SetVisible(IsVisible);
        UpdateButtons();
    }

    private RecordRow? SelectedRecord => RecordList.SelectedItem as RecordRow;

    private AccountRow? SelectedAccount => AccountList.SelectedItem as AccountRow;

    /// <summary>Closing the window only hides it. The tray icon stays, and its menu can close the app completely.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
        base.OnClosing(e);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        EditRecordButton.IsEnabled = DeleteRecordButton.IsEnabled = UpdateRecordButton.IsEnabled = SelectedRecord is not null;
        EditAccountButton.IsEnabled = DeleteAccountButton.IsEnabled = SelectedAccount is not null;
    }

    private void OnAddRecord(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Accounts.Count == 0)
        {
            OnAddAccount(sender, e);
            return;
        }

        ShowDialogAndRefresh(new RecordDialog(_viewModel, null));
    }

    private void OnEditRecord(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CanManage && _viewModel.Config.Records.FirstOrDefault(r => r.Id == SelectedRecord?.Id) is { } record)
        {
            ShowDialogAndRefresh(new RecordDialog(_viewModel, record));
        }
    }

    private async void OnDeleteRecord(object sender, RoutedEventArgs e)
    {
        if (SelectedRecord is { } row && Confirm($"Stop updating {row.Hostname}?\n\nThe record stays at your DNS provider with its current address."))
        {
            await RunAsync(client => client.DeleteRecordAsync(row.Id));
        }
    }

    private async void OnUpdateRecord(object sender, RoutedEventArgs e)
    {
        if (SelectedRecord is { } row)
        {
            await RunAsync(client => client.UpdateRecordAsync(row.Id));
        }
    }

    private void OnRecordDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsOnItem(e))
        {
            OnEditRecord(sender, e);
        }
    }

    private void OnRecordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnEditRecord(sender, e);
        }
        else if (e.Key == Key.Delete && _viewModel.CanManage)
        {
            OnDeleteRecord(sender, e);
        }
    }

    private void OnAddAccount(object sender, RoutedEventArgs e) => ShowDialogAndRefresh(new AccountDialog(_viewModel, null));

    private void OnEditAccount(object sender, RoutedEventArgs e)
    {
        if (SelectedAccount is { } row)
        {
            ShowDialogAndRefresh(new AccountDialog(_viewModel, row.Account));
        }
    }

    private async void OnDeleteAccount(object sender, RoutedEventArgs e)
    {
        if (SelectedAccount is not { } row)
        {
            return;
        }

        if (row.RecordCount > 0)
        {
            MessageBox.Show(this, $"{row.Name} is still used by {Display.Count(row.RecordCount, "record")}. Delete those first.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if (Confirm($"Delete the account {row.Name} and its saved credentials?"))
        {
            await RunAsync(client => client.DeleteAccountAsync(row.Account.Id));
        }
    }

    private void OnAccountDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsOnItem(e))
        {
            OnEditAccount(sender, e);
        }
    }

    private void OnAccountKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnEditAccount(sender, e);
        }
        else if (e.Key == Key.Delete)
        {
            OnDeleteAccount(sender, e);
        }
    }

    private void OnCopyActivity(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, _viewModel.Activity));
        }
        catch (ExternalException)
        {
            // Another program is holding the clipboard.
        }
    }

    private void OnOpenProject(object sender, RoutedEventArgs e) => OpenLink(AppInfo.ProjectUrl);

    private void OnOpenDeveloper(object sender, RoutedEventArgs e) => OpenLink(AppInfo.DeveloperUrl);

    internal static void OpenLink(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            MessageBox.Show($"Your browser could not be opened. The address is:\n\n{url}", "DdnsWindows", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static bool IsOnItem(MouseButtonEventArgs e) =>
        e.ChangedButton == MouseButton.Left
        && e.OriginalSource is DependencyObject source
        && ItemsControl.ContainerFromElement((ItemsControl)e.Source, source) is ListBoxItem;

    private async void ShowDialogAndRefresh(Window dialog)
    {
        dialog.Owner = this;
        if (dialog.ShowDialog() == true)
        {
            await _viewModel.RefreshAsync();
        }
    }

    private bool Confirm(string question) =>
        MessageBox.Show(this, question, Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    private async Task RunAsync(Func<IpcClient, Task> action)
    {
        try
        {
            await action(_viewModel.Client);
        }
        catch (Exception e) when (e is IpcException or ServiceUnavailableException)
        {
            MessageBox.Show(this, e.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        await _viewModel.RefreshAsync();
    }
}
