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
                var version = string.IsNullOrWhiteSpace(path) ? L.Get("Phrase.Unknown") : FileVersionInfo.GetVersionInfo(path).FileVersion ?? L.Get("Phrase.Unknown");
                return L.Format("Phrase.FileVersionExitItNormallyBefore", L.Get("Phrase.AnotherVersionOrCopyIsRunning"), path, version);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                return L.Get("Phrase.AnotherDesktopFileOrganizerProcessIs");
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
