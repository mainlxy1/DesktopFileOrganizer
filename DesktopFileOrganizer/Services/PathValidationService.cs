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
            return PathValidationResult.Fail(L.Get("Phrase.ChooseAnArchiveFolderFirst"));
        if (string.IsNullOrWhiteSpace(sourceRoot))
            return PathValidationResult.Fail(L.Get("Phrase.TheOrganizeSourceIsInvalid"));
        if (!IsFullyQualified(archiveRoot) || !IsFullyQualified(sourceRoot))
            return PathValidationResult.Fail(L.Get("Phrase.TheSourceAndDestinationMustBoth"));

        string source;
        string archive;
        try
        {
            source = Normalize(sourceRoot);
            archive = Normalize(archiveRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return PathValidationResult.Fail(L.Format("Phrase.ThePathCouldNotBeResolved", ex.Message));
        }

        if (!Path.IsPathRooted(source) || !Path.IsPathRooted(archive))
            return PathValidationResult.Fail(L.Get("Phrase.TheSourceAndDestinationMustBoth"));

        var finalSource = NativeFileSystem.TryGetFinalPath(source);
        var finalArchive = NativeFileSystem.TryGetFinalPath(archive);
        if (string.IsNullOrWhiteSpace(finalSource) || string.IsNullOrWhiteSpace(finalArchive))
            return PathValidationResult.Fail(L.Get("Phrase.ThePathCouldNotBeResolved2"));

        if (Same(source, archive) || Same(finalSource, finalArchive))
            return PathValidationResult.Fail(L.Get("Phrase.TheDestinationFolderCannotBeThe"));

        if (IsSameOrSubPath(source, archive) || IsSameOrSubPath(finalSource, finalArchive))
            return PathValidationResult.Fail(L.Get("Phrase.TheDestinationFolderCannotBeOn"));

        if (IsSameOrSubPath(archive, source) || IsSameOrSubPath(finalArchive, finalSource))
            return PathValidationResult.Fail(L.Get("Phrase.TheSourceFolderCannotBeInside"));

        var app = string.IsNullOrWhiteSpace(applicationDirectory) ? AppContext.BaseDirectory : applicationDirectory;
        string normalizedApp;
        try
        {
            normalizedApp = Normalize(app);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return PathValidationResult.Fail(L.Format("Phrase.CouldNotResolveTheProgramFolder", ex.Message));
        }

        var finalApp = NativeFileSystem.TryGetFinalPath(normalizedApp) ?? normalizedApp;
        if (Overlaps(archive, normalizedApp) || Overlaps(finalArchive, finalApp) || Overlaps(archive, finalApp) || Overlaps(finalArchive, normalizedApp))
            return PathValidationResult.Fail(L.Get("Phrase.TheDestinationFolderCannotOverlapThis"));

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
            return L.Get("Phrase.TheSourceAndDestinationPathsMust");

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
            return L.Format("Phrase.TheDestinationPathCouldNotBe3", ex.Message);
        }

        var finalSource = NativeFileSystem.TryGetFinalPath(normalizedSource);
        var finalDestination = NativeFileSystem.TryGetFinalPath(normalizedDestination);
        var finalArchive = NativeFileSystem.TryGetFinalPath(normalizedArchive);
        if (finalSource == null || finalDestination == null || finalArchive == null)
            return L.Get("Phrase.TheDestinationPathCouldNotBe");

        if (Same(normalizedSource, normalizedDestination) || Same(finalSource, finalDestination))
            return L.Get("Phrase.TheSourcePathAndTheDestination");

        if (!IsSameOrSubPath(finalArchive, finalDestination) || !IsSameOrSubPath(normalizedArchive, normalizedDestination))
            return L.Get("Phrase.TheDestinationPathIsNotInside");

        if (isDirectory)
        {
            if (IsSameOrSubPath(finalSource, finalDestination) || IsSameOrSubPath(normalizedSource, normalizedDestination))
                return L.Get("Phrase.AFolderCannotBeMovedInto");
        }

        if (ExistingPathIsReparse(normalizedDestination) || ExistingPathIsReparse(finalDestination))
            return L.Get("Phrase.TheDestinationPathIsASymbolic");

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
