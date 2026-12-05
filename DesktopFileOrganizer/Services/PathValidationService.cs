using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

/// <summary>
/// 归档路径安全检查。包含关系按规范化后的目录边界判断，并解析重解析点。
/// </summary>
public sealed class PathValidationService
{
    public PathValidationResult ValidateArchiveRoot(string? archiveRoot, string? sourceRoot, string? applicationDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot))
            return PathValidationResult.Fail("请先选择目标归档目录");
        if (string.IsNullOrWhiteSpace(sourceRoot))
            return PathValidationResult.Fail("整理来源无效");
        if (!IsFullyQualified(archiveRoot) || !IsFullyQualified(sourceRoot))
            return PathValidationResult.Fail("来源和目标都必须是绝对路径");

        string source;
        string archive;
        try
        {
            source = Normalize(sourceRoot);
            archive = Normalize(archiveRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return PathValidationResult.Fail("路径无法解析：" + ex.Message);
        }

        if (!Path.IsPathRooted(source) || !Path.IsPathRooted(archive))
            return PathValidationResult.Fail("来源和目标都必须是绝对路径");

        var finalSource = NativeFileSystem.TryGetFinalPath(source);
        var finalArchive = NativeFileSystem.TryGetFinalPath(archive);
        if (string.IsNullOrWhiteSpace(finalSource) || string.IsNullOrWhiteSpace(finalArchive))
            return PathValidationResult.Fail("路径无法安全解析，已拒绝使用");

        if (Same(source, archive) || Same(finalSource, finalArchive))
            return PathValidationResult.Fail("目标目录不能与来源目录相同");

        if (IsSameOrSubPath(source, archive) || IsSameOrSubPath(finalSource, finalArchive))
            return PathValidationResult.Fail("目标目录不能位于桌面或来源目录内部");

        if (IsSameOrSubPath(archive, source) || IsSameOrSubPath(finalArchive, finalSource))
            return PathValidationResult.Fail("来源目录不能位于目标目录内部");

        var app = string.IsNullOrWhiteSpace(applicationDirectory) ? AppContext.BaseDirectory : applicationDirectory;
        string normalizedApp;
        try
        {
            normalizedApp = Normalize(app);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return PathValidationResult.Fail("无法解析程序运行目录：" + ex.Message);
        }

        var finalApp = NativeFileSystem.TryGetFinalPath(normalizedApp) ?? normalizedApp;
        if (Overlaps(archive, normalizedApp) || Overlaps(finalArchive, finalApp) || Overlaps(archive, finalApp) || Overlaps(finalArchive, normalizedApp))
            return PathValidationResult.Fail("目标目录不能与本程序运行目录重叠");

        return new PathValidationResult
        {
            IsValid = true,
            NormalizedSource = source,
            NormalizedArchive = archive,
            FinalSource = finalSource,
            FinalArchive = finalArchive
        };
    }

    public string? ValidateMoveDestination(string source, string destination, string archiveRoot, bool isDirectory)
    {
        if (!IsFullyQualified(source) || !IsFullyQualified(destination) || !IsFullyQualified(archiveRoot))
            return "源路径和目标路径都必须是绝对路径";

        string normalizedSource;
        string normalizedDestination;
        string normalizedArchive;
        try
        {
            normalizedSource = Normalize(source);
            normalizedDestination = Normalize(destination);
            normalizedArchive = Normalize(archiveRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return "目标路径无法解析：" + ex.Message;
        }

        var finalSource = NativeFileSystem.TryGetFinalPath(normalizedSource);
        var finalDestination = NativeFileSystem.TryGetFinalPath(normalizedDestination);
        var finalArchive = NativeFileSystem.TryGetFinalPath(normalizedArchive);
        if (finalSource == null || finalDestination == null || finalArchive == null)
            return "目标路径无法安全解析";

        if (Same(normalizedSource, normalizedDestination) || Same(finalSource, finalDestination))
            return "源路径与目标路径相同";

        if (!IsSameOrSubPath(finalArchive, finalDestination) || !IsSameOrSubPath(normalizedArchive, normalizedDestination))
            return "目标路径不在归档目录内";

        if (isDirectory)
        {
            if (IsSameOrSubPath(finalSource, finalDestination) || IsSameOrSubPath(normalizedSource, normalizedDestination))
                return "不能把文件夹移动到自身内部";
        }

        if (ExistingPathIsReparse(normalizedDestination) || ExistingPathIsReparse(finalDestination))
            return "目标路径是符号链接或联接点，已拒绝写入";

        return null;
    }

    public bool? IsSameVolume(string first, string second)
    {
        var left = NativeFileSystem.GetVolumeGuid(first);
        var right = NativeFileSystem.GetVolumeGuid(second);
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return null;

        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFullyQualified(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsSameOrSubPath(string parent, string child)
    {
        var normalizedParent = Normalize(parent);
        var normalizedChild = Normalize(child);
        if (Same(normalizedParent, normalizedChild))
            return true;

        var prefix = normalizedParent + Path.DirectorySeparatorChar;
        return normalizedChild.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public static bool Overlaps(string left, string right) =>
        IsSameOrSubPath(left, right) || IsSameOrSubPath(right, left);

    private static bool ExistingPathIsReparse(string path)
    {
        var current = path;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                try
                {
                    if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                        return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return true;
                }
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || Same(parent, current))
                break;
            current = parent;
        }

        return false;
    }
}
