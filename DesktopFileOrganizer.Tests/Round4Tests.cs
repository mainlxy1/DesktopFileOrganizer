using System.Diagnostics;
using System.Text;

namespace DesktopFileOrganizer.Tests;

public class Round4Tests
{
    [Fact]
    public void T110_automation_without_source_does_not_touch_desktop()
    {
        Evidence.Check("T110", "真实进程：Automation 不提供来源", "退出码 4，不使用真实桌面，不创建隔离目录", () =>
        {
            var data = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
            var marker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "dfo-t110-" + Guid.NewGuid().ToString("N") + ".txt");
            using var process = Start(Exe(), "--automation --data-dir=\"" + data + "\" --mutex-name=\"" + MutexName() + "\"");
            Assert.True(process.WaitForExit(20000));
            Assert.Equal(4, process.ExitCode);
            Assert.False(Directory.Exists(data));
            Assert.False(File.Exists(marker));
            return "退出码 4，隔离目录未创建";
        });
    }

    [Fact]
    public void T111_automation_without_data_dir_does_not_create_profile()
    {
        Evidence.Check("T111", "真实进程：Automation 不提供隔离数据目录", "退出码 4，不创建正式用户目录", () =>
        {
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer");
            var before = Directory.Exists(profile);
            var source = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"), "desktop");
            using var process = Start(Exe(), "--automation --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\"");
            Assert.True(process.WaitForExit(20000));
            Assert.Equal(4, process.ExitCode);
            Assert.Equal(before, Directory.Exists(profile));
            Assert.False(Directory.Exists(source));
            return "退出码 4，正式用户目录保持 " + (before ? "已存在" : "不存在");
        });
    }

    [Fact]
    public void T112_isolated_config_cannot_point_at_formal_archive()
    {
        Evidence.Check("T112", "真实进程：隔离配置的归档路径指向实际正式配置中的归档", "退出码 4，不写入该归档", () =>
        {
            var formal = ReadFormalArchive();
            if (string.IsNullOrWhiteSpace(formal))
                return "未执行：没有读到实际正式配置中的归档路径";
            var before = Directory.Exists(formal) ? Directory.GetLastWriteTimeUtc(formal) : DateTime.MinValue;
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            var config = Path.Combine(root, "config");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(config);
            File.WriteAllText(Path.Combine(source, "note.txt"), "note");
            File.WriteAllText(Path.Combine(config, "settings.json"), JsonHelper.Serialize(new AppSetting
            {
                ArchiveRootPath = formal,
                EnableAutoClean = false,
                WhiteListNames = new List<string>()
            }));
            using var process = Start(Exe(), "--automation --config-dir=\"" + config + "\" --logs-dir=\"" + Path.Combine(root, "logs") + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\" --hold-ms=1000");
            Assert.True(process.WaitForExit(20000));
            Assert.Equal(4, process.ExitCode);
            Assert.True(File.Exists(Path.Combine(source, "note.txt")));
            if (Directory.Exists(formal))
                Assert.Equal(before, Directory.GetLastWriteTimeUtc(formal));
            return "已拒绝正式归档 " + formal;
        });
    }

    [Fact]
    public void T113_parent_overlap_is_rejected()
    {
        Evidence.Check("T113", "真实进程：测试目录使用桌面的父目录", "退出码 4，不在桌面创建文件", () =>
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var parent = Directory.GetParent(desktop)!.FullName;
            var marker = Path.Combine(desktop, "dfo-t113-" + Guid.NewGuid().ToString("N") + ".txt");
            using var process = Start(Exe(), "--automation --data-dir=\"" + parent + "\" --source=\"" + parent + "\" --mutex-name=\"" + MutexName() + "\"");
            Assert.True(process.WaitForExit(20000));
            Assert.Equal(4, process.ExitCode);
            Assert.False(File.Exists(marker));
            return "父目录重叠被拒绝";
        });
    }

    [Fact]
    public void T114_junction_into_desktop_is_rejected()
    {
        Evidence.Check("T114", "真实进程：测试来源是指向真实桌面的联接点", "退出码 4，不通过联接点移动桌面文件", () =>
        {
            var root = TempDir();
            var link = Path.Combine(root, "link");
            var data = Path.Combine(root, "data");
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var marker = Path.Combine(desktop, "dfo-t114-" + Guid.NewGuid().ToString("N") + ".txt");
            Assert.True(WorkArea.Link("mklink /J \"" + link + "\" \"" + desktop + "\"", out var output), output);
            try
            {
                using var process = Start(Exe(), "--automation --data-dir=\"" + data + "\" --source=\"" + link + "\" --mutex-name=\"" + MutexName() + "\" --hold-ms=1000");
                Assert.True(process.WaitForExit(20000));
                Assert.Equal(4, process.ExitCode);
                Assert.False(File.Exists(marker));
                Assert.False(Directory.Exists(data));
                return "联接点被拒绝";
            }
            finally
            {
                if (Directory.Exists(link))
                    Directory.Delete(link);
            }
        });
    }

    [Fact]
    public void T115_zone_change_after_copy_keeps_source()
    {
        Evidence.Check("T115", "真实跨卷：复制后修改目标 Zone.Identifier 原始字节", "源文件保留，不删除不能对上的副本来源", () => MutateCrossVolume("zone", path =>
        {
            var dest = FindDest(path);
            File.WriteAllBytes(dest + ":Zone.Identifier", Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=4\r\n"));
        }));
    }

    [Fact]
    public void T116_new_stream_after_copy_keeps_source()
    {
        Evidence.Check("T116", "真实跨卷：复制后给源文件新增其他备用数据流", "源文件保留", () => MutateCrossVolume("stream", path =>
        {
            File.WriteAllBytes(path + ":dfo-extra", new byte[] { 1, 2, 3, 4 });
        }));
    }

    [Fact]
    public void T117_acl_change_after_copy_keeps_source()
    {
        Evidence.Check("T117", "真实跨卷：复制后修改目标 ACL", "源文件保留", () => MutateCrossVolume("acl", path =>
        {
            var dest = FindDest(path);
            var before = NativeFileSystem.GetDaclDigest(dest);
            var info = new ProcessStartInfo("icacls.exe", "\"" + dest + "\" /deny *S-1-5-32-546:R")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(info);
            Assert.NotNull(process);
            var output = process!.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            Assert.True(process.WaitForExit(15000));
            var after = NativeFileSystem.GetDaclDigest(dest);
            if (process.ExitCode != 0 || string.Equals(before, after, StringComparison.Ordinal))
                throw new InvalidOperationException("ACL 没有变化，退出码 " + process.ExitCode + " " + output + " before=" + before);
        }));
    }

    [Fact]
    public void T118_failed_auto_result_counts_failure()
    {
        Evidence.Check("T118", "调度器收到全部失败的结构化结果", "连续失败加一，不写入最后成功时间", () =>
        {
            var scheduler = Scheduler((_, _) => Task.FromResult(AutoRunResult.Fail("全部移动失败")), out var state);
            try
            {
                var text = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                var saved = JsonHelper.Deserialize<SchedulerState>(File.ReadAllText(state))!;
                LegacyDisplay.Contains(text, "失败");
                Assert.Equal(1, saved.ConsecutiveFailures);
                Assert.Null(saved.LastSuccess);
                return text;
            }
            finally
            {
                scheduler.Dispose();
            }
        });
    }

    [Fact]
    public void T119_partial_auto_result_is_not_success()
    {
        Evidence.Check("T119", "调度器收到部分完成", "不记最后成功时间，并计入失败", () =>
        {
            var scheduler = Scheduler((_, _) => Task.FromResult(AutoRunResult.Part("部分完成")), out var state);
            try
            {
                var text = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                var saved = JsonHelper.Deserialize<SchedulerState>(File.ReadAllText(state))!;
                LegacyDisplay.Contains(text, "部分完成");
                Assert.Null(saved.LastSuccess);
                Assert.Equal(1, saved.ConsecutiveFailures);
                return text;
            }
            finally
            {
                scheduler.Dispose();
            }
        });
    }

    [Fact]
    public void T120_auto_off_does_not_run()
    {
        Evidence.Check("T120", "真实进程：自动整理关闭时调用自动入口", "源文件仍在，不执行整理", () =>
        {
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            var config = Path.Combine(root, "config");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "note.txt"), "note");
            Directory.CreateDirectory(config);
            File.WriteAllText(Path.Combine(config, "settings.json"), JsonHelper.Serialize(new AppSetting
            {
                ArchiveRootPath = Path.Combine(root, "archive"),
                EnableAutoClean = false,
                WhiteListNames = new List<string>()
            }));
            var result = Path.Combine(root, "auto-once.txt");
            using var process = Start(Exe(), "--automation --config-dir=\"" + config + "\" --logs-dir=\"" + Path.Combine(root, "logs") + "\" --source=\"" + source + "\" --auto-once=\"" + result + "\" --mutex-name=\"" + MutexName() + "\"");
            Assert.True(process.WaitForExit(60000));
            Assert.Equal(0, process.ExitCode);
            Assert.True(File.Exists(Path.Combine(source, "note.txt")));
            var text = File.ReadAllText(result);
            Assert.Contains("afterSelected=", text);
            return text;
        });
    }

    [Fact]
    public void T121_second_auto_run_does_not_recopy_partial()
    {
        Evidence.Check("T121", "真实跨卷：第一次部分完成后再次自动执行", "源文件只保留一份未完成迁移，不会再次复制", () =>
        {
            var area = WorkArea.TryCreateCrossVolume();
            if (area == null)
                return "未执行：没有第二块可写卷";
            using (area)
            {
                var path = WorkArea.WriteFile(area.Source, "again.txt", "again");
                Environment.SetEnvironmentVariable("DFO_TEST_MUTATE_BEFORE_DELETE", "1");
                try
                {
                    var first = area.Execute(area.Preview(), mode: CleanMode.Auto);
                    var item = Probe.One(first, "again.txt");
                    Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
                    Assert.True(File.Exists(path));
                    var copies = Directory.Exists(area.Archive)
                        ? Directory.EnumerateFiles(area.Archive, "again.txt", SearchOption.AllDirectories).Count(file => !file.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase))
                        : 0;
                    Assert.Equal(1, copies);
                    var second = area.Execute(area.Preview(), mode: CleanMode.Auto);
                    var again = Probe.One(second, "again.txt");
                    Assert.Equal(ItemStatus.Protected, again.StatusCode);
                    Assert.True(LegacyDisplay.Shows(again.Remark, "Organize.StillOpenTarget") || LegacyDisplay.Shows(again.Remark, "Organize.StillOpenCopy"), again.Remark);
                    var after = Directory.EnumerateFiles(area.Archive, "again.txt", SearchOption.AllDirectories).Count(file => !file.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase));
                    Assert.Equal(1, after);
                    return again.Remark;
                }
                finally
                {
                    Environment.SetEnvironmentVariable("DFO_TEST_MUTATE_BEFORE_DELETE", null);
                }
            }
        });
    }

    [Fact]
    public void T122_scheduler_save_failure_is_reported()
    {
        Evidence.Check("T122", "调度状态文件的父路径是文件，无法保存", "状态文本包含调度状态保存失败", () =>
        {
            var dir = TempDir();
            var blocker = Path.Combine(dir, "blocker");
            File.WriteAllText(blocker, "not-a-directory");
            var service = new SettingService(Path.Combine(dir, "settings.json"));
            service.Save(new AppSetting
            {
                EnableAutoClean = true,
                ArchiveRootPath = Path.Combine(dir, "archive"),
                AutoCleanIntervalMinutes = 120,
                WhiteListNames = new List<string>()
            });
            var scheduler = new AutoCleanScheduler(service, (_, _) => Task.FromResult(AutoRunResult.Ok()), statePath: Path.Combine(blocker, "state.json"));
            try
            {
                var text = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                LegacyDisplay.Contains(text, "调度状态保存失败");
                return text;
            }
            finally
            {
                scheduler.Dispose();
            }
        });
    }

    [Fact]
    public void T123_real_cross_volume_sizes()
    {
        Evidence.Check("T123", "真实跨卷：100MB、500MB、1GB、1000 文件，空间允许时 10000 文件，以及撤销和取消", "记录卷、字节、复制、校验、删除和总耗时；空间不足记未执行", () =>
        {
            var area = WorkArea.TryCreateCrossVolume();
            var lines = new List<string>();
            if (area == null)
            {
                lines.Add("未执行：没有第二块可写卷，没有把同卷移动当作跨卷结果");
                WritePerformance(lines);
                return string.Join(" | ", lines);
            }

            using (area)
            {
                lines.Add("1.1.11 回归重跑。1.1.5 的 Performance-1.1.5-cross.txt 仍是已验收基线，本文件不作为新的性能结论。");
                lines.Add("来源卷 " + area.SourceVolume);
                lines.Add("目标卷 " + area.TargetVolume);
                lines.Add(MoveCross(area, "cross-100", 100, 1, undo: true));
                lines.Add(MoveCross(area, "cross-500", 500, 8, undo: false));
                lines.Add(MoveCross(area, "cross-1000mb", 1000, 1, undo: false));
                lines.Add(MoveMany(area, "cross-files-1000", 1000, 4096));
                lines.Add(MoveMany(area, "cross-files-10000", 10000, 1024));
                lines.Add(CancelAt(area, "Copying"));
                lines.Add(CancelAt(area, "Verifying"));
                lines.Add(CancelAt(area, "CleaningSource"));
                lines.Add(LookupTiming());
            }

            WritePerformance(lines);
            return string.Join(" | ", lines);
        });
    }

    [Fact]
    public void T124_production_mutex_argument_is_rejected()
    {
        Evidence.Check("T124", "真实进程：正式启动带自定义互斥名称", "退出码 4，不启动整理", () =>
        {
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer");
            var before = Directory.Exists(profile);
            using var process = Start(Exe(), "--mutex-name=" + MutexName());
            Assert.True(process.WaitForExit(20000));
            Assert.Equal(4, process.ExitCode);
            Assert.Equal(before, Directory.Exists(profile));
            return "自定义互斥名称被拒绝";
        });
    }

    [Fact]
    public void T125_unknown_argument_is_rejected()
    {
        Evidence.Check("T125", "真实进程：无法识别的启动参数", "退出码 4", () =>
        {
            using var process = Start(Exe(), "--not-a-real-option");
            Assert.True(process.WaitForExit(20000));
            Assert.Equal(4, process.ExitCode);
            return "未知参数被拒绝";
        });
    }

    [Fact]
    public void T126_partial_ui_screenshot()
    {
        Evidence.Check("T126", "真实界面：复制后源变化，主窗口显示部分完成", "截图保存，源文件仍在", () =>
        {
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            var config = Path.Combine(root, "config");
            var shots = Path.Combine(root, "shots");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "note.txt"), "note");
            Directory.CreateDirectory(config);
            var archive = CrossArchive(root);
            if (archive == null)
                return "未执行：没有第二块可写卷，不能形成部分完成";
            File.WriteAllText(Path.Combine(config, "settings.json"), JsonHelper.Serialize(new AppSetting
            {
                ArchiveRootPath = archive,
                EnableAutoClean = false,
                IgnoreRecentModifiedMinutes = 0,
                WhiteListNames = new List<string>()
            }));
            var start = new ProcessStartInfo(Exe(), "--automation --exercise-ui=\"" + shots + "\" --config-dir=\"" + config + "\" --logs-dir=\"" + Path.Combine(root, "logs") + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(Exe())!
            };
            start.Environment["DFO_TEST_MUTATE_BEFORE_DELETE"] = "1";
            using var process = Process.Start(start);
            Assert.NotNull(process);
            Assert.True(process!.WaitForExit(180000));
            Assert.Equal(0, process.ExitCode);
            Assert.True(File.Exists(Path.Combine(source, "note.txt")));
            var image = Path.Combine(shots, "after-clean.png");
            Assert.True(File.Exists(image));
            var saved = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "ui-1.1.11");
            Directory.CreateDirectory(saved);
            File.Copy(image, Path.Combine(saved, "partial-complete.png"), true);
            return File.ReadAllText(Path.Combine(shots, "exercise-log.txt"));
        });
    }

    [Fact]
    public void T127_archive_name_alone_is_not_a_rule()
    {
        Evidence.Check("T127", "真实进程：测试目录名称包含正式归档用过的文字，但路径不重叠", "可以启动，退出码 0", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N") + "-桌面归档");
            var source = Path.Combine(root, "desktop");
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(source);
            using var process = Start(Exe(), "--automation --data-dir=\"" + data + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\" --hold-ms=800");
            Assert.True(process.WaitForExit(20000));
            Assert.Equal(0, process.ExitCode);
            return "目录名本身没有被当成正式归档";
        });
    }

    private static string MutateCrossVolume(string name, Action<string> mutate)
    {
        var area = WorkArea.TryCreateCrossVolume();
        if (area == null)
            return "未执行：没有第二块可写卷";
        using (area)
        {
            var path = WorkArea.WriteFile(area.Source, name + ".txt", "payload-" + name);
            var result = area.Execute(area.Preview(), new SafeMoveHooks { BeforeDeleteEntry = mutate });
            var item = Probe.One(result, name + ".txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.True(File.Exists(path));
            Assert.Contains(name + ".txt", item.Remark);
            return item.StatusText + " " + item.Remark;
        }
    }

    private static string FindDest(string source)
    {
        var name = Path.GetFileName(source);
        var root = Path.GetPathRoot(source);
        foreach (var drive in DriveInfo.GetDrives().Where(item => item.IsReady && item.DriveType == DriveType.Fixed))
        {
            if (string.Equals(drive.RootDirectory.FullName, root, StringComparison.OrdinalIgnoreCase))
                continue;
            var parent = Path.Combine(drive.RootDirectory.FullName, "_dfo_tests");
            if (!Directory.Exists(parent))
                continue;
            var found = Directory.EnumerateFiles(parent, name, SearchOption.AllDirectories)
                .FirstOrDefault(file => !file.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase));
            if (found != null)
                return found;
        }

        throw new InvalidOperationException("没有找到已提交的目标：" + name);
    }

    private static AutoCleanScheduler Scheduler(Func<AppSetting, CancellationToken, Task<AutoRunResult>> execute, out string state)
    {
        var dir = TempDir();
        state = Path.Combine(dir, "scheduler-state.json");
        var service = new SettingService(Path.Combine(dir, "settings.json"));
        service.Save(new AppSetting
        {
            EnableAutoClean = true,
            ArchiveRootPath = Path.Combine(dir, "archive"),
            AutoCleanIntervalMinutes = 120,
            WhiteListNames = new List<string>()
        });
        return new AutoCleanScheduler(service, execute, statePath: state);
    }

    private static string MoveCross(WorkArea area, string name, int megabytes, int parts, bool undo)
    {
        var sourceRoot = new DriveInfo(Path.GetPathRoot(area.Source)!);
        var targetRoot = new DriveInfo(Path.GetPathRoot(area.Archive)!);
        var bytes = (long)megabytes * 1024 * 1024;
        if (sourceRoot.AvailableFreeSpace < bytes + 1024L * 1024 * 1024 || targetRoot.AvailableFreeSpace < bytes + 1024L * 1024 * 1024)
            return name + " 未执行：可用空间不足，来源 " + sourceRoot.AvailableFreeSpace + "，目标 " + targetRoot.AvailableFreeSpace;

        var folder = Path.Combine(area.Source, name);
        Directory.CreateDirectory(folder);
        var chunk = megabytes / parts;
        for (var i = 0; i < parts; i++)
            WriteMegabytes(Path.Combine(folder, "part" + i + ".bin"), chunk);
        var preview = area.Preview();
        var item = Probe.One(preview, name);
        if (item.StatusCode == ItemStatus.NeedsFullScan)
            area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
        var marks = new Dictionary<string, long>(StringComparer.Ordinal);
        var watch = Stopwatch.StartNew();
        var progress = new Progress<MoveProgressInfo>(info =>
        {
            if (!marks.ContainsKey(info.Stage))
                marks[info.Stage] = watch.ElapsedMilliseconds;
        });
        var result = area.Service.Execute(new ExecuteRequest
        {
            Items = preview.Items.Select(entry => entry.Clone()).ToList(),
            Setting = area.Setting.Clone(),
            SourceRoot = area.Source,
            PreviewSignature = preview.Signature,
            PreviewValid = true,
            Mode = CleanMode.Manual
        }, progress, CancellationToken.None);
        watch.Stop();
        var done = Probe.One(result, name);
        Assert.Equal(ItemStatus.Success, done.StatusCode);
        var copy = Mark(marks, "Copying");
        var verify = Mark(marks, "Verifying");
        var delete = Mark(marks, "CleaningSource");
        var line = name + " 文件数 " + done.FileCount + " 字节 " + done.SizeBytes
                   + " 复制起点 " + copy + " ms 校验起点 " + verify + " ms 删除起点 " + delete
                   + " ms 总耗时 " + watch.ElapsedMilliseconds + " ms 哈希 " + done.ContentHash
                   + " 来源卷 " + area.SourceVolume + " 目标卷 " + area.TargetVolume;
        if (undo)
        {
            var restored = area.History.Undo(result.BatchFilePath, null, CancellationToken.None);
            line += " 撤销=" + restored.Message;
            Assert.True(Directory.Exists(folder));
        }

        return line;
    }

    private static string MoveMany(WorkArea area, string name, int count, int bytesEach)
    {
        var sourceRoot = new DriveInfo(Path.GetPathRoot(area.Source)!);
        var targetRoot = new DriveInfo(Path.GetPathRoot(area.Archive)!);
        var bytes = (long)count * bytesEach;
        if (sourceRoot.AvailableFreeSpace < bytes + 1024L * 1024 * 1024 || targetRoot.AvailableFreeSpace < bytes + 1024L * 1024 * 1024)
            return name + " 未执行：可用空间不足";
        var folder = Path.Combine(area.Source, name);
        Directory.CreateDirectory(folder);
        var buffer = new byte[bytesEach];
        for (var i = 0; i < count; i++)
        {
            buffer[0] = (byte)i;
            File.WriteAllBytes(Path.Combine(folder, "f" + i.ToString("00000") + ".txt"), buffer);
        }

        var preview = area.Preview();
        var item = Probe.One(preview, name);
        if (item.StatusCode == ItemStatus.NeedsFullScan)
            area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
        var marks = new Dictionary<string, long>(StringComparer.Ordinal);
        var watch = Stopwatch.StartNew();
        var progress = new Progress<MoveProgressInfo>(info =>
        {
            if (!marks.ContainsKey(info.Stage))
                marks[info.Stage] = watch.ElapsedMilliseconds;
        });
        var result = area.Service.Execute(new ExecuteRequest
        {
            Items = preview.Items.Select(entry => entry.Clone()).ToList(),
            Setting = area.Setting.Clone(),
            SourceRoot = area.Source,
            PreviewSignature = preview.Signature,
            PreviewValid = true,
            Mode = CleanMode.Manual
        }, progress, CancellationToken.None);
        watch.Stop();
        var done = Probe.One(result, name);
        Assert.Equal(ItemStatus.Success, done.StatusCode);
        return name + " 文件数 " + done.FileCount + " 字节 " + done.SizeBytes
               + " 复制起点 " + Mark(marks, "Copying") + " ms 校验起点 " + Mark(marks, "Verifying")
               + " ms 删除起点 " + Mark(marks, "CleaningSource") + " ms 总耗时 " + watch.ElapsedMilliseconds
               + " ms 哈希 " + done.ContentHash;
    }

    private static string CancelAt(WorkArea area, string stage)
    {
        var folder = Path.Combine(area.Source, "cancel-" + stage);
        Directory.CreateDirectory(folder);
        WriteMegabytes(Path.Combine(folder, "data.bin"), stage == "Copying" ? 32 : 8);
        if (stage == "Copying")
            Environment.SetEnvironmentVariable("DFO_TEST_COPY_DELAY_MS", "30");
        var preview = area.Preview();
        var item = Probe.One(preview, Path.GetFileName(folder));
        if (item.StatusCode == ItemStatus.NeedsFullScan)
            area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
        using var cts = new CancellationTokenSource();
        var progress = new Progress<MoveProgressInfo>(info =>
        {
            if (info.Stage == stage)
                cts.Cancel();
        });
        ExecuteResult result;
        try
        {
            result = area.Service.Execute(new ExecuteRequest
            {
                Items = preview.Items.Select(entry => entry.Clone()).ToList(),
                Setting = area.Setting.Clone(),
                SourceRoot = area.Source,
                PreviewSignature = preview.Signature,
                PreviewValid = true,
                Mode = CleanMode.Manual
            }, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return stage + " 取消：操作已中止，源目录存在=" + Directory.Exists(folder);
        }
        finally
        {
            if (stage == "Copying")
                Environment.SetEnvironmentVariable("DFO_TEST_COPY_DELAY_MS", null);
        }

        var done = Probe.One(result, Path.GetFileName(folder));
        Assert.NotEqual(ItemStatus.Success, done.StatusCode);
        return stage + " 结果 " + done.StatusText + " " + done.Remark + " 源存在=" + Directory.Exists(folder);
    }

    private static string LookupTiming()
    {
        var rows = Enumerable.Range(0, 4000).Select(index => index.ToString("0000")).ToList();
        var oldWatch = Stopwatch.StartNew();
        foreach (var row in rows)
            _ = rows.FirstOrDefault(item => item == row);
        oldWatch.Stop();
        var index = rows.ToDictionary(item => item, StringComparer.Ordinal);
        var now = Stopwatch.StartNew();
        foreach (var row in rows)
            index.TryGetValue(row, out _);
        now.Stop();
        return "快照查找 4000 项，线性 " + oldWatch.ElapsedMilliseconds + " ms，字典 " + now.ElapsedMilliseconds + " ms";
    }

    private static long Mark(Dictionary<string, long> marks, string stage) => marks.TryGetValue(stage, out var value) ? value : -1;

    private static void WriteMegabytes(string path, int megabytes)
    {
        var buffer = new byte[1024 * 1024];
        for (var i = 0; i < buffer.Length; i++)
            buffer[i] = (byte)i;
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        for (var i = 0; i < megabytes; i++)
        {
            buffer[0] = (byte)i;
            stream.Write(buffer, 0, buffer.Length);
        }

        stream.Flush(true);
    }

    private static string? CrossArchive(string root)
    {
        var area = WorkArea.TryCreateCrossVolume();
        if (area == null)
            return null;
        var archive = area.Archive;
        area.Dispose();
        Directory.CreateDirectory(archive);
        _ = root;
        return archive;
    }

    private static string? ReadFormalArchive()
    {
        var file = Path.Combine(Evidence.RepoRoot(), "DesktopFileOrganizer", "bin", "Debug", "net8.0-windows", "Config", "settings.json");
        if (!File.Exists(file))
            return null;
        return JsonHelper.Deserialize<AppSetting>(File.ReadAllText(file))?.ArchiveRootPath;
    }

    private static void WritePerformance(List<string> lines)
    {
        var path = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "Performance-1.1.11-cross.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }

    private static string TempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
        WorkArea.Guard(path);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string MutexName() => @"Local\DfoTest" + Guid.NewGuid().ToString("N");

    private static string Exe()
    {
        var path = Path.Combine(Evidence.RepoRoot(), "DesktopFileOrganizer", "bin", "Debug", "net8.0-windows", "DesktopFileOrganizer.exe");
        Assert.True(File.Exists(path), path);
        return path;
    }

    private static Process Start(string exe, string args)
    {
        return Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!
        })!;
    }
}
