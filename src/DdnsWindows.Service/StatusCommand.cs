using DdnsWindows.Core;
using DdnsWindows.Core.Ipc;

namespace DdnsWindows.Service;

internal static class StatusCommand
{
    public static async Task RunAsync()
    {
        var status = await new IpcClient(AppInfo.PipeName, ServiceProcess.Verify).GetStatusAsync();
        Console.WriteLine($"Version     {status.Version}");
        Console.WriteLine($"Access      {(status.CanManage ? "full" : "view only")}");
        Console.WriteLine($"IPv4        {status.IPv4.Address ?? status.IPv4.Error}");
        Console.WriteLine($"IPv6        {status.IPv6.Address ?? status.IPv6.Error}");
        Console.WriteLine($"Last check  {status.LastCheck?.ToLocalTime().ToString("g") ?? "not yet"}");
        foreach (var record in status.Records)
        {
            foreach (var type in record.Types)
            {
                Console.WriteLine($"{record.Hostname}  {type.Type}  {type.Health}  {type.Error ?? type.Address}");
            }
        }
    }
}
