using Microsoft.Win32;

namespace SnowRunnerRpmSound;

/// <summary>"Start with Windows" via the current user's Run key; the registry is the source of truth, not the settings file.</summary>
static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "SnowRunnerRpmSound";
    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool Enabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Name) is string; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue(Name, Command); else k.DeleteValue(Name, false);
        }
    }

    /// <summary>Points an existing entry at this exe, e.g. after the app folder was moved.</summary>
    public static void Refresh()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key, true);
        if (k?.GetValue(Name) is string v && v != Command) k.SetValue(Name, Command);
    }
}
