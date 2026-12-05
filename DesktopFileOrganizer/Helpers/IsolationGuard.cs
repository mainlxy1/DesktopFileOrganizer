using System.Text.Json;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Helpers;

/// <summary>
/// 测试路径必须落在专用工作区。用规范化路径和最终解析路径拒绝重解析点、祖先重叠和正式归档。
/// 正式归档来自实际配置文件，不靠目录名称。
/// </summary>
public static class IsolationGuard
{
    public static string? DescribeOverlap(AppLaunchOptions options)
    {
        if (!options.Automation)
            return null;

        return DescribeOverlap(
            options.DataDirectory,
            options.ConfigDirectory,
            options.LogsDirectory,
            options.SourceRoot,
            options.CrashFile,
            options.DumpUiDirectory,
            options.ExerciseDirectory,
            options.DumpSettingsFile,
            options.ListenAckFile,
            options.AutoOnceFile);
    }

    public static string? DescribeRuntimePaths(bool automation, string? source, string? archive, IEnumerable<string?>? dataPaths)
    {
        if (!automation)
            return null;

        var blocked = ProtectedRoots();
        var watched = new List<string>();
        foreach (var path in new[] { source, archive })
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;
            var error = Check(path, blocked);
            if (error != null)
                return error;
            watched.Add(Path.GetFullPath(path));
        }

        if (dataPaths != null)
        {
            foreach (var path in dataPaths)
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                var error = Check(path, blocked);
                if (error != null)
                    return error;
                watched.Add(Path.GetFullPath(path));
            }
        }

        if (watched.Count >= 2)
        {
            var sourceFull = string.IsNullOrWhiteSpace(source) ? null : Path.GetFullPath(source);
            var archiveFull = string.IsNullOrWhiteSpace(archive) ? null : Path.GetFullPath(archive);
            if (sourceFull != null && archiveFull != null && (IsUnder(sourceFull, archiveFull) || IsUnder(archiveFull, sourceFull)))
                return "测试来源与归档目录重叠，已拒绝使用";
            if (dataPaths != null)
            {
                foreach (var path in dataPaths)
                {
                    if (string.IsNullOrWhiteSpace(path))
                        continue;
                    var full = Path.GetFullPath(path);
                    if (archiveFull != null && (IsUnder(archiveFull, full) || IsUnder(full, archiveFull)))
                        return "测试归档目录与数据目录重叠，已拒绝使用";
                    if (sourceFull != null && (IsUnder(sourceFull, full) || IsUnder(full, sourceFull)))
                        return "测试来源与数据目录重叠，已拒绝使用";
                }
            }
        }

        return null;
    }

    public static string? DescribeConfiguredArchive(AppLaunchOptions options)
    {
        if (!options.Automation)
            return null;

        var settings = SettingsPath(options);
        if (string.IsNullOrWhiteSpace(settings) || !File.Exists(settings))
            return null;

        var archive = ReadArchive(settings);
        if (string.IsNullOrWhiteSpace(archive))
            return null;

        return Check(archive, ProtectedRoots());
    }

    public static string? DescribeOverlap(params string?[] paths)
    {
        var blocked = ProtectedRoots();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;
            var error = Check(path, blocked);
            if (error != null)
                return error;
        }

        return null;
    }

    private static string? SettingsPath(AppLaunchOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.DataDirectory))
            return Path.Combine(options.DataDirectory, "Config", "settings.json");
        if (!string.IsNullOrWhiteSpace(options.ConfigDirectory))
            return Path.Combine(options.ConfigDirectory, "settings.json");
        return null;
    }

    private static List<string> ProtectedRoots()
    {
        var roots = new List<string>();
        Add(roots, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer"));
        foreach (var file in FormalSettingFiles())
        {
            var archive = ReadArchive(file);
            if (!string.IsNullOrWhiteSpace(archive))
                Add(roots, archive);
        }

        return roots;
    }

    private static IEnumerable<string> FormalSettingFiles()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer", "Config", "settings.json");
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "DesktopFileOrganizer.csproj")))
                continue;
            yield return Path.Combine(dir.FullName, "bin", "Debug", "net8.0-windows", "Config", "settings.json");
            yield return Path.Combine(dir.FullName, "bin", "Release", "net8.0-windows", "Config", "settings.json");
            yield break;
        }
    }

    private static string? ReadArchive(string settingsFile)
    {
        try
        {
            if (!File.Exists(settingsFile))
                return null;
            using var document = JsonDocument.Parse(File.ReadAllText(settingsFile));
            if (document.RootElement.TryGetProperty("ArchiveRootPath", out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }

        return null;
    }

    private static void Add(List<string> roots, string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!roots.Any(item => item.Equals(full, StringComparison.OrdinalIgnoreCase)))
                roots.Add(full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }
    }

    private static string? Check(string path, IReadOnlyList<string> blocked)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "路径无效，已拒绝启动";
        }

        if (!InWorkspace(full))
            return "测试路径不在专用测试工作区，已拒绝启动：" + full;

        var overlap = Overlaps(full, blocked);
        if (overlap != null)
            return overlap;

        var existing = full;
        while (!string.IsNullOrEmpty(existing) && !Directory.Exists(existing) && !File.Exists(existing))
        {
            var parent = Path.GetDirectoryName(existing);
            if (string.IsNullOrEmpty(parent) || parent == existing)
                return "测试路径的上级目录不存在，已拒绝启动";
            existing = parent;
        }

        if (NativeFileSystem.IsReparsePoint(existing))
            return "测试路径包含重解析点，已拒绝启动";

        var final = NativeFileSystem.FinalPath(existing) ?? existing;
        var suffix = full.Length > existing.Length ? full[existing.Length..] : string.Empty;
        var resolved = final + suffix;
        try
        {
            resolved = Path.GetFullPath(resolved);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "测试路径无法解析，已拒绝启动";
        }

        if (!InWorkspace(resolved))
            return "测试路径解析后离开测试工作区，已拒绝启动";

        var cursor = existing;
        while (!string.IsNullOrEmpty(cursor))
        {
            if ((Directory.Exists(cursor) || File.Exists(cursor)) && NativeFileSystem.IsReparsePoint(cursor))
                return "测试路径的上级目录是重解析点，已拒绝启动";
            var parent = Path.GetDirectoryName(cursor);
            if (string.IsNullOrEmpty(parent) || parent == cursor)
                break;
            cursor = parent;
        }

        return Overlaps(resolved, blocked);
    }

    private static bool InWorkspace(string full)
    {
        var parts = full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part.Equals("dfo-tests", StringComparison.OrdinalIgnoreCase) || part.Equals("_dfo_tests", StringComparison.OrdinalIgnoreCase));
    }

    private static string? Overlaps(string full, IReadOnlyList<string> blocked)
    {
        foreach (var root in blocked)
        {
            if (IsUnder(full, root) || IsUnder(root, full))
                return "测试目录与真实桌面、正式用户目录或正式归档重叠，已拒绝启动";
        }

        return null;
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return false;
        var left = Path.TrimEndingDirectorySeparator(path);
        var right = Path.TrimEndingDirectorySeparator(root);
        return left.Equals(right, StringComparison.OrdinalIgnoreCase)
               || left.StartsWith(right + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
