namespace DesktopFileOrganizer.Models;

public class AppSetting
{
    public const int CurrentConfigVersion = 4;

    public int ConfigVersion { get; set; } = CurrentConfigVersion;

    public string UiLanguage { get; set; } = string.Empty;

    /// <summary></summary>
    public string ArchiveRootPath { get; set; } = string.Empty;

    public bool EnableAutoClean { get; set; }

    public int AutoCleanIntervalMinutes { get; set; } = 120;

    public bool EnableAutoStart { get; set; }

    /// <summary> 0 “”</summary>
    public int IgnoreRecentModifiedMinutes { get; set; } = 30;

    /// <summary></summary>
    public bool EnableAutoCleanFolders { get; set; }

    public List<string> WhiteListNames { get; set; } = new();

    public bool MinimizeToTray { get; set; }

    public bool CloseToTray { get; set; }

    public bool StartMinimized { get; set; }

    public bool TrayHintShown { get; set; }

    /// <summary>0  120 </summary>
    public int PreviewGraceSeconds { get; set; } = 120;

    public AppSetting Clone()
    {
        return new AppSetting
        {
            ConfigVersion = ConfigVersion,
            UiLanguage = UiLanguage,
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
