using System.Reflection;

namespace DdnsWindows.Core;

public static class AppInfo
{
    public const string ServiceName = "DdnsWindows";
    public const string ServiceDisplayName = "DdnsWindows Dynamic DNS";
    public const string PipeName = "DdnsWindows.Control";
    public const string DeveloperName = "Kaizar Tariq Inan";
    public const string DeveloperUrl = "https://github.com/inanbd";
    public const string ProjectUrl = "https://github.com/inanbd/DdnsWindows";

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>Sent to DNS providers. Several of them reject clients without an identifying user agent.</summary>
    public static string UserAgent => $"DdnsWindows/{Version}";

    /// <summary>Only administrators and the service can read this folder; the installer sets its permissions.</summary>
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DdnsWindows");
}
