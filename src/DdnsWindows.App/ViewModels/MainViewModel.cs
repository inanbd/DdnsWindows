using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DdnsWindows.Core;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Providers;
using DdnsWindows.Core.Updates;

namespace DdnsWindows.App.ViewModels;

/// <summary>Mirrors the service. It asks for the current state at short intervals and never changes DNS itself.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private static readonly TimeSpan VisibleInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(15);
    private static readonly int[] IntervalMinutes = [1, 2, 5, 10, 15, 30, 60, 180, 720];

    private readonly DispatcherTimer _timer = new() { Interval = HiddenInterval };
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(1) };
    private readonly UpdateChecker _updates = new(ProviderRegistry.CreateHttpClient(), AppInfo.Version);
    private DateTime _lastUpdateCheck;
    private string _updateUrl = AppInfo.ProjectUrl + "/releases";

    /// <summary>Why the last attempt to install or start the service failed. Kept, because refreshing replaces Problem.</summary>
    private string? _fixError;
    private bool _refreshing;
    private bool _loadingSettings;

    public MainViewModel()
    {
        _timer.Tick += async (_, _) => await RefreshAsync();
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesInBackgroundAsync();
    }

    public IpcClient Client { get; } = new(AppInfo.PipeName, ServiceProcess.Verify);

    /// <summary>Used only for the providers' names and form fields. Requests are always made by the service.</summary>
    public ProviderRegistry Providers { get; } = ProviderRegistry.CreateDefault(new HttpClient());

    public AddressCard IPv4 { get; } = new("IPv4 address");

    public AddressCard IPv6 { get; } = new("IPv6 address");

    public ObservableCollection<RecordRow> Records { get; } = [];

    public string Version { get; } = $"Version {AppInfo.Version}";

    [ObservableProperty]
    public partial ConfigView Config { get; private set; } = new();

    [ObservableProperty]
    public partial IReadOnlyList<AccountRow> Accounts { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ActivityRow> Activity { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    [NotifyPropertyChangedFor(nameof(ShowRecordHint), nameof(ShowAccountHint))]
    public partial bool IsConnected { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRecordHint), nameof(ShowAccountHint))]
    public partial bool CanManage { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    public partial bool IsChecking { get; private set; }

    [ObservableProperty]
    public partial bool HasFailures { get; private set; }

    /// <summary>One line about the overall state, also used for the tray icon.</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = "Connecting to the service…";

    [ObservableProperty]
    public partial string CheckTimes { get; private set; } = "";

    /// <summary>A problem with the service itself, shown above everything else.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>The label of the button that fixes <see cref="Problem"/>, if the app can.</summary>
    [ObservableProperty]
    public partial string? ProblemAction { get; private set; }

    /// <summary>Set when a newer version is available, for the bar at the top of the window.</summary>
    [ObservableProperty]
    public partial string? UpdateNotice { get; private set; }

    /// <summary>The result of the last check, shown under Settings.</summary>
    [ObservableProperty]
    public partial string? UpdateStatus { get; private set; }

    /// <summary>Raised when an installation has something to tell the user although it succeeded.</summary>
    public event Action<string>? InstallMessage;

    public bool ShowAccountHint => IsConnected && CanManage && Accounts.Count == 0;

    public bool ShowRecordHint => IsConnected && CanManage && Accounts.Count > 0 && Records.Count == 0;

    [ObservableProperty]
    public partial IReadOnlyList<Choice<int>> Intervals { get; private set; } = [];

    [ObservableProperty]
    public partial Choice<int>? SelectedInterval { get; set; }

    public IReadOnlyList<Choice<IPv6Source>> IPv6Sources { get; } =
    [
        new(IPv6Source.ThisComputer, "This computer's permanent address (recommended)"),
        new(IPv6Source.Internet, "The address websites see"),
    ];

    [ObservableProperty]
    public partial Choice<IPv6Source>? SelectedIPv6Source { get; set; }

    [ObservableProperty]
    public partial string? SettingsError { get; private set; }

    public IReadOnlyList<Choice<AppTheme>> Themes { get; } =
    [
        new(AppTheme.System, "Same as Windows"),
        new(AppTheme.Light, "Light"),
        new(AppTheme.Dark, "Dark"),
    ];

    public Choice<AppTheme> SelectedTheme
    {
        get => Themes.First(t => t.Value == ThemeSetting.Current);
        set
        {
            ThemeSetting.Current = value.Value;
            OnPropertyChanged();
        }
    }

    public bool StartWithWindows
    {
        get => StartupEntry.IsEnabled;
        set
        {
            StartupEntry.IsEnabled = value;
            OnPropertyChanged();
        }
    }

    public void Start()
    {
        _timer.Start();
        _ = RefreshAsync();
        _updateTimer.Start();
        _ = CheckForUpdatesInBackgroundAsync();
    }

    public void SetVisible(bool visible)
    {
        _timer.Interval = visible ? VisibleInterval : HiddenInterval;
        if (visible)
        {
            _ = RefreshAsync();
        }
    }

    public async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            var status = await Client.GetStatusAsync();
            var activity = await Client.GetActivityAsync();
            var config = status.CanManage ? await Client.GetConfigAsync() : new ConfigView();
            Show(status, activity, config);
        }
        catch (Exception e) when (e is ServiceUnavailableException or IpcException)
        {
            await ShowUnavailableAsync(e);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Show(StatusSnapshot status, List<ActivityEntry> activity, ConfigView config)
    {
        _fixError = null;
        Problem = null;
        ProblemAction = null;
        IPv4.Update(status.IPv4);
        IPv6.Update(status.IPv6);
        IsChecking = status.Checking;
        CheckTimes = status.Checking ? "Checking…"
            : status.LastCheck is not { } last ? ""
            : status.NextCheck is { } next ? $"Checked {Display.Ago(last)}, next check {Display.Until(next)}"
            : $"Checked {Display.Ago(last)}";

        UpdateRows(status.Records);
        CanManage = status.CanManage;
        Config = config;
        Accounts = Keep(Accounts, [.. config.Accounts.Select(a => new AccountRow(
            a, Providers.Find(a.ProviderId)?.Info.Name ?? a.ProviderId, config.Records.Count(r => r.AccountId == a.Id)))]);
        Activity = Keep(Activity, [.. activity.AsEnumerable().Reverse().Select(a => new ActivityRow(
            a.Time.LocalDateTime.ToString("g"),
            a.Message,
            a.Level switch { ActivityLevel.Success => Tone.Good, ActivityLevel.Error => Tone.Bad, _ => Tone.Neutral }))]);
        ShowSettings(config.Settings);

        var failing = Records.Count(r => r.Tone == Tone.Bad);
        Summary = status.Records.Count == 0 ? "No records yet"
            : failing > 0 ? $"{Display.Count(failing, "record")} of {status.Records.Count} not up to date"
            : Records.Any(r => r.Tone == Tone.Warning) ? "Updating records"
            : $"{Display.Count(status.Records.Count, "record")} up to date";
        HasFailures = failing > 0;
        IsConnected = true;
        OnPropertyChanged(nameof(ShowAccountHint));
        OnPropertyChanged(nameof(ShowRecordHint));
    }

    /// <summary>Returns the old list if nothing changed, so that selections and scroll positions survive.</summary>
    private static IReadOnlyList<T> Keep<T>(IReadOnlyList<T> old, List<T> updated) =>
        JsonSerializer.Serialize(old, Json.Options) == JsonSerializer.Serialize(updated, Json.Options) ? old : updated;

    private void UpdateRows(IReadOnlyList<RecordStatus> records)
    {
        for (var i = Records.Count - 1; i >= 0; i--)
        {
            if (records.All(r => r.Id != Records[i].Id))
            {
                Records.RemoveAt(i);
            }
        }

        foreach (var record in records)
        {
            var row = Records.FirstOrDefault(r => r.Id == record.Id);
            if (row is null)
            {
                row = new RecordRow(record.Id);
                row.Update(record);
                Records.Add(row);
            }
            else
            {
                row.Update(record);
            }
        }
    }

    private void ShowSettings(AppSettings settings)
    {
        _loadingSettings = true;
        if (SelectedInterval?.Value != settings.IntervalMinutes)
        {
            Intervals = [.. IntervalMinutes.Union([settings.IntervalMinutes]).Order().Select(m => new Choice<int>(m,
                m % 60 == 0 ? Display.Count(m / 60, "hour") : Display.Count(m, "minute")))];
            SelectedInterval = Intervals.First(i => i.Value == settings.IntervalMinutes);
        }

        SelectedIPv6Source = IPv6Sources.First(s => s.Value == settings.IPv6Source);
        _loadingSettings = false;
    }

    partial void OnSelectedIntervalChanged(Choice<int>? value) => _ = SaveSettingsAsync();

    partial void OnSelectedIPv6SourceChanged(Choice<IPv6Source>? value) => _ = SaveSettingsAsync();

    private async Task SaveSettingsAsync()
    {
        if (_loadingSettings || SelectedInterval is null || SelectedIPv6Source is null)
        {
            return;
        }

        try
        {
            await Client.SaveSettingsAsync(new AppSettings { IntervalMinutes = SelectedInterval.Value, IPv6Source = SelectedIPv6Source.Value });
            SettingsError = null;
        }
        catch (Exception e) when (e is ServiceUnavailableException or IpcException)
        {
            SettingsError = e.Message;
        }
    }

    private async Task ShowUnavailableAsync(Exception error)
    {
        var state = await Task.Run(() =>
        {
            try
            {
                return ServiceProcess.GetStatus();
            }
            catch (IOException)
            {
                return ServiceStatus.Running;
            }
        });

        (Problem, ProblemAction) = state switch
        {
            ServiceStatus.NotInstalled => ("The DdnsWindows service is not installed, so your records are not being updated.", "Install service"),
            ServiceStatus.Stopped => ("The DdnsWindows service is stopped, so your records are not being updated.", "Start service"),
            ServiceStatus.Changing => ("The DdnsWindows service is starting…", null),
            _ => ((string?)error.Message, (string?)null),
        };
        if (_fixError is not null && state is (ServiceStatus.NotInstalled or ServiceStatus.Stopped))
        {
            Problem = _fixError;
        }

        Summary = state switch
        {
            ServiceStatus.NotInstalled => "The service is not installed",
            ServiceStatus.Stopped => "The service is stopped",
            _ => "The service is not responding",
        };
        IPv4.Update(null);
        IPv6.Update(null);
        Records.Clear();
        CheckTimes = "";
        IsChecking = false;
        IsConnected = false;
    }

    private bool CanCheckNow => IsConnected && !IsChecking;

    [RelayCommand(CanExecute = nameof(CanCheckNow))]
    private async Task CheckNowAsync()
    {
        try
        {
            await Client.CheckNowAsync();
            IsChecking = true;
        }
        catch (Exception e) when (e is ServiceUnavailableException or IpcException)
        {
            await ShowUnavailableAsync(e);
        }
    }

    /// <summary>Installs or starts the service. Windows asks the user for permission first.</summary>
    [RelayCommand]
    private async Task FixProblemAsync()
    {
        const string installer = "DdnsWindows.Service.exe";
        const int cancelledByUser = 1223;

        _fixError = null;
        var path = Path.Combine(AppContext.BaseDirectory, installer);
        if (!File.Exists(path))
        {
            _fixError = $"{installer} is missing from {AppContext.BaseDirectory}. Unpack the whole zip into a folder, or use the setup program, and open DdnsWindows from there.";
            await RefreshAsync();
            return;
        }

        string? message = null;
        try
        {
            await using var report = new InstallReport();
            using var process = Process.Start(new ProcessStartInfo(path, ["install", "--report", report.Name])
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (process is not null)
            {
                await process.WaitForExitAsync();
                message = await report.GetMessageAsync();
                if (process.ExitCode != 0)
                {
                    _fixError = "The service could not be started. " + (message ?? $"The installer ended with code {process.ExitCode}.");
                    message = null;
                }
            }
        }
        catch (Win32Exception e)
        {
            _fixError = e.NativeErrorCode == cancelledByUser
                ? "The service was not installed, because Windows did not get permission. Try again and choose Yes."
                : $"Windows could not run {installer}: {e.Message}";
        }

        await RefreshAsync();
        if (message is not null)
        {
            InstallMessage?.Invoke(message);
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        UpdateStatus = "Checking…";
        try
        {
            var result = await _updates.CheckAsync();
            _lastUpdateCheck = DateTime.UtcNow;
            _updateUrl = result.Url;
            UpdateNotice = result.IsNewer ? $"DdnsWindows {result.Latest} is available. You have {AppInfo.Version}." : null;
            UpdateStatus = UpdateNotice
                ?? (result.Latest is null ? "No release has been published yet." : $"You have the latest version. The newest release is {result.Latest}.");
        }
        catch (UpdateCheckException e)
        {
            UpdateStatus = e.Message;
        }
    }

    [RelayCommand]
    private void OpenUpdate() => Views.MainWindow.OpenLink(_updateUrl);

    /// <summary>Looks once a day. After a failure, such as no network yet at sign-in, it tries again an hour later.</summary>
    private async Task CheckForUpdatesInBackgroundAsync()
    {
        if (DateTime.UtcNow - _lastUpdateCheck > TimeSpan.FromHours(24) && !CheckForUpdatesCommand.IsRunning)
        {
            await CheckForUpdatesCommand.ExecuteAsync(null);
        }
    }
}
