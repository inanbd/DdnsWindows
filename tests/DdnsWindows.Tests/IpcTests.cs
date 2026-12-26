using System.IO.Pipes;
using DdnsWindows.Core.Engine;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Providers;
using DdnsWindows.Core.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace DdnsWindows.Tests;

/// <summary>Exercises the real client and server over a real pipe, without the Windows security around it.</summary>
public sealed class IpcTests : IAsyncLifetime
{
    private sealed class OpenPipe(string name) : IPipeSecurity
    {
        public ClientAccess Access { get; set; } = ClientAccess.Manage;

        public NamedPipeServerStream Create(bool first) =>
            new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        public ClientAccess Identify(NamedPipeServerStream pipe) => Access;
    }

    private readonly TempFolder _folder = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string _name = "ddnswindows-test-" + Guid.NewGuid().ToString("N")[..8];
    private readonly FakeProvider _provider = new(hasRecordApi: true);
    private OpenPipe _security = null!;
    private IpcClient _client = null!;
    private ConfigStore _config = null!;
    private Task _running = Task.CompletedTask;

    public Task InitializeAsync()
    {
        _config = new ConfigStore(_folder.Path, new FakeProtector(), NullLogger<ConfigStore>.Instance);
        var providers = new ProviderRegistry([_provider, new NamecheapProvider(new HttpClient())]);
        var engine = new DdnsEngine(_config, new StateStore(_folder.Path, NullLogger<StateStore>.Instance), providers, new FakeDetector(), TimeProvider.System, NullLogger<DdnsEngine>.Instance);
        var scheduler = new UpdateScheduler(engine, _config, TimeProvider.System, NullLogger<UpdateScheduler>.Instance);
        _security = new OpenPipe(_name);
        _client = new IpcClient(_name);
        _running = new IpcServer(_security, new IpcHandler(_config, engine, scheduler, providers), NullLogger<IpcServer>.Instance).RunAsync(_stop.Token);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _running);
        _folder.Dispose();
    }

    private static AccountView Account(string server = "https://dns.test/update", string? password = "hunter2") => new()
    {
        Name = "Mine",
        ProviderId = "fake",
        Settings = new Dictionary<string, string> { ["server"] = server },
        NewSecrets = password is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["password"] = password },
    };

    [Fact]
    public async Task Accounts_can_be_saved_and_edited_without_revealing_the_secret()
    {
        var id = await _client.SaveAccountAsync(Account());
        var view = Assert.Single((await _client.GetConfigAsync()).Accounts);
        Assert.Equal(["password"], view.SavedSecrets);
        Assert.Empty(view.NewSecrets);
        Assert.DoesNotContain("hunter2", File.ReadAllText(Path.Combine(_folder.Path, "config.json")));

        await _client.SaveAccountAsync(view with { Name = "Renamed", Settings = new Dictionary<string, string> { ["server"] = "https://dns.test/other" } });
        var saved = Assert.Single(_config.Current.Accounts);
        Assert.Equal((id, "Renamed", "hunter2"), (saved.Id, saved.Name, _config.Unprotect(saved)["password"]));
    }

    [Fact]
    public async Task A_saved_secret_cannot_be_redirected_to_another_server()
    {
        var id = await _client.SaveAccountAsync(Account());
        var hijack = Account("https://evil.test/update", password: null) with { Id = id };
        Assert.Contains("enter Password again", (await Assert.ThrowsAsync<IpcException>(() => _client.SaveAccountAsync(hijack))).Message);
        await Assert.ThrowsAsync<IpcException>(() => _client.ListRecordsAsync(hijack));
        Assert.Null(_provider.LastSettings);
    }

    [Fact]
    public async Task Listing_records_works_before_the_account_is_saved()
    {
        Assert.Equal("a.example.com", Assert.Single(await _client.ListRecordsAsync(Account() with { Name = "" })).Hostname);
        Assert.Equal("hunter2", _provider.LastSettings!["password"]);
        Assert.Empty(_config.Current.Accounts);
    }

    [Fact]
    public async Task Invalid_input_is_refused_with_a_reason()
    {
        async Task Refuses(string reason, Func<Task> action) =>
            Assert.Contains(reason, (await Assert.ThrowsAsync<IpcException>(action)).Message);

        await Refuses("Password is required", () => _client.SaveAccountAsync(Account(password: null)));
        await Refuses("Enter a name", () => _client.SaveAccountAsync(Account() with { Name = " " }));
        await Refuses("Choose a provider", () => _client.SaveAccountAsync(Account() with { ProviderId = "nope" }));

        var id = await _client.SaveAccountAsync(Account());
        await Refuses("already an account", () => _client.SaveAccountAsync(Account() with { Name = "mine" }));

        var record = new RecordConfig { AccountId = id, Hostname = "Home.Example.com." };
        await _client.SaveRecordAsync(record);
        Assert.Equal("home.example.com", Assert.Single(_config.Current.Records).Hostname);
        await Refuses("already in the list", () => _client.SaveRecordAsync(record));
        await Refuses("not a valid hostname", () => _client.SaveRecordAsync(record with { Hostname = "a b.example.com" }));
        await Refuses("Choose IPv4", () => _client.SaveRecordAsync(record with { Hostname = "x.example.com", UpdateIPv4 = false }));
        await Refuses("no longer exists", () => _client.SaveRecordAsync(record with { Id = Guid.NewGuid(), Hostname = "x.example.com" }));
        await Refuses("still used", () => _client.DeleteAccountAsync(id));
        await Refuses("between 1 and 1440", () => _client.SaveSettingsAsync(new AppSettings { IntervalMinutes = 0 }));
    }

    [Fact]
    public async Task IPv6_is_dropped_where_the_provider_lacks_it()
    {
        var id = await _client.SaveAccountAsync(new AccountView
        {
            Name = "NC",
            ProviderId = "namecheap",
            Settings = new Dictionary<string, string> { ["domain"] = "example.com" },
            NewSecrets = new Dictionary<string, string> { ["password"] = "p" },
        });
        await _client.SaveRecordAsync(new RecordConfig { AccountId = id, Hostname = "home.example.com", UpdateIPv6 = true, CreateIfMissing = true });
        var record = Assert.Single(_config.Current.Records);
        Assert.False(record.UpdateIPv6);
        Assert.False(record.CreateIfMissing);
        await Assert.ThrowsAsync<IpcException>(() => _client.SaveRecordAsync(new RecordConfig { AccountId = id, Hostname = "home.other.com" }));
    }

    [Fact]
    public async Task Standard_users_can_only_look()
    {
        await _client.SaveAccountAsync(Account());
        _security.Access = ClientAccess.View;
        Assert.False((await _client.GetStatusAsync()).CanManage);
        await _client.CheckNowAsync();
        await _client.GetActivityAsync();
        await Assert.ThrowsAsync<IpcException>(() => _client.GetConfigAsync());
        await Assert.ThrowsAsync<IpcException>(() => _client.SaveSettingsAsync(new AppSettings()));
        await Assert.ThrowsAsync<IpcException>(() => _client.UpdateRecordAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Many_clients_can_connect_at_once_and_bad_ones_do_no_harm()
    {
        await using (var broken = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await broken.ConnectAsync(2000);
            await broken.WriteAsync(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F });
        }

        await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => _client.GetStatusAsync()));
    }

    [Fact]
    public async Task A_missing_service_is_reported() =>
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => new IpcClient(_name + "-none").GetStatusAsync());
}
