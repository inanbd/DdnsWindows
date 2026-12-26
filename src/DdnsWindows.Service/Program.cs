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
            ServiceInstaller.Install();
            Console.WriteLine($"{AppInfo.ServiceDisplayName} is installed and running.");
            return 0;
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
catch (Exception e) when (e is InstallException or ServiceUnavailableException or IpcException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
