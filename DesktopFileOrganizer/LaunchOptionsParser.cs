using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer;

internal static class LaunchOptionsParser
{
    public static AppLaunchOptions Parse(string[] args)
    {
        string? config = null;
        string? logs = null;
        string? source = null;
        string? data = null;
        string? mutex = null;
        string? dump = null;
        string? exercise = null;
        string? crashStage = null;
        string? crashFile = null;
        string? ack = null;
        string? autoOnce = null;
        string? dumpSettings = null;
        var exerciseSave = false;
        var exitDuring = false;
        var hasConfig = false;
        var hasLogs = false;
        var hasSource = false;
        var hasData = false;
        var probe = false;
        var automation = false;
        var hold = 0;
        var error = string.Empty;

        foreach (var arg in args)
        {
            if (arg.Equals("--probe-instance", StringComparison.OrdinalIgnoreCase))
                probe = true;
            else if (arg.Equals("--automation", StringComparison.OrdinalIgnoreCase))
                automation = true;
            else if (arg.StartsWith("--config-dir=", StringComparison.OrdinalIgnoreCase))
            {
                hasConfig = true;
                config = arg["--config-dir=".Length..];
            }
            else if (arg.StartsWith("--logs-dir=", StringComparison.OrdinalIgnoreCase))
            {
                hasLogs = true;
                logs = arg["--logs-dir=".Length..];
            }
            else if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                hasData = true;
                data = arg["--data-dir=".Length..];
            }
            else if (arg.StartsWith("--source=", StringComparison.OrdinalIgnoreCase))
            {
                hasSource = true;
                source = arg["--source=".Length..];
            }
            else if (arg.StartsWith("--mutex-name=", StringComparison.OrdinalIgnoreCase))
                mutex = arg["--mutex-name=".Length..];
            else if (arg.StartsWith("--dump-ui=", StringComparison.OrdinalIgnoreCase))
            {
                dump = arg["--dump-ui=".Length..];
                automation = true;
            }
            else if (arg.StartsWith("--exercise-ui=", StringComparison.OrdinalIgnoreCase))
            {
                exercise = arg["--exercise-ui=".Length..];
                automation = true;
            }
            else if (arg.StartsWith("--crash-stage=", StringComparison.OrdinalIgnoreCase))
            {
                crashStage = arg["--crash-stage=".Length..];
                automation = true;
            }
            else if (arg.StartsWith("--crash-file=", StringComparison.OrdinalIgnoreCase))
                crashFile = arg["--crash-file=".Length..];
            else if (arg.StartsWith("--ack-file=", StringComparison.OrdinalIgnoreCase))
                ack = arg["--ack-file=".Length..];
            else if (arg.StartsWith("--auto-once=", StringComparison.OrdinalIgnoreCase))
            {
                autoOnce = arg["--auto-once=".Length..];
                automation = true;
            }
            else if (arg.StartsWith("--dump-settings=", StringComparison.OrdinalIgnoreCase))
            {
                dumpSettings = arg["--dump-settings=".Length..];
                automation = true;
            }
            else if (arg.Equals("--exercise-save", StringComparison.OrdinalIgnoreCase))
            {
                exerciseSave = true;
                automation = true;
            }
            else if (arg.Equals("--exit-during-clean", StringComparison.OrdinalIgnoreCase))
            {
                exitDuring = true;
                automation = true;
            }
            else if (arg.StartsWith("--hold-ms=", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(arg["--hold-ms=".Length..], out var parsed))
                {
                    error = L.Format("Phrase.UnrecognizedArgument", arg);
                    break;
                }

                hold = parsed;
            }
            else
            {
                error = L.Format("Phrase.UnrecognizedArgument", arg);
                break;
            }
        }

        if (string.IsNullOrEmpty(error) && mutex != null && !automation && !probe)
            error = L.Get("Phrase.ANormalLaunchCannotUseA");
        else if ((hold > 0 || ack != null) && !automation && !probe)
            error = L.Get("Phrase.ANormalLaunchCannotUseTest");
        else if (automation && !(hasData || (hasConfig && hasLogs)))
            error = L.Get("Phrase.TestModeRequiresAnIsolatedData");
        else if (automation && string.IsNullOrWhiteSpace(dumpSettings) && !hasSource)
            error = L.Get("Phrase.TestModeRequiresAnIsolatedSource");
        else if (hasData && !AppRuntime.IsAbsolute(data))
            error = L.Get("Phrase.TheDataDirectoryIsInvalidStartup");
        else if (hasConfig && !AppRuntime.IsAbsolute(config))
            error = L.Get("Phrase.TheConfigDirectoryIsInvalidStartup");
        else if (hasLogs && !AppRuntime.IsAbsolute(logs))
            error = L.Get("Phrase.TheLogDirectoryIsInvalidStartup");
        else if (hasSource && !AppRuntime.IsAbsolute(source))
            error = L.Get("Phrase.TheSourceDirectoryIsInvalidStartup");
        else if (hasData && (hasConfig || hasLogs))
            error = L.Get("Phrase.DoNotSetADataDirectory");
        else if ((hasConfig || hasLogs) && !(hasConfig && hasLogs))
            error = L.Get("Phrase.AnIsolatedLaunchMustSetBoth");
        else if (!string.IsNullOrWhiteSpace(crashStage) && (!hasData && !(hasConfig && hasLogs) || !AppRuntime.IsAbsolute(crashFile)))
            error = L.Get("Phrase.TheCrashExitTestRequiresAn");
        else if (!string.IsNullOrWhiteSpace(dumpSettings) && !AppRuntime.IsAbsolute(dumpSettings))
            error = L.Get("Phrase.TheSettingsExportPathIsInvalid");
        else if (exerciseSave && !(hasData || (hasConfig && hasLogs)))
            error = L.Get("Phrase.TheSaveSettingsTestRequiresAn");

        if (!automation)
            source = null;

        return new AppLaunchOptions
        {
            ConfigDirectory = config,
            LogsDirectory = logs,
            DataDirectory = data,
            SourceRoot = source,
            MutexName = mutex,
            ProbeInstance = probe,
            ProbeHoldMilliseconds = hold,
            DumpUi = !string.IsNullOrWhiteSpace(dump),
            DumpUiDirectory = dump,
            ExerciseUi = !string.IsNullOrWhiteSpace(exercise),
            ExerciseDirectory = exercise,
            CrashStage = crashStage,
            CrashFile = crashFile,
            ListenAckFile = ack,
            StayMilliseconds = hold > 0 && !probe ? hold : 0,
            ExitDuringClean = exitDuring,
            AutoOnceFile = autoOnce,
            DumpSettingsFile = dumpSettings,
            ExerciseSave = exerciseSave,
            Automation = automation,
            IsolationError = error
        };
    }
}
