using Microsoft.Win32;

namespace DdnsWindows.App;

/// <summary>Shows the tray icon when the current user signs in. The service itself always starts with Windows.</summary>
internal static class StartupEntry
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "DdnsWindows";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(Name) is not null;
        }

        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (value)
            {
                key.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
            }
            else
            {
                key.DeleteValue(Name, throwOnMissingValue: false);
            }
        }
    }
}
