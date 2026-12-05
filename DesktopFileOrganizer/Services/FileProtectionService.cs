using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public sealed class InspectionLimits
{
    public int MaxEntries { get; init; } = 8000;

    public int MaxDepth { get; init; } = 6;

    public long ManifestByteBudget { get; init; } = 32L * 1024 * 1024;

    public int ManifestFileBudget { get; init; } = 400;

    public bool FullWalk { get; init; }

    public static InspectionLimits Quick { get; } = new();

    public static InspectionLimits Full { get; } = new()
    {
        MaxEntries = 200_000,
        MaxDepth = 64,
        ManifestByteBudget = long.MaxValue / 4,
        ManifestFileBudget = int.MaxValue,
        FullWalk = true
    };
}

/// <summary>
///  &gt;  &gt;  &gt;  &gt; 
/// </summary>
public sealed class FileProtectionService
{
    public static readonly HashSet<string> ForcedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".appref-ms", ".website", ".scf", ".pif"
    };

    public static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appx", ".msixbundle", ".appxbundle", ".application",
        ".bat", ".cmd", ".ps1", ".com", ".scr", ".vbs", ".dll", ".msp"
    };

    public static readonly HashSet<string> TempExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".crdownload", ".partial", ".download", ".part", ".opdownload", ".!ut", ".bc!"
    };

    public static readonly HashSet<string> SystemFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini", "thumbs.db", "ehthumbs.db", "ehthumbs_vista.db"
    };

    public static readonly HashSet<string> ProjectDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".vs", ".idea", ".vscode", ".codex-temp", "node_modules"
    };

    public static readonly HashSet<string> ProjectFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json", "package-lock.json", "yarn.lock", "pnpm-lock.yaml",
        "pyproject.toml", "cargo.toml", "cargo.lock", "go.mod", "go.sum",
        "pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts",
        "dockerfile", "docker-compose.yml", "docker-compose.yaml", "compose.yml", "compose.yaml",
        "cmakelists.txt", "composer.json", "gemfile", "pubspec.yaml", "mix.exs", "package.swift",
        "global.json", "nuget.config", "directory.build.props", "directory.build.targets", "makefile"
    };

    public static readonly HashSet<string> ProjectExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sln", ".slnx", ".csproj", ".vbproj", ".fsproj", ".vcxproj", ".proj"
    };

    public FileProtectionService()
    {
    }

    public ProtectionDecision Evaluate(
        string path,
        bool isDirectory,
        AppSetting setting,
        ProtectionContext? context = null,
        InspectionLimits? limits = null,
        CancellationToken cancellationToken = default,
        IProgress<int>? progress = null,
        ScanReporter? reporter = null)
    {
        context ??= new ProtectionContext();
        limits ??= InspectionLimits.Quick;
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        if (isDirectory)
            return EvaluateDirectory(path, name, setting, context, limits, cancellationToken, progress, reporter);

        return EvaluateFile(path, name, setting, context, reporter);
    }

    public DirectoryInspection InspectDirectory(
        string path,
        int ignoreRecentMinutes,
        InspectionLimits? limits = null,
        CancellationToken cancellationToken = default,
        string? archiveRoot = null,
        IProgress<int>? progress = null,
        ScanReporter? reporter = null)
    {
        limits ??= new InspectionLimits();
        var inspection = new DirectoryInspection();
        FileAttributes rootAttributes;
        try
        {
            rootAttributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            inspection.AccessDenied = true;
            inspection.TimeUnreadable = true;
            inspection.Error = ex.Message;
            return inspection;
        }

        if (rootAttributes.HasFlag(FileAttributes.ReparsePoint))
        {
            inspection.RootIsReparse = true;
            return inspection;
        }

        var rootStreams = NativeFileSystem.InspectStreams(path);
        if (rootStreams is StreamInspection.Other or StreamInspection.Unreadable)
        {
            inspection.ContainsUnsafePayload = true;
            inspection.UnsafeReason = rootStreams == StreamInspection.Unreadable
                ? L.Get("Z061fc69634")
                : L.Get("Z25ba0da8ac");
        }
        else if (rootStreams == StreamInspection.ZoneOnly)
        {
            inspection.HadZoneIdentifier = true;
        }

        DateTime rootWrite;
        try
        {
            rootWrite = Directory.GetLastWriteTimeUtc(path);
            NoteTime(inspection, rootWrite, ignoreRecentMinutes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            inspection.TimeUnreadable = true;
            inspection.Error = ex.Message;
        }

        var manifest = new List<string>();
        var manifestBytes = 0L;
        var examined = 0;
        var stack = new Stack<(string Path, int Depth, string Relative)>();
        stack.Push((path, 0, string.Empty));

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (dir, depth, relativeDir) = stack.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                inspection.AccessDenied = true;
                inspection.Error = ex.Message;
                break;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                examined++;
                progress?.Report(examined);
                if (examined > limits.MaxEntries)
                {
                    inspection.Truncated = true;
                    break;
                }

                var entryName = Path.GetFileName(entry);
                var relative = string.IsNullOrEmpty(relativeDir) ? entryName : Path.Combine(relativeDir, entryName);
                reporter?.Report(L.Get("Z8872ba182f"), relative, inspection.FileCount, inspection.DirectoryCount);
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    inspection.TimeUnreadable = true;
                    inspection.AccessDenied = true;
                    inspection.Error = ex.Message;
                    continue;
                }

                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    inspection.ContainsReparse = true;
                    continue;
                }

                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    inspection.DirectoryCount++;
                    manifest.Add("D|" + relative);
                    if (ProjectDirectoryNames.Contains(entryName))
                    {
                        inspection.ContainsProjectMarker = true;
                        inspection.ProjectMarker = entryName;
                    }

                    try
                    {
                        NoteTime(inspection, Directory.GetLastWriteTimeUtc(entry), ignoreRecentMinutes);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        inspection.TimeUnreadable = true;
                        inspection.Error = ex.Message;
                    }

                    if (depth + 1 >= limits.MaxDepth)
                    {
                        inspection.Truncated = true;
                        continue;
                    }

                    stack.Push((entry, depth + 1, relative));
                    continue;
                }

                inspection.FileCount++;
                if (IsTempName(entryName))
                    inspection.ContainsBusyOrTemp = true;
                if (IsProjectFile(entryName))
                {
                    inspection.ContainsProjectMarker = true;
                    inspection.ProjectMarker = entryName;
                }

                var extension = Path.GetExtension(entryName);
                if (ProgramExtensions.Contains(extension)
                    || entryName.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)
                    || entryName.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
                {
                    inspection.ContainsProgramFile = true;
                }

                try
                {
                    var info = new FileInfo(entry);
                    inspection.TotalBytes += info.Length;
                    NoteTime(inspection, info.LastWriteTimeUtc, ignoreRecentMinutes);
                    if (NativeFileSystem.IsExclusivelyLocked(entry))
                        inspection.ContainsBusyOrTemp = true;
                    else if (NativeFileSystem.IsEncrypted(entry) || NativeFileSystem.IsCloudPlaceholder(entry))
                    {
                        inspection.ContainsUnsafePayload = true;
                        inspection.UnsafeReason = NativeFileSystem.IsEncrypted(entry) ? L.Get("Z4d7d3cbdf7") : L.Get("Z2e4bd1f044");
                    }
                    else
                    {
                        var hardLink = NativeFileSystem.HasExtraHardLink(entry);
                        if (hardLink == null)
                        {
                            inspection.ContainsUnsafePayload = true;
                            inspection.UnsafeReason = L.Get("Z5b08164f1a");
                        }
                        else if (hardLink.Value)
                        {
                            inspection.ContainsUnsafePayload = true;
                            inspection.UnsafeReason = L.Get("Z4c1187766e");
                        }

                        var streams = NativeFileSystem.InspectStreams(entry);
                        if (streams == StreamInspection.Other || streams == StreamInspection.Unreadable)
                        {
                            inspection.ContainsUnsafePayload = true;
                            inspection.UnsafeReason = streams == StreamInspection.Unreadable
                                ? L.Get("Z0a656c56f5")
                                : L.Get("Z3a8da07971");
                        }
                        else if (streams == StreamInspection.ZoneOnly)
                        {
                            inspection.HadZoneIdentifier = true;
                        }

                        if (RiskyCopy(entry, archiveRoot) && NativeFileSystem.IsSparse(entry))
                        {
                            inspection.ContainsUnsafePayload = true;
                            inspection.UnsafeReason = L.Get("Z4fefb519ef");
                        }
                        else if (RiskyCopy(entry, archiveRoot) && NativeFileSystem.IsCompressed(entry))
                        {
                            inspection.ContainsUnsafePayload = true;
                            inspection.UnsafeReason = L.Get("Z92588da68b");
                        }
                    }

                    manifest.Add("F|" + relative + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks);
                    manifestBytes += info.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    inspection.TimeUnreadable = true;
                    inspection.AccessDenied = true;
                    inspection.Error = ex.Message;
                }
            }

            if (inspection.Truncated)
                break;
        }

        if (!limits.FullWalk && (inspection.FileCount > limits.ManifestFileBudget || inspection.TotalBytes > limits.ManifestByteBudget))
            inspection.Truncated = true;

        manifest.Sort(StringComparer.Ordinal);
        if (!inspection.Truncated && inspection.FileCount <= limits.ManifestFileBudget && inspection.TotalBytes <= limits.ManifestByteBudget)
            inspection.FingerprintHash = ContentHasher.Sha256Text(string.Join("\n", manifest));
        else
            inspection.FingerprintHash = ContentHasher.Sha256Text(inspection.FileCount + "|" + inspection.DirectoryCount + "|" + inspection.TotalBytes + "|" + (inspection.NewestWriteUtc?.Ticks ?? 0));

        return inspection;
    }

    private ProtectionDecision EvaluateFile(string path, string name, AppSetting setting, ProtectionContext context, ScanReporter? reporter)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Zad6bf3c638") + ex.Message, -1, null);
        }

        if (name.StartsWith(".dfo-write-probe-", StringComparison.OrdinalIgnoreCase))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Protect.Probe"), SafeLength(path), SafeWrite(path));

        if (attributes.HasFlag(FileAttributes.Directory))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z3765e640b1"), -1, null);

        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z669e920b61"), SafeLength(path), SafeWrite(path));

        if (IsSelfPath(path, context))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z5b212936a1"), SafeLength(path), SafeWrite(path));

        var extension = Path.GetExtension(name);
        if (ForcedExtensions.Contains(extension))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z4b2327e93e"), SafeLength(path), SafeWrite(path));

        if (SystemFileNames.Contains(name) || IsHiddenSystem(attributes))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z2eb86d8f65"), SafeLength(path), SafeWrite(path));

        if (IsTempName(name))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z07a5569fab"), SafeLength(path), SafeWrite(path));

        try
        {
            if (NativeFileSystem.IsEncrypted(path))
                return Protect(ProtectionRule.SystemOrSelf, L.Get("Z626af76a0c"), SafeLength(path), SafeWrite(path));
            if (NativeFileSystem.IsCloudPlaceholder(path))
                return Protect(ProtectionRule.SystemOrSelf, L.Get("Z8390cdf873"), SafeLength(path), SafeWrite(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Zad6bf3c638") + ex.Message, -1, null);
        }

        try
        {
            if (NativeFileSystem.IsExclusivelyLocked(path))
                return Protect(ProtectionRule.SystemOrSelf, L.Get("Ze932914bb7"), SafeLength(path), SafeWrite(path));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Zca8ae5e616") + ex.Message, -1, null);
        }

        var hardLink = NativeFileSystem.HasExtraHardLink(path);
        if (hardLink == null)
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z81a25d02f9"), SafeLength(path), SafeWrite(path));
        if (hardLink.Value)
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z1d468866b7"), SafeLength(path), SafeWrite(path));

        var streams = NativeFileSystem.InspectStreams(path);
        if (streams is StreamInspection.Other or StreamInspection.Unreadable)
            return Protect(ProtectionRule.SystemOrSelf, streams == StreamInspection.Unreadable ? L.Get("Zb7ae624947") : L.Get("Z18271fa701"), SafeLength(path), SafeWrite(path));

        if (RiskyCopy(path, setting.ArchiveRootPath) && NativeFileSystem.IsSparse(path))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Zac22b3c95d"), SafeLength(path), SafeWrite(path));
        if (RiskyCopy(path, setting.ArchiveRootPath) && NativeFileSystem.IsCompressed(path))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z93adf23072"), SafeLength(path), SafeWrite(path));

        if (IsWhiteListed(name, setting.WhiteListNames))
            return AllowMetadata(Protect(ProtectionRule.Whitelist, L.Get("Z241f12b9c3"), SafeLength(path), SafeWrite(path)), path, streams, reporter);

        if (ProgramExtensions.Contains(extension))
        {
            var decision = Protect(ProtectionRule.ProjectOrProgram, L.Get("Zd495e8cf71"), SafeLength(path), SafeWrite(path));
            decision = new ProtectionDecision
            {
                Disposition = ProtectionDisposition.Confirm,
                Rule = ProtectionRule.ProjectOrProgram,
                Reason = decision.Reason,
                SizeBytes = decision.SizeBytes,
                ModifiedAtUtc = decision.ModifiedAtUtc,
                FileCount = 1,
                HadZoneIdentifier = streams == StreamInspection.ZoneOnly
            };
            return WithFingerprint(decision, path, reporter);
        }

        DateTime? modified;
        try
        {
            modified = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z733c815c3b") + ex.Message, SafeLength(path), null);
        }

        if (IsFuture(modified.Value))
            return Protect(ProtectionRule.RecentOrBusy, L.Get("Z3e8519d7f9"), SafeLength(path), modified);

        if (setting.IgnoreRecentModifiedMinutes > 0 && IsRecent(modified.Value, setting.IgnoreRecentModifiedMinutes))
            return Protect(ProtectionRule.RecentOrBusy, L.Get("Z11fb7fb952"), SafeLength(path), modified);

        var allowed = new ProtectionDecision
        {
            Disposition = ProtectionDisposition.Allow,
            Rule = ProtectionRule.Normal,
            Reason = streams == StreamInspection.ZoneOnly ? L.Get("Ze585ec6f47") : string.Empty,
            SizeBytes = SafeLength(path),
            ModifiedAtUtc = modified,
            FileCount = 1,
            HadZoneIdentifier = streams == StreamInspection.ZoneOnly
        };
        return WithFingerprint(allowed, path, reporter);
    }

    private ProtectionDecision EvaluateDirectory(
        string path,
        string name,
        AppSetting setting,
        ProtectionContext context,
        InspectionLimits limits,
        CancellationToken cancellationToken,
        IProgress<int>? progress,
        ScanReporter? reporter)
    {
        if (name.Equals(".dfo-staging", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".dfo-write-probe-", StringComparison.OrdinalIgnoreCase))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Protect.Staging"), -1, null);

        if (IsSelfPath(path, context))
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Zf23dbdf9dc"), -1, null);

        DirectoryInspection inspection;
        try
        {
            inspection = InspectDirectory(path, setting.IgnoreRecentModifiedMinutes, limits, cancellationToken, setting.ArchiveRootPath, progress, reporter);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z668bd5b70f") + ex.Message, -1, null);
        }

        if (inspection.RootIsReparse)
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z669e920b61"), -1, null);
        if (inspection.AccessDenied || inspection.TimeUnreadable)
            return FromInspection(ProtectionDisposition.Protect, ProtectionRule.SystemOrSelf, L.Get("Z6dc8973d8d"), inspection);
        if (inspection.ContainsReparse)
            return FromInspection(ProtectionDisposition.Protect, ProtectionRule.SystemOrSelf, L.Get("Zaabc794824"), inspection);
        if (inspection.ContainsUnsafePayload)
            return FromInspection(ProtectionDisposition.Protect, ProtectionRule.SystemOrSelf, inspection.UnsafeReason + L.Get("Z7b85f4b74a"), inspection);
        if (inspection.ContainsBusyOrTemp)
            return FromInspection(ProtectionDisposition.Protect, ProtectionRule.SystemOrSelf, L.Get("Z00332d51c1"), inspection);

        if (IsWhiteListed(name, setting.WhiteListNames))
            return FromInspection(ProtectionDisposition.Protect, ProtectionRule.Whitelist, L.Get("Z241f12b9c3"), inspection);

        if (inspection.ContainsProjectMarker || ProjectDirectoryNames.Contains(name))
        {
            var marker = string.IsNullOrWhiteSpace(inspection.ProjectMarker) ? name : inspection.ProjectMarker;
            return FromInspection(ProtectionDisposition.Protect, ProtectionRule.ProjectOrProgram, L.Get("Z2cd3c4f1f0") + marker + L.Get("Z2336a55804"), inspection);
        }

        if (inspection.Truncated && !limits.FullWalk)
            return FromInspection(ProtectionDisposition.ScanRequired, ProtectionRule.Normal, L.Get("Z3545975262"), inspection);
        if (inspection.Truncated)
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Z367a9778ac"), inspection.TotalBytes, inspection.NewestWriteUtc);

        if (inspection.ContainsProgramFile)
            return FromInspection(ProtectionDisposition.Confirm, ProtectionRule.ProjectOrProgram, L.Get("Zf714e56810"), inspection);

        if (inspection.FutureTimestamp)
            return FromInspection(ProtectionDisposition.Protect, ProtectionRule.RecentOrBusy, L.Get("Zeabdac2e95"), inspection);
        if (inspection.ContainsRecent)
            return FromInspection(ProtectionDisposition.Protect, ProtectionRule.RecentOrBusy, L.Get("Z6a1559988b"), inspection);

        return FromInspection(ProtectionDisposition.Allow, ProtectionRule.Normal, inspection.HadZoneIdentifier ? L.Get("Ze585ec6f47") : string.Empty, inspection);
    }

    private static ProtectionDecision FromInspection(ProtectionDisposition disposition, ProtectionRule rule, string reason, DirectoryInspection inspection)
    {
        return new ProtectionDecision
        {
            Disposition = disposition,
            Rule = rule,
            Reason = reason,
            SizeBytes = inspection.TotalBytes,
            ModifiedAtUtc = inspection.NewestWriteUtc,
            FileCount = inspection.FileCount,
            FingerprintHash = inspection.FingerprintHash,
            FingerprintLength = -1,
            FingerprintTicks = inspection.NewestWriteUtc?.Ticks ?? 0,
            FingerprintEntries = inspection.FileCount,
            FingerprintTotalBytes = inspection.TotalBytes,
            HadZoneIdentifier = inspection.HadZoneIdentifier,
            TimeUnreadable = inspection.TimeUnreadable
        };
    }

    private static ProtectionDecision Protect(ProtectionRule rule, string reason, long size, DateTime? modified)
    {
        return new ProtectionDecision
        {
            Disposition = ProtectionDisposition.Protect,
            Rule = rule,
            Reason = reason,
            SizeBytes = size,
            ModifiedAtUtc = modified,
            FileCount = 1
        };
    }

    private static ProtectionDecision AllowMetadata(ProtectionDecision decision, string path, StreamInspection streams, ScanReporter? reporter)
    {
        return WithFingerprint(new ProtectionDecision
        {
            Disposition = decision.Disposition,
            Rule = decision.Rule,
            Reason = decision.Reason,
            SizeBytes = decision.SizeBytes,
            ModifiedAtUtc = decision.ModifiedAtUtc,
            FileCount = 1,
            HadZoneIdentifier = streams == StreamInspection.ZoneOnly
        }, path, reporter);
    }

    private static ProtectionDecision WithFingerprint(ProtectionDecision decision, string path, ScanReporter? reporter)
    {
        try
        {
            reporter?.Report(L.Get("Z75a470040c"), Path.GetFileName(path), 1, 0);
            var info = new FileInfo(path);
            return new ProtectionDecision
            {
                Disposition = decision.Disposition,
                Rule = decision.Rule,
                Reason = decision.Reason,
                SizeBytes = info.Length,
                ModifiedAtUtc = info.LastWriteTimeUtc,
                FileCount = 1,
                FingerprintHash = ContentHasher.Sha256File(path),
                FingerprintLength = info.Length,
                FingerprintTicks = info.LastWriteTimeUtc.Ticks,
                FingerprintEntries = 1,
                FingerprintTotalBytes = info.Length,
                HadZoneIdentifier = decision.HadZoneIdentifier
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Protect(ProtectionRule.SystemOrSelf, L.Get("Zd72f88b9e7") + ex.Message, decision.SizeBytes, decision.ModifiedAtUtc);
        }
    }

    private static void NoteTime(DirectoryInspection inspection, DateTime utc, int ignoreMinutes)
    {
        if (IsFuture(utc))
            inspection.FutureTimestamp = true;
        if (inspection.NewestWriteUtc == null || utc > inspection.NewestWriteUtc)
            inspection.NewestWriteUtc = utc;
        if (ignoreMinutes > 0 && IsRecent(utc, ignoreMinutes))
            inspection.ContainsRecent = true;
    }

    private static bool IsFuture(DateTime utc) => utc > DateTime.UtcNow.AddMinutes(2);

    private static bool IsRecent(DateTime utc, int minutes) =>
        (DateTime.UtcNow - utc).TotalMinutes >= 0 && (DateTime.UtcNow - utc).TotalMinutes < minutes;

    private static bool IsHiddenSystem(FileAttributes attributes) =>
        attributes.HasFlag(FileAttributes.Hidden) && attributes.HasFlag(FileAttributes.System);

    public static bool IsTempName(string name)
    {
        if (name.StartsWith("~$", StringComparison.OrdinalIgnoreCase))
            return true;
        return TempExtensions.Contains(Path.GetExtension(name));
    }

    public static bool IsProjectFile(string name)
    {
        if (ProjectFileNames.Contains(name))
            return true;
        return ProjectExtensions.Contains(Path.GetExtension(name));
    }

    private bool IsSelfPath(string path, ProtectionContext context)
    {
        try
        {
            var full = PathValidationService.Normalize(path);
            var final = NativeFileSystem.TryGetFinalPath(full) ?? full;
            var candidates = new[] { context.ApplicationDirectory, context.ExecutablePath, AppContext.BaseDirectory, Environment.ProcessPath };
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                    continue;
                string normalized;
                try
                {
                    var candidatePath = Directory.Exists(candidate) || string.IsNullOrEmpty(Path.GetExtension(candidate))
                        ? candidate
                        : Path.GetDirectoryName(candidate);
                    if (string.IsNullOrWhiteSpace(candidatePath))
                        continue;
                    normalized = PathValidationService.Normalize(candidatePath);
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
                {
                    continue;
                }

                if (IsDriveRoot(normalized))
                    continue;

                var finalCandidate = NativeFileSystem.TryGetFinalPath(normalized) ?? normalized;
                if (PathValidationService.Overlaps(full, normalized)
                    || PathValidationService.Overlaps(final, finalCandidate)
                    || PathValidationService.Overlaps(full, finalCandidate)
                    || PathValidationService.Overlaps(final, normalized))
                    return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return true;
        }

        return false;
    }

    private static bool IsDriveRoot(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrWhiteSpace(root))
            return false;
        return string.Equals(PathValidationService.Normalize(root), PathValidationService.Normalize(path), StringComparison.OrdinalIgnoreCase);
    }

    private static bool RiskyCopy(string path, string? archiveRoot)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot))
            return true;
        return new PathValidationService().IsSameVolume(path, archiveRoot) != true;
    }

    private static bool IsWhiteListed(string name, IEnumerable<string>? names)
    {
        if (names == null)
            return false;

        foreach (var item in names)
        {
            if (!string.IsNullOrWhiteSpace(item) && string.Equals(item.Trim(), name, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return -1;
        }
    }

    private static DateTime? SafeWrite(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
