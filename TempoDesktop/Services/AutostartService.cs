using System.IO;
using Microsoft.Win32;

namespace TempoDesktop.Services;

public static class AutostartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "TempoDesktopSync";

    internal static bool IsValidAutostartTarget(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        string fileName = Path.GetFileName(exePath.Trim());
        if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return false;

        if (fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("testhost.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("vstest.console.exe", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    public static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutostart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return false;

            if (enable)
            {
                string exePath = Environment.ProcessPath ?? "";
                if (!IsValidAutostartTarget(exePath))
                {
                    Console.WriteLine($"[Autostart] Refusing to register non-app target: {exePath}");
                    return false;
                }

                key.SetValue(AppName, $"\"{exePath}\" --minimized");
                return true;
            }

            key.DeleteValue(AppName, false);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Autostart] Error updating registry: {ex.Message}");
            return false;
        }
    }
}
