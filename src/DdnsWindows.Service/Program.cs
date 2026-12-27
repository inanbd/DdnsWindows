using DdnsWindows.Core;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Service;

const string help = """
    DdnsWindows service

    Usage: DdnsWindows.Service.exe <command>

      install                  Install or update the Windows service and start it.
      uninstall [--delete-data] Remove the service, and optionally its settings.
      status                   Show the current addresses and records.
      run                      Run in this console window instead of as a service.
    """;

try
{
    switch (args)
    {
        case [] or ["run"]:
            await ServiceHost.RunAsync();
            return 0;
        case ["install"]:
            var movedTo = ServiceInstaller.Install();
            Console.WriteLine($"{AppInfo.ServiceDisplayName} is installed and running.");
            if (movedTo is not null)
            {
                Console.WriteLine(ServiceInstaller.DescribeMove(movedTo));
            }

            return 0;
        case ["install", "--report", var pipeName]:
            // Started by the app, which shows the message itself.
            try
            {
                await InstallReport.SendAsync(pipeName, ServiceInstaller.Install() is { } folder ? ServiceInstaller.DescribeMove(folder) : "");
                return 0;
            }
            catch (Exception e)
            {
                await InstallReport.SendAsync(pipeName, e.Message);
                return 1;
            }
        case ["uninstall"] or ["uninstall", "--delete-data"]:
            ServiceInstaller.Uninstall(deleteData: args.Length == 2);
            Console.WriteLine($"{AppInfo.ServiceDisplayName} has been removed.");
            return 0;
        case ["status"]:
            await StatusCommand.RunAsync();
            return 0;
        default:
            Console.WriteLine(help);
            return args is ["--help" or "-h" or "/?"] ? 0 : 2;
    }
}
catch (Exception e) when (e is InstallException or ServiceUnavailableException or IpcException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
