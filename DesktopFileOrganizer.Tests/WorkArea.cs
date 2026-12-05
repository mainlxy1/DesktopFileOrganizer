using System.Diagnostics;

namespace DesktopFileOrganizer.Tests;

public sealed class WorkArea : IDisposable
{
    private readonly List<string> _roots = new();

    public string Source { get; }

    public string Archive { get; private set; }

    public string Logs { get; }

    public string SourceVolume { get; private set; } = string.Empty;

    public string TargetVolume { get; private set; } = string.Empty;

    public bool CrossVolume { get; private set; }

    public DesktopCleanService Service { get; }

    public CleanHistoryService History { get; }

    public AppSetting Setting { get; }

    public ProtectionContext Context { get; }

    private WorkArea(string source, string archive, string logs, AppSetting setting, ProtectionContext context, CleanHistoryService history, DesktopCleanService service)
    {
        Source = source;
        Archive = archive;
        Logs = logs;
        Setting = setting;
        Context = context;
        History = history;
        Service = service;
        _roots.Add(Path.GetDirectoryName(source)!);
    }

    public static WorkArea Create(int recentMinutes = 0)
    {
        var root = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "desktop");
        var archive = Path.Combine(root, "archive");
        var logs = Path.Combine(root, "logs");
        var app = Path.Combine(root, "not-the-app");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(logs);
        Directory.CreateDirectory(app);
        var context = new ProtectionContext
        {
            ApplicationDirectory = app,
            ExecutablePath = Path.Combine(app, "none.exe")
        };
        var history = new CleanHistoryService(logs);
        var service = new DesktopCleanService(history: history, context: context);
        var setting = new AppSetting
        {
            ConfigVersion = 2,
            ArchiveRootPath = archive,
            EnableAutoClean = false,
            EnableAutoCleanFolders = false,
            EnableAutoStart = false,
            AutoCleanIntervalMinutes = 120,
            IgnoreRecentModifiedMinutes = recentMinutes,
            WhiteListNames = new List<string>()
        };
        var area = new WorkArea(source, archive, logs, setting, context, history, service);
        area.SourceVolume = NativeFileSystem.GetVolumeGuid(source) ?? string.Empty;
        area.TargetVolume = area.SourceVolume;
        return area;
    }

    public static WorkArea? TryCreateCrossVolume(int recentMinutes = 0)
    {
        var area = Create(recentMinutes);
        if (string.IsNullOrWhiteSpace(area.SourceVolume))
        {
            area.Dispose();
            return null;
        }

        foreach (var drive in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
        {
            string volume;
            try
            {
                volume = NativeFileSystem.GetVolumeGuid(drive.RootDirectory.FullName) ?? string.Empty;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(volume) || string.Equals(volume, area.SourceVolume, StringComparison.OrdinalIgnoreCase))
                continue;

            var parent = Path.Combine(drive.RootDirectory.FullName, "_dfo_tests", Guid.NewGuid().ToString("N"));
            try
            {
                Guard(parent);
                Directory.CreateDirectory(parent);
                var probe = Path.Combine(parent, ".dfo-write-probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                continue;
            }

            area.Archive = Path.Combine(parent, "archive");
            area.Setting.ArchiveRootPath = area.Archive;
            area.TargetVolume = volume;
            area.CrossVolume = true;
            area._roots.Add(parent);
            return area;
        }

        area.Dispose();
        return null;
    }

    public PreviewResult Preview(CleanMode mode = CleanMode.Manual)
    {
        return Service.Preview(Setting, Source, mode);
    }

    public ExecuteResult Execute(PreviewResult preview, SafeMoveHooks? hooks = null, CancellationToken cancellationToken = default, CleanMode mode = CleanMode.Manual)
    {
        return Service.Execute(new ExecuteRequest
        {
            Items = preview.Items.Select(x => x.Clone()).ToList(),
            Setting = Setting.Clone(),
            SourceRoot = Source,
            PreviewSignature = preview.Signature,
            PreviewValid = true,
            Mode = mode
        }, null, cancellationToken, hooks);
    }

    public static string WriteFile(string directory, string name, string content)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    public static void Guard(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Contains("桌面归档", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("拒绝操作系统正式归档目录：" + full);

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (PathValidationService.IsSameOrSubPath(desktop, full))
            throw new InvalidOperationException("拒绝操作系统桌面：" + full);
    }

    public static bool Link(string arguments, out string output)
    {
        var start = new ProcessStartInfo("cmd.exe", "/c " + arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start);
        if (process == null)
        {
            output = "无法启动 cmd";
            return false;
        }

        output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        if (!process.WaitForExit(15000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                output += ex.Message;
            }

            return false;
        }

        return process.ExitCode == 0;
    }

    public void Dispose()
    {
        foreach (var root in _roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                Guard(root);
                if (Directory.Exists(root))
                    SafeMoveService.SafeDelete(root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Console.WriteLine("清理测试目录失败：" + root + " " + ex.Message);
            }
        }
    }
}
