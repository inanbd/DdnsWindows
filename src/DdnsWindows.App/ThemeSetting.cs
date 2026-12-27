using System.Windows;
using Microsoft.Win32;

namespace DdnsWindows.App;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>The colours each user chose for the app. Kept per user, so it needs neither the service nor administrator rights.</summary>
internal static class ThemeSetting
{
    private const string Key = @"Software\DdnsWindows";
    private const string Name = "Theme";

    public static AppTheme Current
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return Enum.TryParse<AppTheme>(key?.GetValue(Name) as string, out var theme) && Enum.IsDefined(theme) ? theme : AppTheme.System;
        }

        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue(Name, value.ToString());
            Apply();
        }
    }

    /// <summary>Changes open windows as well.</summary>
    public static void Apply()
    {
#pragma warning disable WPF0001 // Setting the theme from code is still marked as experimental, unlike setting it in App.xaml.
        Application.Current.ThemeMode = Current switch
        {
            AppTheme.Light => ThemeMode.Light,
            AppTheme.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
#pragma warning restore WPF0001
    }

    public static void Forget() => Registry.CurrentUser.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);
}
