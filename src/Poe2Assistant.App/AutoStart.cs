using Microsoft.Win32;

namespace Poe2Assistant.App;

/// <summary>
/// "Start with Windows": the same HKCU Run value the installer's startup task writes (and its uninstaller removes), so the
/// tray toggle and the installer agree. Started that way the app gets --tray and waits quietly in the tray.
/// </summary>
static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "PoE2 Assistant"; // installer/Poe2Assistant.iss: ValueName "{#AppName}"

    static string Command => $"\"{Environment.ProcessPath ?? throw new IOException("can't tell where the app is installed")}\" --tray";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string v && v.Length > 0;
        }
    }

    public static void Set(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (on) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
