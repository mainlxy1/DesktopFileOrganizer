using DesktopFileOrganizer.Forms;
using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Any(arg => arg.Equals("--probe-bundle", StringComparison.OrdinalIgnoreCase)))
            Environment.Exit(BundleProbe.Run());

        UiLanguageBoot.Apply(args);
#if !DFO_TEST_DRIVER
        if (IsDriverSwitch(args))
            Environment.Exit(4);
#else
        if (args.Any(arg => arg.Equals("--visual-gallery", StringComparison.OrdinalIgnoreCase)))
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new FrmVisualGallery());
            return;
        }
#endif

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
                MessageBox.Show(L.Get("Phrase.DesktopFileOrganizerIsAlreadyRunning"), L.Get("Phrase.DesktopFileOrganizer"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            Environment.Exit(2);
        }

        Application.Run(new FrmMain(options));
    }

    static bool IsDriverSwitch(string[] args)
    {
        var probe = args.Any(arg => arg.Equals("--probe-instance", StringComparison.OrdinalIgnoreCase));
        foreach (var arg in args)
        {
            if (arg.Equals("--visual-gallery", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--exercise-ui=", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--dump-ui=", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--auto-once=", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--exit-during-clean", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--exercise-save", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--ack-file=", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--crash-stage=", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!probe && arg.StartsWith("--hold-ms=", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
