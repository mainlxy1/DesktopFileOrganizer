using System.Diagnostics;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

/// <summary>
/// 在真实进程里把迁移停在指定阶段并强制结束进程。调用方随后检查磁盘和日志。
/// </summary>
public static class CrashDriver
{
    public static void Run(AppLaunchOptions options)
    {
        var settings = new SettingService().Load();
        var history = new CleanHistoryService();
        var isolatedApp = Path.Combine(Path.GetTempPath(), "dfo-crash-not-app");
        Directory.CreateDirectory(isolatedApp);
        var context = new ProtectionContext
        {
            ApplicationDirectory = isolatedApp,
            ExecutablePath = Path.Combine(isolatedApp, "none.exe")
        };
        var clean = new DesktopCleanService(history: history, context: context);
        var setting = settings.Setting.Clone();
        setting.IgnoreRecentModifiedMinutes = 0;
        var sourceRoot = options.SourceRoot ?? Path.GetDirectoryName(options.CrashFile!)!;
        var preview = clean.Preview(setting, sourceRoot, CleanMode.Manual);
        if (!preview.Success)
            Environment.Exit(6);

        foreach (var item in preview.Items)
        {
            var match = string.Equals(item.SourcePath, options.CrashFile, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Name, Path.GetFileName(options.CrashFile), StringComparison.OrdinalIgnoreCase);
            item.IsSelected = match && item.StatusCode is ItemStatus.PendingMove or ItemStatus.PendingConfirm;
            item.UserConfirmed = item.IsSelected;
        }

        var hooks = Hooks(options.CrashStage);
        clean.Execute(new ExecuteRequest
        {
            Items = preview.Items,
            Setting = setting,
            SourceRoot = sourceRoot,
            PreviewSignature = preview.Signature,
            PreviewValid = true,
            Mode = CleanMode.Manual
        }, progress: null, cancellationToken: CancellationToken.None, hooks: hooks);
        Environment.Exit(5);
    }

    private static SafeMoveHooks Hooks(string? stage)
    {
        void Kill(string _) => Process.GetCurrentProcess().Kill();
        var seenFiles = 0;
        return stage switch
        {
            "copying" => new SafeMoveHooks { DuringCopy = Kill },
            "verified" or "before-commit" => new SafeMoveHooks { BeforeCommit = Kill },
            "after-commit" => new SafeMoveHooks { AfterCommitBeforeJournal = Kill },
            "before-delete" => new SafeMoveHooks { BeforeDeleteSource = Kill },
            "during-delete" => new SafeMoveHooks
            {
                BeforeDeleteEntry = path =>
                {
                    if (Directory.Exists(path))
                        return;
                    seenFiles++;
                    if (seenFiles >= 2)
                        Kill(path);
                }
            },
            "after-delete" => new SafeMoveHooks { AfterSourceDeleted = Kill },
            "native" => new SafeMoveHooks { AfterNativeMove = Kill },
            _ => new SafeMoveHooks { BeforeCommit = Kill }
        };
    }
}
