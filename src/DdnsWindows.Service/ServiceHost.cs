using System.Net.NetworkInformation;
using DdnsWindows.Core;
using DdnsWindows.Core.Engine;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Network;
using DdnsWindows.Core.Providers;
using DdnsWindows.Core.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

namespace DdnsWindows.Service;

internal static class ServiceHost
{
    public static async Task RunAsync()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddWindowsService(o => o.ServiceName = AppInfo.ServiceName);
        builder.Services.Configure<EventLogSettings>(o => o.SourceName = AppInfo.ServiceName);

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        builder.Services.AddSingleton(s => new ConfigStore(AppInfo.DataDirectory, s.GetRequiredService<ISecretProtector>(), s.GetRequiredService<ILogger<ConfigStore>>()));
        builder.Services.AddSingleton(s => new StateStore(AppInfo.DataDirectory, s.GetRequiredService<ILogger<StateStore>>()));
        builder.Services.AddSingleton(_ => ProviderRegistry.CreateDefault(ProviderRegistry.CreateHttpClient()));
        builder.Services.AddSingleton<ILocalIPv6Addresses, WindowsIPv6Addresses>();
        builder.Services.AddSingleton(s => new WebAddressDetector(
            WebAddressDetector.CreateHttpClient(RecordType.A),
            WebAddressDetector.CreateHttpClient(RecordType.AAAA),
            s.GetRequiredService<ILogger<WebAddressDetector>>()));
        builder.Services.AddSingleton<IAddressDetector, AddressDetector>();
        builder.Services.AddSingleton<DdnsEngine>();
        builder.Services.AddSingleton<UpdateScheduler>();
        builder.Services.AddSingleton<IPipeSecurity, WindowsPipeSecurity>();
        builder.Services.AddSingleton<IpcHandler>();
        builder.Services.AddSingleton<IpcServer>();
        builder.Services.AddHostedService<Worker>();

        await builder.Build().RunAsync();
    }

    private sealed class Worker(UpdateScheduler scheduler, IpcServer server, ILogger<Worker> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Fires on reconnecting, waking from sleep and switching networks, all of which can change the address.
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            try
            {
                await await Task.WhenAny(
                    Task.Run(() => scheduler.RunAsync(stoppingToken), CancellationToken.None),
                    Task.Run(() => server.RunAsync(stoppingToken), CancellationToken.None));
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // Windows only restarts a service that ends with an error; a clean shutdown would leave it stopped.
                logger.LogCritical(e, "The service has to restart because of an unexpected error");
                Environment.Exit(1);
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
            finally
            {
                NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            }
        }

        private void OnNetworkChanged(object? sender, EventArgs e) => scheduler.NetworkChanged();
    }
}
