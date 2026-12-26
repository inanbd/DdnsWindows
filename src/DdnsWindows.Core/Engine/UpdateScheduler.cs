using System.Threading.Channels;
using DdnsWindows.Core.Storage;
using Microsoft.Extensions.Logging;

namespace DdnsWindows.Core.Engine;

/// <summary>Decides when to run an update cycle: on a timer, when a retry is due, when the network changes, or on request.</summary>
public sealed class UpdateScheduler(DdnsEngine engine, ConfigStore config, TimeProvider time, ILogger<UpdateScheduler> logger)
{
    private static readonly TimeSpan ShortestDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OfflineDelay = TimeSpan.FromMinutes(1);

    /// <summary>Connecting to a network raises a burst of events; waiting lets it settle.</summary>
    private static readonly TimeSpan NetworkSettleTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MinimumNetworkGap = TimeSpan.FromSeconds(30);

    private readonly Channel<CycleRequest?> _wakeups = Channel.CreateUnbounded<CycleRequest?>();

    /// <summary>Runs a cycle as soon as possible.</summary>
    public void Trigger(CycleRequest request) => _wakeups.Writer.TryWrite(request);

    /// <summary>Runs a cycle once the network has settled.</summary>
    public void NetworkChanged() => _wakeups.Writer.TryWrite(null);

    public async Task RunAsync(CancellationToken ct)
    {
        var request = new CycleRequest();
        while (true)
        {
            var online = false;
            try
            {
                online = await engine.RunCycleAsync(request, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(e, "The update cycle failed");
            }

            request = await WaitAsync(NextDelay(online), ct).ConfigureAwait(false);
        }
    }

    private TimeSpan NextDelay(bool online)
    {
        var delay = TimeSpan.FromMinutes(config.Current.Settings.IntervalMinutes);
        if (!online && delay > OfflineDelay)
        {
            delay = OfflineDelay;
        }

        if (online && engine.NextRetry() - time.GetUtcNow() is { } untilRetry && untilRetry < delay)
        {
            delay = untilRetry;
        }

        return delay < ShortestDelay ? ShortestDelay : delay;
    }

    private async Task<CycleRequest> WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        var due = time.GetUtcNow() + delay;
        while (true)
        {
            engine.SetNextCheck(due);
            var remaining = due - time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                return new CycleRequest();
            }

            using var timer = new CancellationTokenSource(remaining, time);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, ct);
            try
            {
                var wakeup = await _wakeups.Reader.ReadAsync(either.Token).ConfigureAwait(false);
                while (_wakeups.Reader.TryRead(out var next))
                {
                    wakeup = wakeup is null || next is null ? wakeup ?? next : wakeup.Merge(next);
                }

                if (wakeup is not null)
                {
                    return wakeup;
                }

                // Bring the next check forward, but not so far that a flapping adapter causes constant checks.
                var now = time.GetUtcNow();
                var earliest = (engine.LastCheck ?? DateTimeOffset.MinValue) + MinimumNetworkGap;
                var settled = now + NetworkSettleTime;
                var soon = settled > earliest ? settled : earliest;
                due = soon < due ? soon : due;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new CycleRequest();
            }
        }
    }
}
