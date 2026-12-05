namespace DesktopFileOrganizer.Models;

/// <summary>
/// 应用程序配置。缺少的新字段按默认值兼容旧版 settings.json。
/// </summary>
public class AppSetting
{
    public int ConfigVersion { get; set; } = 3;

    /// <summary>目标归档根目录，不是桌面来源。</summary>
    public string ArchiveRootPath { get; set; } = string.Empty;

    public bool EnableAutoClean { get; set; }

    public int AutoCleanIntervalMinutes { get; set; } = 120;

    public bool EnableAutoStart { get; set; }

    /// <summary>为 0 时只关闭“最近修改”时间规则，不关闭其他保护。</summary>
    public int IgnoreRecentModifiedMinutes { get; set; } = 30;

    /// <summary>普通文件夹是否参与自动整理。默认关闭。</summary>
    public bool EnableAutoCleanFolders { get; set; }

    public List<string> WhiteListNames { get; set; } = new();

    public bool MinimizeToTray { get; set; }

    public bool CloseToTray { get; set; }

    public bool StartMinimized { get; set; }

    public bool TrayHintShown { get; set; }

    /// <summary>查看预览后，超过该秒数没有操作才允许自动整理。0 表示使用 120 秒。</summary>
    public int PreviewGraceSeconds { get; set; } = 120;

    public AppSetting Clone()
    {
        return new AppSetting
        {
            ConfigVersion = ConfigVersion,
            ArchiveRootPath = ArchiveRootPath,
            EnableAutoClean = EnableAutoClean,
            AutoCleanIntervalMinutes = AutoCleanIntervalMinutes,
            EnableAutoStart = EnableAutoStart,
            IgnoreRecentModifiedMinutes = IgnoreRecentModifiedMinutes,
            EnableAutoCleanFolders = EnableAutoCleanFolders,
            WhiteListNames = WhiteListNames?.Select(x => x).ToList() ?? new List<string>(),
            MinimizeToTray = MinimizeToTray,
            CloseToTray = CloseToTray,
            StartMinimized = StartMinimized,
            TrayHintShown = TrayHintShown,
            PreviewGraceSeconds = PreviewGraceSeconds
        };
    }
}
