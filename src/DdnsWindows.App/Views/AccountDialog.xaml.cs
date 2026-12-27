using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DdnsWindows.App.ViewModels;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Core.Providers;

namespace DdnsWindows.App.Views;

public partial class AccountDialog : Window
{
    private readonly MainViewModel _viewModel;
    private readonly AccountView? _existing;
    private readonly Dictionary<ProviderField, Control> _inputs = [];
    private readonly CancellationTokenSource _closed = new();

    public AccountDialog(MainViewModel viewModel, AccountView? existing)
    {
        _viewModel = viewModel;
        _existing = existing;
        InitializeComponent();
        Closed += (_, _) => _closed.Cancel();

        var providers = viewModel.Providers.All.ToList();
        ProviderBox.ItemsSource = providers;
        if (existing is not null)
        {
            Title = "Edit account";
            NameBox.Text = existing.Name;
            ProviderBox.IsEnabled = false;
        }

        // Someone editing an account has been through the steps before.
        Guide.IsExpanded = existing is null;

        ProviderBox.SelectedItem = existing is null ? providers[0] : providers.Find(p => p.Id == existing.ProviderId);
    }

    private sealed record GuideStep(int Number, string Text);

    private ProviderInfo? Provider => ProviderBox.SelectedItem as ProviderInfo;

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Provider is not { } provider)
        {
            return;
        }

        // Follow the provider until the user types a name of their own.
        if (_existing is null && (NameBox.Text.Length == 0 || _viewModel.Providers.All.Any(p => NameBox.Text.StartsWith(p.Name, StringComparison.Ordinal))))
        {
            NameBox.Text = SuggestName(provider.Name);
        }

        Help.Text = provider.Help;
        HelpLink.Text = provider.HelpUrl.StartsWith("https://github.com", StringComparison.Ordinal) ? "Open the documentation" : $"Open {new Uri(provider.HelpUrl).Host}";
        GuideSteps.ItemsSource = provider.Steps.Append(ClosingStep(provider)).Select((text, index) => new GuideStep(index + 1, text)).ToList();
        TestButton.Visibility = provider.HasRecordApi ? Visibility.Visible : Visibility.Collapsed;
        ShowMessage(null);
        BuildFields(provider);
    }

    private static string ClosingStep(ProviderInfo provider) => provider.HasRecordApi
        ? "Choose Test connection. If it works, choose Save, and then Add record on the Records tab to pick your hostname."
        : "Choose Save, and then Add record on the Records tab to enter your hostname.";

    private string SuggestName(string name)
    {
        var suggestion = name;
        for (var number = 2; _viewModel.Accounts.Any(a => a.Name.Equals(suggestion, StringComparison.CurrentCultureIgnoreCase)); number++)
        {
            suggestion = $"{name} {number}";
        }

        return suggestion;
    }

    private void BuildFields(ProviderInfo provider)
    {
        Fields.Children.Clear();
        _inputs.Clear();
        foreach (var field in provider.Fields)
        {
            var isSaved = field.Secret && _existing?.SavedSecrets.Contains(field.Key) == true;
            Control input = field.Secret
                ? new PasswordBox()
                : new TextBox { Text = _existing is null ? field.Default : _existing.Settings.GetValueOrDefault(field.Key, "") };
            AutomationProperties.SetName(input, field.Label);
            _inputs[field] = input;

            Fields.Children.Add(new TextBlock { Text = field.Required ? field.Label : $"{field.Label} (optional)", Style = (Style)FindResource("FieldLabel") });
            Fields.Children.Add(input);
            if ((isSaved ? "Saved. Leave empty to keep it." : field.Hint) is { } hint)
            {
                AutomationProperties.SetHelpText(input, hint);
                Fields.Children.Add(new TextBlock { Text = hint, Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 4, 0, 0) });
            }
        }
    }

    private AccountView Read() => new()
    {
        Id = _existing?.Id ?? Guid.Empty,
        Name = NameBox.Text,
        ProviderId = Provider?.Id ?? "",
        Settings = _inputs.Where(i => i.Value is TextBox).ToDictionary(i => i.Key.Key, i => ((TextBox)i.Value).Text),
        NewSecrets = _inputs.Where(i => i.Value is PasswordBox { Password.Length: > 0 }).ToDictionary(i => i.Key.Key, i => ((PasswordBox)i.Value).Password),
    };

    private async void OnTest(object sender, RoutedEventArgs e) => await RunAsync("Connecting…", async () =>
    {
        var records = await _viewModel.Client.ListRecordsAsync(Read(), _closed.Token);
        ShowMessage(records.Count == 0
            ? "Connected, but this account has no A or AAAA records yet."
            : $"Connected. Found {Display.Count(records.Count, "address record")}.");
    });

    private async void OnSave(object sender, RoutedEventArgs e) => await RunAsync(null, async () =>
    {
        await _viewModel.Client.SaveAccountAsync(Read(), _closed.Token);
        DialogResult = true;
    });

    private async Task RunAsync(string? progress, Func<Task> action)
    {
        ShowMessage(progress);
        TestButton.IsEnabled = SaveButton.IsEnabled = false;
        try
        {
            await action();
        }
        catch (Exception e) when (e is IpcException or ServiceUnavailableException)
        {
            ShowMessage(e.Message, isError: true);
        }
        catch (OperationCanceledException)
        {
            // The dialog was closed.
        }
        finally
        {
            TestButton.IsEnabled = SaveButton.IsEnabled = true;
        }
    }

    private void ShowMessage(string? text, bool isError = false)
    {
        Message.Text = text;
        Message.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        Message.SetResourceReference(ForegroundProperty, isError ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush");
    }

    private void OnOpenHelp(object sender, RoutedEventArgs e)
    {
        if (Provider is { } provider)
        {
            MainWindow.OpenLink(provider.HelpUrl);
        }
    }
}
