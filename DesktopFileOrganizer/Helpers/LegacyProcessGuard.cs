using System.ComponentModel;
using System.Diagnostics;

namespace DesktopFileOrganizer.Helpers;

/// <summary>
/// 识别仍在运行的其他副本。只读取路径和文件版本，不结束进程。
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
                var version = string.IsNullOrWhiteSpace(path) ? "未知" : FileVersionInfo.GetVersionInfo(path).FileVersion ?? "未知";
                return "发现正在运行的其他版本或副本：" + path + "，文件版本 " + version + "。请先正常退出后再整理。本程序不会强制结束可能正在移动文件的程序。";
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                return "发现其他正在运行的桌面文件整理进程，但无法读取其程序路径。请先正常退出。本程序不会强制结束它。";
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
