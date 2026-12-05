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
/// 只在调用方明确选择后复制配置。不按修改时间挑选，也不改桌面或归档内容。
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
                    Summary = full + " 无法读取：" + ex.Message
                });
            }
        }

        var comparable = candidates.Where(x => x.Setting.ArchiveRootPath != null).Select(Signature).Distinct(StringComparer.Ordinal).ToList();
        var conflict = comparable.Count > 1;
        var destinationExists = File.Exists(destinationConfig);
        var message = destinationExists
            ? "新位置已经有配置，不会覆盖"
            : conflict
                ? "找到多份不一致的旧配置，需要选择一份"
                : candidates.Count == 0
                    ? "没有可迁移的旧配置"
                    : "找到可迁移的旧配置";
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
            return "目标配置已存在，未覆盖";
        if (chosen.Setting == null || string.IsNullOrWhiteSpace(chosen.Path) || !File.Exists(chosen.Path))
            return "没有选中可迁移的配置";

        Directory.CreateDirectory(backupDirectory);
        var backup = Path.Combine(backupDirectory, "settings-backup-" + DateTime.Now.ToString("yyyyMMdd_HHmmssfff") + ".json");
        File.Copy(chosen.Path, backup, overwrite: false);

        var setting = chosen.Setting.Clone();
        if (!confirmAutoClean)
            setting.EnableAutoClean = false;
        setting.ConfigVersion = Math.Max(setting.ConfigVersion, 3);
        AtomicFile.WriteAllText(destinationConfig, JsonHelper.Serialize(setting));

        var written = JsonHelper.Deserialize<AppSetting>(File.ReadAllText(destinationConfig));
        if (written == null || !string.Equals(written.ArchiveRootPath, setting.ArchiveRootPath, StringComparison.Ordinal))
            throw new IOException("迁移后校验失败，已停止");
        if (!confirmAutoClean && written.EnableAutoClean)
            throw new IOException("迁移后自动整理仍为开启，已停止");

        var copied = CopyNewLogs(sourceLogs, destinationLogs);
        return "已迁移配置，并复制 " + copied + " 个尚未存在的历史文件。自动整理保持关闭，除非另行确认。";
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

    private static string Describe(string path, AppSetting setting)
    {
        var template = string.IsNullOrWhiteSpace(setting.ArchiveRootPath)
                       && (setting.WhiteListNames?.Contains("常用资料") ?? false);
        return (template ? "发布模板" : "发现的配置")
               + " | " + path
               + " | 归档 " + (string.IsNullOrWhiteSpace(setting.ArchiveRootPath) ? "未设置" : setting.ArchiveRootPath)
               + " | 自动整理 " + (setting.EnableAutoClean ? "开启" : "关闭")
               + " | 间隔 " + setting.AutoCleanIntervalMinutes + " 分钟"
               + " | 开机启动 " + (setting.EnableAutoStart ? "开启" : "关闭")
               + " | 最近修改保护 " + setting.IgnoreRecentModifiedMinutes + " 分钟"
               + " | 白名单 " + (setting.WhiteListNames == null || setting.WhiteListNames.Count == 0 ? "空" : string.Join("、", setting.WhiteListNames));
    }

    public static string Compare(ConfigCandidate left, ConfigCandidate right)
    {
        var a = left.Setting;
        var b = right.Setting;
        var lines = new List<string>();
        if (!string.Equals(a.ArchiveRootPath ?? string.Empty, b.ArchiveRootPath ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            lines.Add("归档目录：" + Display(a.ArchiveRootPath) + " / " + Display(b.ArchiveRootPath));
        if (a.EnableAutoClean != b.EnableAutoClean)
            lines.Add("自动整理：" + State(a.EnableAutoClean) + " / " + State(b.EnableAutoClean));
        if (a.AutoCleanIntervalMinutes != b.AutoCleanIntervalMinutes)
            lines.Add("间隔：" + a.AutoCleanIntervalMinutes + " / " + b.AutoCleanIntervalMinutes);
        if (a.IgnoreRecentModifiedMinutes != b.IgnoreRecentModifiedMinutes)
            lines.Add("最近修改保护：" + a.IgnoreRecentModifiedMinutes + " / " + b.IgnoreRecentModifiedMinutes);
        var leftNames = string.Join("、", a.WhiteListNames ?? new List<string>());
        var rightNames = string.Join("、", b.WhiteListNames ?? new List<string>());
        if (!string.Equals(leftNames, rightNames, StringComparison.Ordinal))
            lines.Add("白名单：" + (leftNames.Length == 0 ? "空" : leftNames) + " / " + (rightNames.Length == 0 ? "空" : rightNames));
        return lines.Count == 0 ? "这两份配置的整理选项相同" : string.Join(Environment.NewLine, lines);
    }

    private static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? "未设置" : value;

    private static string State(bool value) => value ? "开启" : "关闭";

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = System.Security.Cryptography.SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }
}
