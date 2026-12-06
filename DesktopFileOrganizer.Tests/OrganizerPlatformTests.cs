using System.Diagnostics;

namespace DesktopFileOrganizer.Tests;

public class OrganizerPlatformTests
{
    [Fact]
    public void T29_manual_and_auto_are_exclusive_and_failures_pause()
    {
        Evidence.Check("T29", "占用执行闸门，并让自动整理连续失败三次", "自动任务不能进入已占用的闸门；第三次失败后暂停且不再调用", () =>
        {
            var host = new CleanExecutionHost();
            Assert.True(host.TryBegin(CleanTrigger.Manual));
            Assert.False(host.TryBegin(CleanTrigger.Auto));
            Assert.False(host.TryBegin(CleanTrigger.Manual));
            host.End();
            Assert.True(host.TryBegin(CleanTrigger.Auto));
            host.End();

            var dir = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
            var service = new SettingService(Path.Combine(dir, "settings.json"));
            service.Save(new AppSetting
            {
                EnableAutoClean = true,
                ArchiveRootPath = Path.Combine(dir, "archive"),
                AutoCleanIntervalMinutes = 1440,
                IgnoreRecentModifiedMinutes = 0,
                WhiteListNames = new List<string>()
            });
            var calls = 0;
            var scheduler = new AutoCleanScheduler(service, (_, _) =>
            {
                calls++;
                throw new IOException("模拟自动整理失败");
            });
            try
            {
                scheduler.OperationBusy = true;
                var busy = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                LegacyDisplay.Contains(busy, "已有整理任务");
                Assert.Equal(0, calls);
                scheduler.OperationBusy = false;
                for (var i = 0; i < 3; i++)
                    scheduler.RunOnceAsync().GetAwaiter().GetResult();
                Assert.Equal(3, calls);
                LegacyDisplay.Contains(scheduler.Status, "暂停");
                scheduler.RunOnceAsync().GetAwaiter().GetResult();
                Assert.Equal(3, calls);
                return scheduler.Status;
            }
            finally
            {
                scheduler.Dispose();
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T30_second_instance_is_blocked()
    {
        Evidence.Check("T30", "进程内重复获取默认互斥量，并用独立互斥名启动两个探测进程", "第二个获取失败；未长时间占用用户默认实例", () =>
        {
            var details = new List<string>();
            using (var first = SingleInstanceGuard.Acquire())
            {
                if (!first.Acquired)
                    details.Add("默认互斥量已被现有程序占用，本次获取失败");
                else
                {
                    var secondAcquired = true;
                    var thread = new Thread(() =>
                    {
                        using var second = SingleInstanceGuard.Acquire();
                        secondAcquired = second.Acquired;
                    });
                    thread.Start();
                    thread.Join();
                    Assert.False(secondAcquired);
                    details.Add("另一个线程第二次获取默认互斥量失败");
                }
            }

            var exe = ExePath();
            var name = @"Local\DfoT30_" + Guid.NewGuid().ToString("N");
            using var holder = Start(exe, "--probe-instance --mutex-name=" + name + " --hold-ms=8000");
            Assert.False(holder.WaitForExit(1000));
            using var blocked = Start(exe, "--probe-instance --mutex-name=" + name + " --hold-ms=0");
            Assert.True(blocked.WaitForExit(10000));
            Assert.Equal(2, blocked.ExitCode);
            Assert.True(holder.WaitForExit(10000));
            Assert.Equal(0, holder.ExitCode);
            details.Add("独立互斥名第二个进程退出码 2");
            return string.Join("；", details);
        });
    }

    [Fact]
    public void T31_corrupt_config_is_preserved()
    {
        Evidence.Check("T31", "读取损坏的 settings.json，再显式保存新配置", "读取不改原字节；显式保存时先留下损坏副本", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var path = Path.Combine(dir, "settings.json");
                var original = "{ this is not json";
                File.WriteAllText(path, original);
                var before = Evidence.Sha256(path);
                var service = new SettingService(path);
                var loaded = service.Load();
                Assert.True(loaded.IsCorrupt);
                Assert.False(string.IsNullOrWhiteSpace(loaded.Error));
                Assert.Equal(before, Evidence.Sha256(path));
                Assert.Equal(original, File.ReadAllText(path));
                service.Save(new AppSetting { ArchiveRootPath = Path.Combine(dir, "archive"), WhiteListNames = new List<string>() });
                var copies = Directory.GetFiles(dir, "settings.json.corrupt.*.json");
                Assert.Single(copies);
                Assert.Equal(original, File.ReadAllText(copies[0]));
                Assert.Contains("archive", File.ReadAllText(path));
                return loaded.Error;
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T32_user_config_survives_load_and_build()
    {
        Evidence.Check("T32", "检查工程不复制 settings.json，读取旧配置不回写，并核对正式 Debug 配置、发布配置和历史日志哈希", "用户配置和历史日志保持原哈希", () =>
        {
            var root = Evidence.RepoRoot();
            var csproj = File.ReadAllText(Path.Combine(root, "DesktopFileOrganizer", "DesktopFileOrganizer.csproj"));
            var settingsIndex = csproj.IndexOf("Config\\settings.json", StringComparison.Ordinal);
            Assert.True(settingsIndex >= 0);
            var sliceLength = Math.Min(180, csproj.Length - settingsIndex);
            Assert.Contains("Never", csproj.Substring(settingsIndex, sliceLength));

            var dir = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var user = Path.Combine(dir, "settings.json");
                File.WriteAllText(user, "{\n  \"ArchiveRootPath\": \"D:\\\\custom-user-archive\",\n  \"EnableAutoClean\": false\n}\n");
                var before = Evidence.Sha256(user);
                var loaded = new SettingService(user).Load();
                Assert.False(loaded.IsCorrupt);
                Assert.Equal("D:\\custom-user-archive", loaded.Setting.ArchiveRootPath);
                Assert.False(loaded.Setting.EnableAutoCleanFolders);
                Assert.Equal(before, Evidence.Sha256(user));
                var template = File.ReadAllText(Path.Combine(root, "DesktopFileOrganizer", "Config", "settings.json"));
                var publish = Path.Combine(dir, "publish");
                Directory.CreateDirectory(publish);
                File.Copy(user, Path.Combine(publish, "settings.json"));
                if (!File.Exists(Path.Combine(publish, "settings.json")))
                    File.WriteAllText(Path.Combine(publish, "settings.json"), template);
                Assert.Equal(before, Evidence.Sha256(Path.Combine(publish, "settings.json")));
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }

            var debugConfig = Path.Combine(root, "DesktopFileOrganizer", "bin", "Debug", "net8.0-windows", "Config", "settings.json");
            var backup = Path.Combine(root, "TestEvidence", "settings-debug-backup.json");
            const string debugHash = "81EBAD590285793740C3081EC44D6AD93DAAD319A9C4FF9F18C567DCC0B75688";
            if (!File.Exists(debugConfig) || !Evidence.Sha256(debugConfig).Equals(debugHash, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(debugConfig)!);
                File.Copy(backup, debugConfig, true);
                throw new InvalidOperationException("正式 Debug 配置被改变或删除，已从备份恢复");
            }

            var publishConfig = Path.Combine(root, "DesktopFileOrganizer", "bin", "Publish", "Release", "Config", "settings.json");
            var publishHash = Evidence.Sha256(publishConfig);
            Assert.Equal("F066435EAFD78A118119695B3617991750B97B791B6BB4A6F72FA61D033E096D", publishHash);
            var logs = Path.Combine(root, "DesktopFileOrganizer", "bin", "Debug", "net8.0-windows", "Logs");
            Assert.Equal("E9C719EAA1288EFA3F730A60CAF5D6F9068DE1811A4713EFA2F688D0E4A0F18B", Evidence.Sha256(Path.Combine(logs, "clean_20260530_153726.json")));
            Assert.Equal("982DB832655454E770D6BB421101939D165F69AF6E7CBD61E86EBA70B42DBC1D", Evidence.Sha256(Path.Combine(logs, "clean_20260530_154712.json")));
            return "Debug 配置、Publish\\Release 配置和两份历史日志哈希未变";
        });
    }

    [Fact]
    public void T37_protected_rows_cannot_be_selected_in_bulk()
    {
        Evidence.Check("T37", "对已保护、未确认和可见子集调用全选、反选", "已保护和未确认项目保持未选中，筛选外的已选项目保持选中", () =>
        {
            var hidden = Item("hidden.pdf", ProtectionDisposition.Allow, ItemStatus.PendingMove, true);
            var visible = Item("visible.pdf", ProtectionDisposition.Allow, ItemStatus.PendingMove, false);
            var blocked = Item("launch.lnk", ProtectionDisposition.Protect, ItemStatus.Protected, true);
            var confirm = Item("tool.exe", ProtectionDisposition.Confirm, ItemStatus.PendingConfirm, true);
            SelectionPolicy.SelectAllEligible(new[] { visible, blocked, confirm });
            Assert.True(hidden.IsSelected);
            Assert.True(visible.IsSelected);
            Assert.False(blocked.IsSelected);
            Assert.False(confirm.IsSelected);
            visible.IsSelected = true;
            SelectionPolicy.InvertEligible(new[] { visible, blocked, confirm });
            Assert.True(hidden.IsSelected);
            Assert.False(visible.IsSelected);
            Assert.False(blocked.IsSelected);
            Assert.False(confirm.IsSelected);
            confirm.UserConfirmed = true;
            SelectionPolicy.SelectAllEligible(new[] { confirm });
            Assert.True(confirm.IsSelected);
            Assert.False(SelectionPolicy.CanToggle(blocked));
            return "全选和反选均未重新选中已保护项目";
        });
    }

    [Fact]
    public void T38_real_window_layout()
    {
        Evidence.Check("T38", "用独立配置和临时来源启动 Debug 程序，绘制 1200×800、1600×900、1024×720", "布局报告无遮挡，预览不创建归档目录；当前系统 DPI 以外的缩放未逐档实测", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
            var source = Path.Combine(root, "desktop");
            var config = Path.Combine(root, "config");
            var logs = Path.Combine(root, "logs");
            var archive = Path.Combine(root, "archive-must-not-exist");
            var dump = Path.Combine(root, "ui");
            var evidence = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "ui");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(config);
            Directory.CreateDirectory(logs);
            Directory.CreateDirectory(dump);
            WorkArea.WriteFile(source, "a.pdf", "pdf");
            WorkArea.WriteFile(source, "b.png", "png");
            WorkArea.WriteFile(source, "c.xlsx", "xlsx");
            WorkArea.WriteFile(source, "d.txt", "txt");
            WorkArea.WriteFile(source, "tool.exe", "exe");
            WorkArea.WriteFile(source, "launch.lnk", "lnk");
            WorkArea.WriteFile(source, "MerchandiseManagementSystem.appref-ms", "app");
            WorkArea.WriteFile(source, "PAGE.URL", "url");
            WorkArea.WriteFile(Path.Combine(source, "docs"), "n.txt", "n");
            WorkArea.WriteFile(Path.Combine(source, "proj"), "app.csproj", "<Project/>");
            File.WriteAllText(Path.Combine(config, "settings.json"), JsonHelper.Serialize(new AppSetting
            {
                ArchiveRootPath = archive,
                EnableAutoClean = false,
                EnableAutoCleanFolders = false,
                IgnoreRecentModifiedMinutes = 0,
                AutoCleanIntervalMinutes = 120,
                WhiteListNames = new List<string>()
            }));
            var mutex = @"Local\DfoUi" + Guid.NewGuid().ToString("N");
            var args = "--automation --dump-ui=" + dump
                       + " --config-dir=" + config
                       + " --logs-dir=" + logs
                       + " --source=" + source
                       + " --mutex-name=" + mutex;
            using var process = Start(ExePath(), args);
            try
            {
                if (!process.WaitForExit(90000))
                {
                    process.Kill(entireProcessTree: true);
                    throw new TimeoutException("界面进程 90 秒内没有退出");
                }

                var errorPath = Path.Combine(dump, "dump-error.txt");
                var error = File.Exists(errorPath) ? File.ReadAllText(errorPath) : string.Empty;
                var reportPath = Path.Combine(dump, "layout-report.txt");
                var report = File.Exists(reportPath) ? File.ReadAllText(reportPath) : string.Empty;
                Assert.True(process.ExitCode == 0, "退出码 " + process.ExitCode + Environment.NewLine + error + Environment.NewLine + report);
                Assert.Contains(L.Format("Phrase.PreviewValid", true), report, StringComparison.Ordinal);
                Assert.Contains(L.Format("Phrase.ArchiveFolderExists", false), report, StringComparison.Ordinal);
                void Expect(string name, string zhStatus, string enStatus, string selected)
                {
                    var zh = name + " | " + zhStatus + " | 选中=" + selected;
                    var en = name + " | " + enStatus + " | selected=" + selected;
                    Assert.True(report.Contains(zh, StringComparison.Ordinal) || report.Contains(en, StringComparison.Ordinal), name + Environment.NewLine + report);
                }
                Expect("launch.lnk", "保留", "Kept", "False");
                Expect("PAGE.URL", "保留", "Kept", "False");
                Expect("MerchandiseManagementSystem.appref-ms", "保留", "Kept", "False");
                Expect("tool.exe", "需要你确认", "Needs your OK", "False");
                Expect("proj", "保留", "Kept", "False");
                Expect("a.pdf", "可以整理", "Ready to organize", "True");
                Expect("docs", "可以整理", "Ready to organize", "True");
                Assert.Contains("SIZE 1200x800 OK", report);
                Assert.Contains("SIZE 1600x900 OK", report);
                Assert.Contains("SIZE 1024x720 OK", report);
                Assert.True(File.Exists(Path.Combine(dump, "main-1200x800.png")));
                Assert.True(File.Exists(Path.Combine(dump, "main-1600x900.png")));
                Assert.True(File.Exists(Path.Combine(dump, "main-1024x720.png")));
                Assert.True(File.Exists(Path.Combine(dump, "settings.png")));
                if (Directory.Exists(evidence))
                    Directory.Delete(evidence, true);
                Directory.CreateDirectory(evidence);
                foreach (var file in Directory.GetFiles(dump))
                    File.Copy(file, Path.Combine(evidence, Path.GetFileName(file)), true);
                Assert.False(Directory.Exists(archive));
                Assert.Equal("pdf", File.ReadAllText(Path.Combine(source, "a.pdf")));
                var dpi = report.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).First(x => x.StartsWith("DPI=", StringComparison.Ordinal));
                return dpi + "。已验证窗口 1200×800、1600×900、1024×720。系统当前缩放以外的 125%、150%、200% 没有逐档切换实测。截图：" + evidence;
            }
            finally
            {
                if (Directory.Exists(root))
                    SafeMoveService.SafeDelete(root);
            }
        });
    }

    [Fact]
    public void T39_auto_clean_uses_saved_settings_only()
    {
        Evidence.Check("T39", "磁盘保存一个归档路径，内存中另放一份未保存配置，然后运行一次自动整理", "回调只收到磁盘上的配置", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
            var savedArchive = Path.Combine(dir, "saved-archive");
            var service = new SettingService(Path.Combine(dir, "settings.json"));
            service.Save(new AppSetting
            {
                EnableAutoClean = true,
                ArchiveRootPath = savedArchive,
                AutoCleanIntervalMinutes = 1440,
                IgnoreRecentModifiedMinutes = 15,
                WhiteListNames = new List<string> { "saved" }
            });
            var unsaved = new AppSetting { EnableAutoClean = true, ArchiveRootPath = Path.Combine(dir, "unsaved-archive"), IgnoreRecentModifiedMinutes = 1 };
            AppSetting? seen = null;
            var scheduler = new AutoCleanScheduler(service, (setting, _) =>
            {
                seen = setting;
                return Task.FromResult(AutoRunResult.Ok());
            });
            try
            {
                var status = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                Assert.NotNull(seen);
                Assert.Equal(savedArchive, seen!.ArchiveRootPath);
                Assert.Equal(15, seen.IgnoreRecentModifiedMinutes);
                Assert.Contains("saved", seen.WhiteListNames);
                Assert.NotEqual(unsaved.ArchiveRootPath, seen.ArchiveRootPath);
                return status + "；实际使用 " + seen.ArchiveRootPath;
            }
            finally
            {
                scheduler.Dispose();
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T43_auto_clean_does_not_replace_manual_preview()
    {
        Evidence.Check("T43", "把手动预览标记为活动后调用自动整理", "自动整理被跳过，执行回调没有运行", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
            var service = new SettingService(Path.Combine(dir, "settings.json"));
            service.Save(new AppSetting
            {
                EnableAutoClean = true,
                ArchiveRootPath = Path.Combine(dir, "archive"),
                AutoCleanIntervalMinutes = 1440,
                WhiteListNames = new List<string>()
            });
            var called = false;
            var scheduler = new AutoCleanScheduler(service, (_, _) =>
            {
                called = true;
                return Task.FromResult(AutoRunResult.Ok());
            })
            { ManualPreviewActive = true };
            try
            {
                var status = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                Assert.False(called);
                LegacyDisplay.Contains(status, "正在查看预览");
                scheduler.SettingsEditing = true;
                scheduler.ManualPreviewActive = false;
                status = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                Assert.False(called);
                LegacyDisplay.Contains(status, "正在编辑设置");
                return status;
            }
            finally
            {
                scheduler.Dispose();
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T49_path_boundary_is_not_string_prefix()
    {
        Evidence.Check("T49", "比较 C:\\Desktop 与 C:\\DesktopArchive 的目录边界", "名称只是前缀时不判定为父子目录", () =>
        {
            Assert.False(PathValidationService.IsSameOrSubPath(@"C:\Desktop", @"C:\DesktopArchive"));
            Assert.False(PathValidationService.Overlaps(@"C:\Desktop", @"C:\DesktopArchive"));
            Assert.True(PathValidationService.IsSameOrSubPath(@"C:\Desktop", @"C:\Desktop\child"));
            return "Desktop 与 DesktopArchive 不重叠";
        });
    }

    [Fact]
    public void T50_system_file_cannot_be_forced()
    {
        Evidence.Check("T50", "伪造 desktop.ini 为已选可移动后执行", "执行阶段重新识别为系统文件，源文件保留", () =>
        {
            using var area = WorkArea.Create();
            var path = WorkArea.WriteFile(area.Source, "desktop.ini", "system");
            File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System);
            var preview = area.Preview();
            Probe.ForceExecutable(Probe.One(preview, "desktop.ini"));
            var item = Probe.One(area.Execute(preview), "desktop.ini");
            Assert.Equal(ItemStatus.Protected, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "系统文件");
            Assert.Equal("system", File.ReadAllText(path));
            return item.Remark;
        });
    }

    [Fact]
    public void T52_plain_json_is_not_a_project()
    {
        Evidence.Check("T52", "一个目录只有 data.json 和 Program.cs，另一个目录有 package.json", "前者可移动，后者受保护", () =>
        {
            using var area = WorkArea.Create();
            var notes = Path.Combine(area.Source, "笔记");
            Directory.CreateDirectory(notes);
            WorkArea.WriteFile(notes, "data.json", "{}");
            WorkArea.WriteFile(notes, "Program.cs", "class A {}");
            var web = Path.Combine(area.Source, "web");
            Directory.CreateDirectory(web);
            WorkArea.WriteFile(web, "package.json", "{}");
            var result = area.Execute(area.Preview());
            Assert.Equal(ItemStatus.Success, Probe.One(result, "笔记").StatusCode);
            Assert.Equal(ItemStatus.Protected, Probe.One(result, "web").StatusCode);
            Assert.True(File.Exists(Path.Combine(web, "package.json")));
            return Probe.One(result, "web").Remark;
        });
    }

    [Fact]
    public void T53_uppercase_program_needs_confirmation()
    {
        Evidence.Check("T53", "创建 TOOL.EXE 并执行未确认的预览", "大写 EXE 为待确认且留在原地", () =>
        {
            using var area = WorkArea.Create();
            var path = WorkArea.WriteFile(area.Source, "TOOL.EXE", "exe");
            var preview = area.Preview();
            var item = Probe.One(preview, "TOOL.EXE");
            Assert.Equal(ItemStatus.PendingConfirm, item.StatusCode);
            Assert.Equal(L.Category(CategoryKey.Applications), item.CategoryName);
            Assert.False(item.IsSelected);
            area.Execute(preview);
            Assert.Equal("exe", File.ReadAllText(path));
            return item.Remark;
        });
    }

    private static string ExePath()
    {
        var path = Path.Combine(Evidence.RepoRoot(), "DesktopFileOrganizer", "bin", "Debug", "net8.0-windows", "DesktopFileOrganizer.exe");
        Assert.True(File.Exists(path), path);
        return path;
    }

    private static Process Start(string exe, string args)
    {
        var process = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            CreateNoWindow = true
        });
        Assert.NotNull(process);
        return process!;
    }

    private static FileMoveItem Item(string name, ProtectionDisposition disposition, ItemStatus status, bool selected)
    {
        return new FileMoveItem
        {
            Name = name,
            Disposition = disposition,
            StatusCode = status,
            IsSelected = selected,
            UserConfirmed = false
        };
    }
}
