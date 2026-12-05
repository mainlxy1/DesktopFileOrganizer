using System.ComponentModel;
using System.Diagnostics;

namespace DesktopFileOrganizer.Helpers;

/// <summary>
/// 
/// </summary>
public static class LegacyProcessGuard
{
    public static string? DescribeOther(string? sourceRoot = null)
    {
        if (IsIsolatedTestWorkspace(sourceRoot))
            return null;

        var self = Process.GetCurrentProcess().Id;
        foreach (var process in Process.GetProcessesByName("DesktopFileOrganizer"))
        {
            if (process.Id == self)
                continue;

            try
            {
                var path = process.MainModule?.FileName ?? string.Empty;
                var version = string.IsNullOrWhiteSpace(path) ? L.Get("Zd9c32a4c3d") : FileVersionInfo.GetVersionInfo(path).FileVersion ?? L.Get("Zd9c32a4c3d");
                return L.Get("Z494d188c68") + path + L.Get("Z265129eaf0") + version + L.Get("Z389c335ba8");
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                return L.Get("Z0fe03ca712");
            }
        }

        return null;
    }

    private static bool IsIsolatedTestWorkspace(string? sourceRoot)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot))
            return false;
        var parts = sourceRoot.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part.Equals("dfo-tests", StringComparison.OrdinalIgnoreCase) || part.Equals("_dfo_tests", StringComparison.OrdinalIgnoreCase));
    }
}
