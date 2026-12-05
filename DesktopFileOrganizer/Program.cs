using DesktopFileOrganizer.Forms;
using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Any(arg => arg.Equals("--visual-gallery", StringComparison.OrdinalIgnoreCase)))
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new FrmVisualGallery());
            return;
        }

        var options = LaunchOptionsParser.Parse(args);
        if (!string.IsNullOrEmpty(options.IsolationError))
            Environment.Exit(4);
        if (IsolationGuard.DescribeOverlap(options) != null || IsolationGuard.DescribeConfiguredArchive(options) != null)
            Environment.Exit(4);

        if (!options.ProbeInstance)
        {
            try
            {
                AppRuntime.Configure(options);
            }
            catch (InvalidOperationException)
            {
                Environment.Exit(4);
            }
        }

        if (!string.IsNullOrWhiteSpace(options.CrashStage))
        {
#if DFO_TEST_DRIVER
            CrashDriver.Run(options);
            return;
#else
            Environment.Exit(4);
#endif
        }

        if (!string.IsNullOrWhiteSpace(options.DumpSettingsFile))
        {
            if (!options.UsesIsolatedData)
                Environment.Exit(4);
            var loaded = new SettingService(Path.Combine(AppRuntime.ConfigDirectory, "settings.json")).Load();
            var parent = Path.GetDirectoryName(options.DumpSettingsFile);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);
            File.WriteAllText(options.DumpSettingsFile, JsonHelper.Serialize(loaded.Setting));
            Environment.Exit(loaded.IsCorrupt ? 3 : 0);
        }

        if (options.ProbeInstance)
        {
            using var probe = SingleInstanceGuard.Acquire(options.MutexName);
            if (!probe.Acquired)
                Environment.Exit(2);
            if (options.ProbeHoldMilliseconds > 0)
                Thread.Sleep(options.ProbeHoldMilliseconds);
            Environment.Exit(0);
        }

        ApplicationConfiguration.Initialize();
        using var instance = SingleInstanceGuard.Acquire(options.MutexName);
        if (!instance.Acquired)
        {
            if (InstanceSignal.Signal(options.MutexName))
                return;
            if (!options.Automation)
                MessageBox.Show("桌面文件整理已经在运行，但不能激活已有窗口。", "桌面文件整理", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Environment.Exit(2);
        }

        Application.Run(new FrmMain(options));
    }
}
