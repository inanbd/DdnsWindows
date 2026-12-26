using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using DdnsWindows.Core;
using DdnsWindows.Core.Ipc;

namespace DdnsWindows.Service;

internal sealed class InstallException(string message) : Exception(message);

/// <summary>Registers the service. Both the setup program and the portable version use this, so they behave the same.</summary>
internal static class ServiceInstaller
{
    private const string Account = @"NT AUTHORITY\LocalService";
    private const string Description = "Keeps DNS records pointed at this computer's public IP address.";
    private static readonly TimeSpan StateTimeout = TimeSpan.FromSeconds(30);

    public static void Install()
    {
        RequireAdministrator();
        var program = Environment.ProcessPath ?? throw new InstallException("The location of this program is unknown.");
        RequireSharedLocation(program);

        string[] options =
        [
            "binPath=", $"\"{program}\"", "start=", "auto", "obj=", Account, "DisplayName=", AppInfo.ServiceDisplayName,
        ];
        if (ServiceProcess.GetStatus() == ServiceStatus.NotInstalled)
        {
            ServiceControl(["create", AppInfo.ServiceName, .. options]);
        }
        else
        {
            Stop();
            ServiceControl(["config", AppInfo.ServiceName, .. options]);
        }

        ServiceControl(["description", AppInfo.ServiceName, Description]);

        // Gives the service an identity of its own, so its folder can be closed to others that run as LocalService.
        ServiceControl(["sidtype", AppInfo.ServiceName, "unrestricted"]);
        ServiceControl(["failure", AppInfo.ServiceName, "reset=", "86400", "actions=", "restart/5000/restart/60000/restart/300000"]);

        SecureDataDirectory();
        if (!EventLog.SourceExists(AppInfo.ServiceName))
        {
            EventLog.CreateEventSource(AppInfo.ServiceName, "Application");
        }

        using var service = new ServiceController(AppInfo.ServiceName);
        try
        {
            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, StateTimeout);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            throw new InstallException($"The service was installed but did not start: {(e.InnerException ?? e).Message}");
        }
    }

    public static void Uninstall(bool deleteData)
    {
        RequireAdministrator();
        if (ServiceProcess.GetStatus() != ServiceStatus.NotInstalled)
        {
            Stop();
            ServiceControl(["delete", AppInfo.ServiceName]);
        }

        if (EventLog.SourceExists(AppInfo.ServiceName))
        {
            EventLog.DeleteEventSource(AppInfo.ServiceName);
        }

        if (deleteData && Directory.Exists(AppInfo.DataDirectory))
        {
            Directory.Delete(AppInfo.DataDirectory, recursive: true);
        }
    }

    private static void Stop()
    {
        using var service = new ServiceController(AppInfo.ServiceName);
        try
        {
            if (service.Status != ServiceControllerStatus.Stopped)
            {
                if (service.Status != ServiceControllerStatus.StopPending)
                {
                    service.Stop();
                }

                service.WaitForStatus(ServiceControllerStatus.Stopped, StateTimeout);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            throw new InstallException($"The running service could not be stopped: {(e.InnerException ?? e).Message}");
        }
    }

    private static void RequireAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new InstallException("This needs administrator rights. Run it from a terminal that was started as administrator.");
        }
    }

    /// <summary>The service account cannot read files inside anyone's user folder, so it would fail to start from there.</summary>
    private static void RequireSharedLocation(string program)
    {
        var userFolders = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!string.IsNullOrEmpty(userFolders) && program.StartsWith(userFolders + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InstallException(
                $"The service cannot run from inside {userFolders}. Move this folder somewhere else, for example to {Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DdnsWindows")}, and try again.");
        }
    }

    /// <summary>Limits the folder with the configuration and credentials to administrators and the service itself.</summary>
    private static void SecureDataDirectory()
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var service = ServiceIdentity.TryGetSid() ?? throw new InstallException("Windows did not create an identity for the service.");

        var directory = new DirectoryInfo(AppInfo.DataDirectory);
        if (directory.Exists)
        {
            // Every user may create folders here, so one that an administrator did not make could be a trap.
            var owner = directory.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            if (directory.LinkTarget is not null || (!administrators.Equals(owner) && !system.Equals(owner)))
            {
                throw new InstallException($"{directory.FullName} already exists but does not belong to DdnsWindows. Delete it and try again.");
            }
        }
        else
        {
            directory.Create();
        }

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(administrators);
        Allow(administrators, FileSystemRights.FullControl);
        Allow(system, FileSystemRights.FullControl);
        Allow(service, FileSystemRights.Modify);
        directory.SetAccessControl(security);

        void Allow(SecurityIdentifier identity, FileSystemRights rights) => security.AddAccessRule(new FileSystemAccessRule(
            identity, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
    }

    private static void ServiceControl(string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments)
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InstallException($"\"sc {arguments[0]}\" failed: {output.Trim()}");
        }
    }
}
