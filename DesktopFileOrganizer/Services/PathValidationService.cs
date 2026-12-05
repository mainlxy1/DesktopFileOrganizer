using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

/// <summary>
/// 
/// </summary>
public sealed class PathValidationService
{
    public PathValidationResult ValidateArchiveRoot(string? archiveRoot, string? sourceRoot, string? applicationDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot))
            return PathValidationResult.Fail(L.Get("Z02008bfec6"));
        if (string.IsNullOrWhiteSpace(sourceRoot))
            return PathValidationResult.Fail(L.Get("Zc9e3e4050e"));
        if (!IsFullyQualified(archiveRoot) || !IsFullyQualified(sourceRoot))
            return PathValidationResult.Fail(L.Get("Z40d3928510"));

        string source;
        string archive;
        try
        {
            source = Normalize(sourceRoot);
            archive = Normalize(archiveRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return PathValidationResult.Fail(L.Get("Z9a311d7109") + ex.Message);
        }

        if (!Path.IsPathRooted(source) || !Path.IsPathRooted(archive))
            return PathValidationResult.Fail(L.Get("Z40d3928510"));

        var finalSource = NativeFileSystem.TryGetFinalPath(source);
        var finalArchive = NativeFileSystem.TryGetFinalPath(archive);
        if (string.IsNullOrWhiteSpace(finalSource) || string.IsNullOrWhiteSpace(finalArchive))
            return PathValidationResult.Fail(L.Get("Z0d1eea0a72"));

        if (Same(source, archive) || Same(finalSource, finalArchive))
            return PathValidationResult.Fail(L.Get("Z085e951b65"));

        if (IsSameOrSubPath(source, archive) || IsSameOrSubPath(finalSource, finalArchive))
            return PathValidationResult.Fail(L.Get("Z210fbae00a"));

        if (IsSameOrSubPath(archive, source) || IsSameOrSubPath(finalArchive, finalSource))
            return PathValidationResult.Fail(L.Get("Z657319af8a"));

        var app = string.IsNullOrWhiteSpace(applicationDirectory) ? AppContext.BaseDirectory : applicationDirectory;
        string normalizedApp;
        try
        {
            normalizedApp = Normalize(app);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return PathValidationResult.Fail(L.Get("Z0445089aa7") + ex.Message);
        }

        var finalApp = NativeFileSystem.TryGetFinalPath(normalizedApp) ?? normalizedApp;
        if (Overlaps(archive, normalizedApp) || Overlaps(finalArchive, finalApp) || Overlaps(archive, finalApp) || Overlaps(finalArchive, normalizedApp))
            return PathValidationResult.Fail(L.Get("Z40143d815d"));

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
            return L.Get("Zd81726a5af");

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
            return L.Get("Za0c691c1d5") + ex.Message;
        }

        var finalSource = NativeFileSystem.TryGetFinalPath(normalizedSource);
        var finalDestination = NativeFileSystem.TryGetFinalPath(normalizedDestination);
        var finalArchive = NativeFileSystem.TryGetFinalPath(normalizedArchive);
        if (finalSource == null || finalDestination == null || finalArchive == null)
            return L.Get("Z9d70ad9825");

        if (Same(normalizedSource, normalizedDestination) || Same(finalSource, finalDestination))
            return L.Get("Z80f1e456e0");

        if (!IsSameOrSubPath(finalArchive, finalDestination) || !IsSameOrSubPath(normalizedArchive, normalizedDestination))
            return L.Get("Z5afffa29da");

        if (isDirectory)
        {
            if (IsSameOrSubPath(finalSource, finalDestination) || IsSameOrSubPath(normalizedSource, normalizedDestination))
                return L.Get("Zdc1b6d27b6");
        }

        if (ExistingPathIsReparse(normalizedDestination) || ExistingPathIsReparse(finalDestination))
            return L.Get("Z674f2c2a40");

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
