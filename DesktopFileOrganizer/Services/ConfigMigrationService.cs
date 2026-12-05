using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public sealed class ConfigCandidate
{
    public string Path { get; init; } = string.Empty;

    public AppSetting Setting { get; init; } = new();

    public string Summary { get; init; } = string.Empty;
}

public sealed class MigrationPlan
{
    public bool DestinationExists { get; init; }

    public bool Conflict { get; init; }

    public string Message { get; init; } = string.Empty;

    public List<ConfigCandidate> Candidates { get; init; } = new();
}

/// <summary>
/// 
/// </summary>
public static class ConfigMigrationService
{
    public static MigrationPlan Inspect(string destinationConfig, IEnumerable<string> legacyConfigFiles)
    {
        var candidates = new List<ConfigCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in legacyConfigFiles)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
                continue;
            var full = Path.GetFullPath(file);
            if (!seen.Add(full))
                continue;
            if (string.Equals(full, Path.GetFullPath(destinationConfig), StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var setting = JsonHelper.Deserialize<AppSetting>(File.ReadAllText(full));
                if (setting == null)
                    continue;
                candidates.Add(new ConfigCandidate
                {
                    Path = full,
                    Setting = setting,
                    Summary = Describe(full, setting)
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                candidates.Add(new ConfigCandidate
                {
                    Path = full,
                    Summary = full + L.Get("Z3c86bd8773") + ex.Message
                });
            }
        }

        var comparable = candidates.Where(x => x.Setting.ArchiveRootPath != null).Select(Signature).Distinct(StringComparer.Ordinal).ToList();
        var conflict = comparable.Count > 1;
        var destinationExists = File.Exists(destinationConfig);
        var message = destinationExists
            ? L.Get("Z325aefce82")
            : conflict
                ? L.Get("Z913a78e80c")
                : candidates.Count == 0
                    ? L.Get("Z1d6fe4b8df")
                    : L.Get("Zf8979b4fc6");
        return new MigrationPlan
        {
            DestinationExists = destinationExists,
            Conflict = conflict,
            Message = message,
            Candidates = candidates
        };
    }

    public static IEnumerable<string> DiscoverNearExecutable(string baseDirectory)
    {
        var results = new List<string>();
        var direct = Path.Combine(baseDirectory, "Config", "settings.json");
        if (File.Exists(direct))
            results.Add(direct);

        var current = new DirectoryInfo(baseDirectory);
        for (var i = 0; i < 6 && current != null; i++)
        {
            var project = Path.Combine(current.FullName, "DesktopFileOrganizer.csproj");
            if (File.Exists(project))
            {
                var debug = Path.Combine(current.FullName, "bin", "Debug", "net8.0-windows", "Config", "settings.json");
                var release = Path.Combine(current.FullName, "bin", "Release", "net8.0-windows", "Config", "settings.json");
                if (File.Exists(debug))
                    results.Add(debug);
                if (File.Exists(release))
                    results.Add(release);
                break;
            }

            current = current.Parent;
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public static string Apply(string destinationConfig, ConfigCandidate chosen, string backupDirectory, string? sourceLogs, string destinationLogs, bool confirmAutoClean)
    {
        if (File.Exists(destinationConfig))
            return L.Get("Z45f32497cc");
        if (chosen.Setting == null || string.IsNullOrWhiteSpace(chosen.Path) || !File.Exists(chosen.Path))
            return L.Get("Z144ba3f372");

        Directory.CreateDirectory(backupDirectory);
        var backup = Path.Combine(backupDirectory, "settings-backup-" + DateTime.Now.ToString("yyyyMMdd_HHmmssfff") + ".json");
        File.Copy(chosen.Path, backup, overwrite: false);

        var setting = chosen.Setting.Clone();
        if (!confirmAutoClean)
            setting.EnableAutoClean = false;
        setting.ConfigVersion = Math.Max(setting.ConfigVersion, AppSetting.CurrentConfigVersion);
        AtomicFile.WriteAllText(destinationConfig, JsonHelper.Serialize(setting));

        var written = JsonHelper.Deserialize<AppSetting>(File.ReadAllText(destinationConfig));
        if (written == null || !string.Equals(written.ArchiveRootPath, setting.ArchiveRootPath, StringComparison.Ordinal))
            throw new IOException(L.Get("Z82e8679b6e"));
        if (!confirmAutoClean && written.EnableAutoClean)
            throw new IOException(L.Get("Z985edd021b"));

        var copied = CopyNewLogs(sourceLogs, destinationLogs);
        return L.Get("Zf46fd16d0a") + copied + L.Get("Z47a4f75bd2");
    }

    public static int CopyNewLogs(string? sourceLogs, string destinationLogs)
    {
        if (string.IsNullOrWhiteSpace(sourceLogs) || !Directory.Exists(sourceLogs))
            return 0;
        if (string.Equals(Path.GetFullPath(sourceLogs), Path.GetFullPath(destinationLogs), StringComparison.OrdinalIgnoreCase))
            return 0;

        Directory.CreateDirectory(destinationLogs);
        var existing = Directory.Exists(destinationLogs)
            ? Directory.GetFiles(destinationLogs, "*.json", SearchOption.AllDirectories).Select(Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var copied = 0;
        foreach (var file in Directory.GetFiles(sourceLogs, "*.json", SearchOption.TopDirectoryOnly))
        {
            var hash = Sha256(file);
            if (!existing.Add(hash))
                continue;
            var target = Path.Combine(destinationLogs, Path.GetFileName(file));
            if (File.Exists(target))
                target = Path.Combine(destinationLogs, Path.GetFileNameWithoutExtension(file) + "_imported.json");
            if (File.Exists(target))
                continue;
            File.Copy(file, target, overwrite: false);
            copied++;
        }

        return copied;
    }

    public static string Signature(ConfigCandidate candidate)
    {
        var setting = candidate.Setting;
        var names = string.Join("|", setting.WhiteListNames ?? new List<string>());
        return setting.ArchiveRootPath + "\n" + setting.EnableAutoClean + "\n" + setting.AutoCleanIntervalMinutes + "\n"
               + setting.EnableAutoStart + "\n" + setting.IgnoreRecentModifiedMinutes + "\n" + setting.EnableAutoCleanFolders + "\n" + names;
    }

    public static bool IsTemplateWhitelist(IEnumerable<string>? names)
    {
        var list = (names ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
        if (list.Count == 0)
            return false;
        if (list.Any(LegacyHistoryTokens.IsDefaultWhitelistName))
            return true;
        var localized = L.DefaultWhitelist();
        return list.Count == localized.Count
               && list.All(name => localized.Any(item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase)));
    }

    private static string Describe(string path, AppSetting setting)
    {
        var template = string.IsNullOrWhiteSpace(setting.ArchiveRootPath) && IsTemplateWhitelist(setting.WhiteListNames);
        return (template ? L.Get("Z3ed4b3b5be") : L.Get("Z9791527a92"))
               + " | " + path
               + L.Get("Z5ec6c309b0") + (string.IsNullOrWhiteSpace(setting.ArchiveRootPath) ? L.Get("Z55a04b58cd") : setting.ArchiveRootPath)
               + L.Get("Z798802a6b4") + (setting.EnableAutoClean ? L.Get("Z256783b7d4") : L.Get("Z6c14bd7f6f"))
               + L.Get("Z753cf75d0d") + setting.AutoCleanIntervalMinutes + L.Get("Z5b0acd185d")
               + L.Get("Zcff4bd77d3") + (setting.EnableAutoStart ? L.Get("Z256783b7d4") : L.Get("Z6c14bd7f6f"))
               + L.Get("Z5156684c2b") + setting.IgnoreRecentModifiedMinutes + L.Get("Z5b0acd185d")
               + L.Get("Z60dfc1476e") + (setting.WhiteListNames == null || setting.WhiteListNames.Count == 0 ? L.Get("Z82ca4a6ba6") : string.Join(L.Get("Z611e057fbc"), setting.WhiteListNames));
    }

    public static string Compare(ConfigCandidate left, ConfigCandidate right)
    {
        var a = left.Setting;
        var b = right.Setting;
        var lines = new List<string>();
        if (!string.Equals(a.ArchiveRootPath ?? string.Empty, b.ArchiveRootPath ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            lines.Add(L.Get("Z3ab496bafa") + Display(a.ArchiveRootPath) + " / " + Display(b.ArchiveRootPath));
        if (a.EnableAutoClean != b.EnableAutoClean)
            lines.Add(L.Get("Z6ab839e08d") + State(a.EnableAutoClean) + " / " + State(b.EnableAutoClean));
        if (a.AutoCleanIntervalMinutes != b.AutoCleanIntervalMinutes)
            lines.Add(L.Get("Z2e0cc45adb") + a.AutoCleanIntervalMinutes + " / " + b.AutoCleanIntervalMinutes);
        if (a.IgnoreRecentModifiedMinutes != b.IgnoreRecentModifiedMinutes)
            lines.Add(L.Get("Z254e2325c3") + a.IgnoreRecentModifiedMinutes + " / " + b.IgnoreRecentModifiedMinutes);
        var leftNames = string.Join(L.Get("Z611e057fbc"), a.WhiteListNames ?? new List<string>());
        var rightNames = string.Join(L.Get("Z611e057fbc"), b.WhiteListNames ?? new List<string>());
        if (!string.Equals(leftNames, rightNames, StringComparison.Ordinal))
            lines.Add(L.Get("Z733412fb96") + (leftNames.Length == 0 ? L.Get("Z82ca4a6ba6") : leftNames) + " / " + (rightNames.Length == 0 ? L.Get("Z82ca4a6ba6") : rightNames));
        return lines.Count == 0 ? L.Get("Zabbc6b3aab") : string.Join(Environment.NewLine, lines);
    }

    private static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? L.Get("Z55a04b58cd") : value;

    private static string State(bool value) => value ? L.Get("Z256783b7d4") : L.Get("Z6c14bd7f6f");

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = System.Security.Cryptography.SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }
}
