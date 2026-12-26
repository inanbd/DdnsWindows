using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DdnsWindows.Core.Ipc;

public enum ServiceStatus
{
    NotInstalled,
    Stopped,
    Changing,
    Running,
}

/// <summary>Asks Windows about the installed service. None of this needs administrator rights.</summary>
[SupportedOSPlatform("windows")]
public static partial class ServiceProcess
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ErrorServiceDoesNotExist = 1060;
    private const uint StateStopped = 1;
    private const uint StateRunning = 4;

    public static ServiceStatus GetStatus() => Query() is not { } status
        ? ServiceStatus.NotInstalled
        : status.CurrentState switch
        {
            StateStopped => ServiceStatus.Stopped,
            StateRunning => ServiceStatus.Running,
            _ => ServiceStatus.Changing,
        };

    /// <summary>
    /// Throws unless the pipe belongs to the installed service. Otherwise any program could create a pipe with this
    /// name while the service is stopped and collect the passwords typed into the app.
    /// </summary>
    public static void Verify(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverId))
        {
            throw new IOException("The pipe server could not be identified.", new Win32Exception());
        }

        if (Query() is not { CurrentState: StateRunning } status || status.ProcessId != serverId)
        {
            throw new IOException("The pipe does not belong to the DdnsWindows service.");
        }
    }

    private static ServiceStatusProcess? Query()
    {
        var manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == 0)
        {
            throw new IOException("The service manager is not available.", new Win32Exception());
        }

        try
        {
            var service = OpenService(manager, AppInfo.ServiceName, ServiceQueryStatus);
            if (service == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                return error == ErrorServiceDoesNotExist ? null : throw new IOException("The service could not be queried.", new Win32Exception(error));
            }

            try
            {
                return QueryServiceStatusEx(service, 0, out var status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _)
                    ? status
                    : throw new IOException("The service could not be queried.", new Win32Exception());
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafeHandle pipe, out uint processId);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManager(string? machine, string? database, uint access);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenService(nint manager, string name, uint access);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatusEx(nint service, int infoLevel, out ServiceStatusProcess status, uint size, out uint needed);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);
}
