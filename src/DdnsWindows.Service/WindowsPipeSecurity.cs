using System.IO.Pipes;
using System.Security.Claims;
using System.Security.Principal;
using DdnsWindows.Core;
using DdnsWindows.Core.Ipc;

namespace DdnsWindows.Service;

/// <summary>Lets signed-in users connect, and recognises which of them are administrators.</summary>
internal sealed class WindowsPipeSecurity : IPipeSecurity
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SignedInUsers = new(WellKnownSidType.InteractiveSid, null);

    private readonly PipeSecurity _security = new();

    public WindowsPipeSecurity()
    {
        using var identity = WindowsIdentity.GetCurrent();

        // Only the owner may create instances of the pipe. Other services share the LocalService account, so prefer
        // the identity that belongs to this service alone.
        var owner = ServiceIdentity.TryGetSid() is { } sid && identity.Groups?.Contains(sid) == true ? sid : identity.User!;
        _security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        _security.AddAccessRule(new PipeAccessRule(Administrators, PipeAccessRights.ReadWrite, System.Security.AccessControl.AccessControlType.Allow));
        _security.AddAccessRule(new PipeAccessRule(SignedInUsers, PipeAccessRights.ReadWrite, System.Security.AccessControl.AccessControlType.Allow));

        // Loads everything Identify needs. Loading files while impersonating a client would fail.
        _ = GetAccess(identity);
    }

    public NamedPipeServerStream Create(bool first) => NamedPipeServerStreamAcl.Create(
        AppInfo.PipeName,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0),
        inBufferSize: 0,
        outBufferSize: 0,
        _security);

    public ClientAccess Identify(NamedPipeServerStream pipe)
    {
        WindowsIdentity? client = null;
        pipe.RunAsClient(() => client = WindowsIdentity.GetCurrent(TokenAccessLevels.Query));
        using (client)
        {
            return client is null ? ClientAccess.View : GetAccess(client);
        }
    }

    /// <summary>
    /// Recognises administrators whether or not their program runs elevated. An unelevated program still carries the
    /// Administrators group, marked as usable for denying access only.
    /// </summary>
    private static ClientAccess GetAccess(WindowsIdentity identity) =>
        identity.Claims.Any(c => c.Type is ClaimTypes.GroupSid or ClaimTypes.DenyOnlySid && c.Value == Administrators.Value)
            ? ClientAccess.Manage
            : ClientAccess.View;
}

internal static class ServiceIdentity
{
    /// <summary>The security identifier Windows gives this service, or null if the service is not installed.</summary>
    public static SecurityIdentifier? TryGetSid()
    {
        try
        {
            return (SecurityIdentifier)new NTAccount("NT SERVICE", AppInfo.ServiceName).Translate(typeof(SecurityIdentifier));
        }
        catch (IdentityNotMappedException)
        {
            return null;
        }
    }
}
