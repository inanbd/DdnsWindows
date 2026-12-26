using DdnsWindows.Core.Engine;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Providers;
using DdnsWindows.Core.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DdnsWindows.Tests;

public sealed class EngineTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeDetector _detector = new();
    private FakeProvider _provider = new();
    private DdnsEngine _engine = null!;
    private ConfigStore _config = null!;

    public EngineTests() => Restart();

    public void Dispose() => _folder.Dispose();

    /// <summary>Builds everything again from the files on disk, as a restart of the service would.</summary>
    private void Restart()
    {
        _config = new ConfigStore(_folder.Path, new FakeProtector(), NullLogger<ConfigStore>.Instance);
        var state = new StateStore(_folder.Path, NullLogger<StateStore>.Instance);
        _engine = new DdnsEngine(_config, state, new ProviderRegistry([_provider]), _detector, _time, NullLogger<DdnsEngine>.Instance);
    }

    private RecordConfig AddRecord(bool ipv6 = false, string hostname = "home.example.com")
    {
        var account = new AccountConfig
        {
            Id = Guid.NewGuid(),
            Name = "Test",
            ProviderId = "fake",
            Settings = new Dictionary<string, string> { ["server"] = "https://dns.test" },
            ProtectedSecrets = new Dictionary<string, string> { ["password"] = _config.Protect("hunter2") },
        };
        var record = new RecordConfig { Id = Guid.NewGuid(), AccountId = account.Id, Hostname = hostname, UpdateIPv6 = ipv6 };
        _config.Update(c => c with { Accounts = [.. c.Accounts, account], Records = [.. c.Records, record] });
        return record;
    }

    private Task<bool> Cycle(CycleRequest? request = null) => _engine.RunCycleAsync(request ?? new CycleRequest(), default);

    private RecordTypeStatus Status(int record = 0) => _engine.GetStatus().Records[record].Types[0];

    [Fact]
    public async Task Sends_an_address_once_and_again_only_when_it_changes()
    {
        AddRecord();
        await Cycle();
        await Cycle();
        Assert.Equal("8.8.8.8", Assert.Single(_provider.Updates).Address.ToString());
        Assert.Equal("hunter2", _provider.LastSettings!["password"]);
        Assert.Equal(RecordHealth.Ok, Status().Health);

        _detector.IPv4 = "8.8.4.4";
        await Cycle();
        Assert.Equal("8.8.4.4", _provider.Updates[^1].Address.ToString());
        Assert.Contains(_engine.GetActivity(), a => a.Message.Contains("changed from 8.8.8.8 to 8.8.4.4"));
    }

    [Fact]
    public async Task Does_not_repeat_an_accepted_update_after_a_restart()
    {
        AddRecord();
        await Cycle();
        Restart();
        await Cycle();
        Assert.Single(_provider.Updates);
    }

    [Fact]
    public async Task Check_now_does_not_repeat_updates_to_services_that_would_count_it_as_abuse()
    {
        var record = AddRecord();
        await Cycle();
        await Cycle(new CycleRequest(CheckAll: true));
        Assert.Single(_provider.Updates);

        await Cycle(new CycleRequest(false, record.Id));
        Assert.Equal(2, _provider.Updates.Count);
    }

    [Fact]
    public async Task Verifies_readable_records_every_hour_and_on_request()
    {
        _provider = new FakeProvider(hasRecordApi: true);
        Restart();
        AddRecord();
        await Cycle();
        _time.Advance(TimeSpan.FromMinutes(59));
        await Cycle();
        Assert.Single(_provider.Updates);
        _time.Advance(TimeSpan.FromMinutes(1));
        await Cycle();
        Assert.Equal(2, _provider.Updates.Count);
        await Cycle(new CycleRequest(CheckAll: true));
        Assert.Equal(3, _provider.Updates.Count);
    }

    [Fact]
    public async Task Backs_off_after_temporary_failures_and_recovers()
    {
        AddRecord();
        _provider.OnUpdate = _ => throw new ProviderException("down", RetryPolicy.Soon);
        await Cycle();
        Assert.Equal(_time.GetUtcNow().AddMinutes(1), _engine.NextRetry());
        await Cycle();
        Assert.Single(_provider.Updates);

        _time.Advance(TimeSpan.FromMinutes(1));
        await Cycle();
        Assert.Equal(_time.GetUtcNow().AddMinutes(2), _engine.NextRetry());
        Assert.Single(_engine.GetActivity(), a => a.Level == ActivityLevel.Error);

        _provider.OnUpdate = _ => UpdateResult.Updated;
        _time.Advance(TimeSpan.FromMinutes(2));
        await Cycle();
        Assert.Equal((RecordHealth.Ok, null), (Status().Health, Status().Error));
        Assert.Null(_engine.NextRetry());
    }

    [Fact]
    public async Task A_rejected_record_stays_paused_even_when_the_address_changes()
    {
        AddRecord();
        _provider.OnUpdate = _ => throw new ProviderException("wrong password", RetryPolicy.AfterUserAction);
        await Cycle();
        _detector.IPv4 = "8.8.4.4";
        _time.Advance(TimeSpan.FromDays(60));
        await Cycle();
        Assert.Single(_provider.Updates);
        Assert.Equal(RecordHealth.Blocked, Status().Health);

        await Cycle(new CycleRequest(CheckAll: true));
        Assert.Equal(2, _provider.Updates.Count);
    }

    [Fact]
    public async Task A_wait_demanded_by_the_provider_cannot_be_skipped()
    {
        var record = AddRecord();
        _provider.OnUpdate = _ => throw new ProviderException("911", RetryPolicy.Soon, TimeSpan.FromMinutes(30));
        await Cycle();
        await Cycle(new CycleRequest(true, record.Id));
        _time.Advance(TimeSpan.FromMinutes(29));
        await Cycle(new CycleRequest(true, record.Id));
        Assert.Single(_provider.Updates);
        _time.Advance(TimeSpan.FromMinutes(1));
        await Cycle();
        Assert.Equal(2, _provider.Updates.Count);
    }

    [Fact]
    public async Task One_broken_record_does_not_stop_the_others()
    {
        AddRecord(hostname: "bad.example.com");
        AddRecord(hostname: "good.example.com");
        _provider.OnUpdate = t => t.Hostname.StartsWith("bad", StringComparison.Ordinal) ? throw new InvalidOperationException("bug") : UpdateResult.Updated;
        await Cycle();
        Assert.Equal(RecordHealth.Error, Status(0).Health);
        Assert.Equal(RecordHealth.Ok, Status(1).Health);
    }

    [Fact]
    public async Task Leaves_records_alone_when_their_address_is_unknown()
    {
        AddRecord(ipv6: true);
        await Cycle();
        Assert.Equal(RecordType.A, Assert.Single(_provider.Updates).Type);
        Assert.NotNull(_engine.GetStatus().IPv6.Error);

        _detector.IPv4 = null;
        Assert.False(await Cycle());
        Assert.Equal("8.8.8.8", _engine.GetStatus().IPv4.Address);
    }

    [Fact]
    public async Task An_overdue_retry_without_an_address_does_not_cause_constant_checks()
    {
        AddRecord();
        _provider.OnUpdate = _ => throw new ProviderException("down", RetryPolicy.Soon);
        await Cycle();
        _detector.IPv4 = null;
        _detector.IPv6 = "2a00:1450::1";
        _time.Advance(TimeSpan.FromMinutes(5));
        await Cycle();
        Assert.Null(_engine.NextRetry());
    }

    [Fact]
    public async Task Ignores_the_result_for_a_record_that_was_deleted_meanwhile()
    {
        AddRecord();
        _provider.OnUpdate = _ =>
        {
            _config.Update(c => c with { Records = [] });
            return UpdateResult.Updated;
        };
        await Cycle();
        Assert.DoesNotContain(_engine.GetActivity(), a => a.Level == ActivityLevel.Success);
    }

    [Fact]
    public async Task Credentials_from_another_computer_are_reported_and_not_retried()
    {
        AddRecord();
        _config.Update(c => c with
        {
            Accounts = [c.Accounts[0] with { ProtectedSecrets = new Dictionary<string, string> { ["password"] = "copied" } }],
        });
        await Cycle();
        Assert.Empty(_provider.Updates);
        Assert.Equal(RecordHealth.Blocked, Status().Health);
        Assert.Contains("Enter them again", Status().Error);
    }

    [Fact]
    public async Task The_scheduler_runs_on_its_timer_and_on_request()
    {
        var record = AddRecord();
        var scheduler = new UpdateScheduler(_engine, _config, _time, NullLogger<UpdateScheduler>.Instance);
        using var stop = new CancellationTokenSource();
        var running = scheduler.RunAsync(stop.Token);
        await Until(() => _provider.Updates.Count == 1 && _engine.GetStatus().NextCheck is not null);
        Assert.Equal(_time.GetUtcNow().AddMinutes(5), _engine.GetStatus().NextCheck);

        _detector.IPv4 = "8.8.4.4";
        await Until(() =>
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            return _provider.Updates.Count == 2;
        });

        scheduler.Trigger(new CycleRequest(false, record.Id));
        await Until(() => _provider.Updates.Count == 3);

        _detector.IPv4 = "8.8.8.8";
        scheduler.NetworkChanged();
        await Until(() => _engine.GetStatus().NextCheck <= _time.GetUtcNow().AddSeconds(35));

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public void A_damaged_file_is_kept_aside()
    {
        File.WriteAllText(Path.Combine(_folder.Path, "config.json"), "{ not json");
        Restart();
        Assert.Empty(_config.Current.Records);
        Assert.Single(Directory.GetFiles(_folder.Path, "config.json.damaged-*"));
    }

    [Fact]
    public void Requests_that_wait_together_are_merged()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var merged = new CycleRequest(false, a).Merge(new CycleRequest(true, a, b));
        Assert.True(merged.CheckAll);
        Assert.Equal([a, b], merged.ForceRecordIds);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail("The condition was not met in time.");
    }
}
