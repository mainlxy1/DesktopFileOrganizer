using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

/// <summary>
/// 把扫描进度交给界面。限频只跳过短时间内重复的目录内部更新，不伪造百分比。
/// </summary>
public sealed class ScanReporter
{
    private readonly IProgress<ScanProgressInfo> _progress;
    private long _lastTick;
    private int _lastFiles;

    public ScanReporter(IProgress<ScanProgressInfo> progress)
    {
        _progress = progress;
    }

    public string Phase { get; set; } = "正在扫描桌面";

    public string ScopeName { get; set; } = string.Empty;

    public int Completed { get; set; }

    public int Total { get; set; }

    public bool TotalKnown { get; set; }

    public void Report(string stage, string currentPath, int fileCount, int directoryCount, bool force = false)
    {
        var now = Environment.TickCount64;
        var jump = Math.Abs(fileCount - _lastFiles) >= 32;
        if (!force && !jump && now - _lastTick < 100)
            return;
        _lastTick = now;
        _lastFiles = fileCount;
        _progress.Report(new ScanProgressInfo
        {
            Phase = Phase,
            Stage = stage,
            ScopeName = ScopeName,
            CurrentPath = currentPath,
            Completed = Completed,
            Total = Total,
            TotalKnown = TotalKnown,
            FileCount = fileCount,
            DirectoryCount = directoryCount
        });
    }
}
