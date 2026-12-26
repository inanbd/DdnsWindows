using System.Windows;
using System.Windows.Controls;
using DdnsWindows.App.ViewModels;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Providers;

namespace DdnsWindows.App.Views;

public partial class RecordDialog : Window
{
    private readonly MainViewModel _viewModel;
    private readonly RecordConfig? _existing;
    private CancellationTokenSource _loading = new();

    public RecordDialog(MainViewModel viewModel, RecordConfig? existing)
    {
        _viewModel = viewModel;
        _existing = existing;
        InitializeComponent();
        Closed += (_, _) => _loading.Cancel();
        Loaded += (_, _) => HostnameBox.Focus();

        AccountBox.ItemsSource = viewModel.Accounts;
        AccountBox.SelectedItem = existing is null ? viewModel.Accounts[0] : viewModel.Accounts.FirstOrDefault(a => a.Account.Id == existing.AccountId);
        if (existing is not null)
        {
            Title = "Edit record";
            HostnameBox.Text = existing.Hostname;
            IPv4Box.IsChecked = existing.UpdateIPv4;
            IPv6Box.IsChecked = existing.UpdateIPv6;
            CreateBox.IsChecked = existing.CreateIfMissing;
            EnabledBox.IsChecked = existing.Enabled;
        }
    }

    private async void OnAccountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AccountBox.SelectedItem is not AccountRow account || _viewModel.Providers.Find(account.Account.ProviderId)?.Info is not { } provider)
        {
            return;
        }

        IPv6Box.IsEnabled = provider.SupportsIPv6;
        if (!provider.SupportsIPv6)
        {
            IPv6Box.IsChecked = false;
            IPv4Box.IsChecked = true;
        }

        CreateBox.Visibility = provider.HasRecordApi ? Visibility.Visible : Visibility.Collapsed;
        await SuggestHostnamesAsync(account.Account, provider);
    }

    /// <summary>Offers the hostnames that already exist at the provider. Typing one works just as well.</summary>
    private async Task SuggestHostnamesAsync(AccountView account, ProviderInfo provider)
    {
        await _loading.CancelAsync();
        _loading = new CancellationTokenSource();
        var token = _loading.Token;

        var typed = HostnameBox.Text;
        HostnameBox.ItemsSource = null;
        HostnameBox.Text = typed;
        HostnameHint.Text = $"For example {provider.HostnameExample}";
        if (!provider.HasRecordApi)
        {
            return;
        }

        HostnameHint.Text = "Loading your existing records…";
        try
        {
            var records = await _viewModel.Client.ListRecordsAsync(account, token);
            typed = HostnameBox.Text;
            HostnameBox.ItemsSource = records.Select(r => r.Hostname).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
            HostnameBox.Text = typed;
            HostnameHint.Text = records.Count == 0
                ? $"For example {provider.HostnameExample}"
                : "Choose an existing record or type a hostname.";
        }
        catch (Exception e) when (e is IpcException or ServiceUnavailableException)
        {
            HostnameHint.Text = $"Your existing records could not be loaded: {e.Message}";
        }
        catch (OperationCanceledException)
        {
            // Another account was chosen, or the dialog was closed.
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        Message.Visibility = Visibility.Collapsed;
        try
        {
            await _viewModel.Client.SaveRecordAsync(new RecordConfig
            {
                Id = _existing?.Id ?? Guid.Empty,
                AccountId = (AccountBox.SelectedItem as AccountRow)?.Account.Id ?? Guid.Empty,
                Hostname = HostnameBox.Text,
                UpdateIPv4 = IPv4Box.IsChecked == true,
                UpdateIPv6 = IPv6Box.IsChecked == true,
                CreateIfMissing = CreateBox.IsChecked == true,
                Enabled = EnabledBox.IsChecked == true,
            });
            DialogResult = true;
        }
        catch (Exception error) when (error is IpcException or ServiceUnavailableException)
        {
            Message.Text = error.Message;
            Message.Visibility = Visibility.Visible;
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }
}
