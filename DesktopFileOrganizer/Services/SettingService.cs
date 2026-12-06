using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public sealed class SettingService
{
    private readonly string _path;

    public SettingService(string? configFilePath = null)
    {
        _path = string.IsNullOrWhiteSpace(configFilePath) ? PathHelper.ConfigFilePath : configFilePath;
    }

    public string ConfigFilePath => _path;

    public SettingLoadResult Load()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        if (!File.Exists(_path))
        {
            var created = CreateDefault();
            Save(created);
            return new SettingLoadResult { Setting = created, CreatedDefaultFile = true };
        }

        try
        {
            var json = File.ReadAllText(_path);
            var setting = JsonHelper.Deserialize<AppSetting>(json);
            if (setting == null)
                throw new System.Text.Json.JsonException(L.Get("Phrase.TheSettingsFileIsEmpty"));

            Normalize(setting);
            return new SettingLoadResult { Setting = setting.Clone(), LoadedFromFile = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new SettingLoadResult
            {
                Setting = CreateDefault(),
                IsCorrupt = true,
                Error = ex.Message
            };
        }
    }

    public void Save(AppSetting setting)
    {
        if (setting == null)
            throw new ArgumentNullException(nameof(setting));

        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        if (File.Exists(_path) && !CanParse(_path))
        {
            var preserve = _path + ".corrupt." + DateTime.Now.ToString("yyyyMMdd_HHmmssfff") + ".json";
            File.Copy(_path, preserve, overwrite: false);
        }

        var copy = setting.Clone();
        Normalize(copy);
        copy.ConfigVersion = Math.Max(copy.ConfigVersion, AppSetting.CurrentConfigVersion);
        AtomicFile.WriteAllText(_path, JsonHelper.Serialize(copy));
    }

    public static AppSetting CreateDefault()
    {
        return new AppSetting
        {
            ConfigVersion = AppSetting.CurrentConfigVersion,
            ArchiveRootPath = string.Empty,
            EnableAutoClean = false,
            AutoCleanIntervalMinutes = 120,
            EnableAutoStart = false,
            IgnoreRecentModifiedMinutes = 30,
            EnableAutoCleanFolders = false,
            WhiteListNames = L.DefaultWhitelist().ToList()
        };
    }

    public static List<string> NormalizeNames(IEnumerable<string?>? names)
    {
        var result = new List<string>();
        if (names == null)
            return result;

        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var trimmed = name.Trim();
            if (result.Any(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase)))
                continue;
            result.Add(trimmed);
        }

        return result;
    }

    private static void Normalize(AppSetting setting)
    {
        setting.ArchiveRootPath = setting.ArchiveRootPath?.Trim() ?? string.Empty;
        setting.WhiteListNames = NormalizeNames(setting.WhiteListNames);
        setting.AutoCleanIntervalMinutes = Math.Clamp(setting.AutoCleanIntervalMinutes, 1, 1440);
        setting.IgnoreRecentModifiedMinutes = Math.Clamp(setting.IgnoreRecentModifiedMinutes, 0, 1440);
    }

    private static bool CanParse(string path)
    {
        try
        {
            var json = File.ReadAllText(path);
            return JsonHelper.Deserialize<AppSetting>(json) != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
