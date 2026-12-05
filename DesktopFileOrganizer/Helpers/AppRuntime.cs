using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Helpers;

/// <summary>
///  LocalAppData
/// </summary>
public static class AppRuntime
{
    public static string DataRoot { get; private set; } = string.Empty;

    public static string ConfigDirectory { get; private set; } = Path.Combine(AppContext.BaseDirectory, "Config");

    public static string LogsDirectory { get; private set; } = Path.Combine(AppContext.BaseDirectory, "Logs");

    public static string StateDirectory { get; private set; } = Path.Combine(AppContext.BaseDirectory, "State");

    public static string HistoryDirectory { get; private set; } = Path.Combine(AppContext.BaseDirectory, "History");

    public static string RecoveryDirectory { get; private set; } = Path.Combine(AppContext.BaseDirectory, "Recovery");

    public static string BackupDirectory { get; private set; } = Path.Combine(AppContext.BaseDirectory, "Backups");

    public static bool Automation { get; private set; }

    public static bool Isolated { get; private set; }

    public static string? DescribeIsolation(string? source, string? archive)
    {
        if (!Automation)
            return null;
        if (!string.IsNullOrWhiteSpace(DataRoot))
        {
            var rootError = IsolationGuard.DescribeOverlap(DataRoot);
            if (rootError != null)
                return rootError;
        }

        return IsolationGuard.DescribeRuntimePaths(true, source, archive, new[]
        {
            ConfigDirectory,
            LogsDirectory,
            StateDirectory,
            HistoryDirectory,
            RecoveryDirectory,
            BackupDirectory
        });
    }

    public static IDisposable OverrideForTest(string dataDirectory)
    {
        var previous = (Automation, Isolated, DataRoot, ConfigDirectory, LogsDirectory, StateDirectory, HistoryDirectory, RecoveryDirectory, BackupDirectory);
        Configure(new AppLaunchOptions
        {
            Automation = true,
            DataDirectory = dataDirectory,
            SourceRoot = Path.Combine(dataDirectory, "desktop")
        });
        return new Restore(() =>
        {
            Automation = previous.Automation;
            Isolated = previous.Isolated;
            DataRoot = previous.DataRoot;
            ConfigDirectory = previous.ConfigDirectory;
            LogsDirectory = previous.LogsDirectory;
            StateDirectory = previous.StateDirectory;
            HistoryDirectory = previous.HistoryDirectory;
            RecoveryDirectory = previous.RecoveryDirectory;
            BackupDirectory = previous.BackupDirectory;
        });
    }

    private sealed class Restore : IDisposable
    {
        private readonly Action _undo;
        public Restore(Action undo) => _undo = undo;
        public void Dispose() => _undo();
    }

    public static void Configure(AppLaunchOptions options)
    {
        if (!string.IsNullOrEmpty(options.IsolationError))
            throw new InvalidOperationException(options.IsolationError);

        Automation = options.Automation;
        if (options.Automation && string.IsNullOrWhiteSpace(options.DataDirectory)
            && (string.IsNullOrWhiteSpace(options.ConfigDirectory) || string.IsNullOrWhiteSpace(options.LogsDirectory)))
            throw new InvalidOperationException(L.Get("Ze6d6ee55d5"));

        if (!string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            ApplyRoot(RequireAbsolute(options.DataDirectory, L.Get("Z9742cd9ffb")));
            Isolated = true;
        }
        else if (!string.IsNullOrWhiteSpace(options.ConfigDirectory) || !string.IsNullOrWhiteSpace(options.LogsDirectory))
        {
            if (string.IsNullOrWhiteSpace(options.ConfigDirectory) || string.IsNullOrWhiteSpace(options.LogsDirectory))
                throw new InvalidOperationException(L.Get("Z7bf68e9b2c"));
            ConfigDirectory = RequireAbsolute(options.ConfigDirectory, L.Get("Zf69030e339"));
            LogsDirectory = RequireAbsolute(options.LogsDirectory, L.Get("Z5dc77ebd90"));
            var root = Path.GetDirectoryName(ConfigDirectory) ?? ConfigDirectory;
            DataRoot = root;
            StateDirectory = Path.Combine(root, "State");
            HistoryDirectory = Path.Combine(LogsDirectory, "History");
            RecoveryDirectory = Path.Combine(LogsDirectory, "Recovery");
            BackupDirectory = Path.Combine(root, "Backups");
            Isolated = true;
        }
        else
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer");
            ApplyRoot(root);
            Isolated = false;
        }

        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(StateDirectory);
        Directory.CreateDirectory(HistoryDirectory);
        Directory.CreateDirectory(RecoveryDirectory);
        Directory.CreateDirectory(BackupDirectory);
    }

    public static bool IsAbsolute(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            return Path.IsPathFullyQualified(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static void ApplyRoot(string root)
    {
        DataRoot = root;
        ConfigDirectory = Path.Combine(root, "Config");
        StateDirectory = Path.Combine(root, "State");
        LogsDirectory = Path.Combine(root, "Logs");
        HistoryDirectory = Path.Combine(root, "History");
        RecoveryDirectory = Path.Combine(root, "Recovery");
        BackupDirectory = Path.Combine(root, "Backups");
    }

    private static string RequireAbsolute(string path, string name)
    {
        if (!IsAbsolute(path))
            throw new InvalidOperationException(name + L.Get("Z5e9227461b"));
        return Path.GetFullPath(path);
    }
}
