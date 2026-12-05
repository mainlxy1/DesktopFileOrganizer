namespace DesktopFileOrganizer.Helpers;

/// <summary>
/// 路径辅助。安全判断在 PathValidationService 中完成。
/// </summary>
public static class PathHelper
{
    public static string AppRoot => AppContext.BaseDirectory;

    public static string ConfigDirectory => AppRuntime.ConfigDirectory;

    public static string ConfigFilePath => Path.Combine(ConfigDirectory, "settings.json");

    public static string LogsDirectory => AppRuntime.LogsDirectory;

    public static string AssetsDirectory => Path.Combine(AppRoot, "Assets");

    public static string DesktopDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public static void EnsureDirectory(string path)
    {
        if (!Directory.Exists(path))
            Directory.CreateDirectory(path);
    }
}
