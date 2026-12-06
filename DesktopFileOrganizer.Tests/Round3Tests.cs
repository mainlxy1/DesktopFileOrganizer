using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace DesktopFileOrganizer.Tests;

public class Round3Tests
{
    [Fact]
    public void T91_same_identity_content_change_blocks_delete()
    {
        Probe.Cross("T91", "跨卷复制后，在删除前原位改写相同长度并恢复修改时间", "源文件保留且内容已变，目标仍是复制时的内容", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "same-id.txt", new string('A', 4096));
            var original = File.ReadAllBytes(path);
            var stamp = File.GetLastWriteTimeUtc(path);
            var identity = NativeFileSystem.TryGetIdentity(path);
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteEntry = current =>
                {
                    if (!current.Equals(path, StringComparison.OrdinalIgnoreCase))
                        return;
                    var bytes = File.ReadAllBytes(current);
                    bytes[0] ^= 0x5A;
                    File.WriteAllBytes(current, bytes);
                    File.SetLastWriteTimeUtc(current, stamp);
                }
            });
            var item = Probe.One(result, "same-id.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.True(File.Exists(path));
            Assert.Equal(identity, NativeFileSystem.TryGetIdentity(path));
            Assert.Equal(original.Length, new FileInfo(path).Length);
            Assert.NotEqual(original, File.ReadAllBytes(path));
            Assert.Equal(original, File.ReadAllBytes(item.TargetPath));
            return item.Remark;
        });
    }

    [Fact]
    public void T92_destination_content_change_blocks_delete()
    {
        Probe.Cross("T92", "跨卷提交后、删除源之前改写目标且保持长度", "停止删除源文件，目标保留被改写后的内容", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "dest-changed.txt", new string('B', 4096));
            var original = File.ReadAllBytes(path);
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteEntry = current =>
                {
                    if (!current.Equals(path, StringComparison.OrdinalIgnoreCase))
                        return;
                    var dest = OfficialCopy(area.Archive, "dest-changed.txt");
                    var bytes = File.ReadAllBytes(dest);
                    bytes[10] ^= 0x11;
                    File.WriteAllBytes(dest, bytes);
                }
            });
            var item = Probe.One(result, "dest-changed.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.NotEqual(original, File.ReadAllBytes(item.TargetPath));
            return item.Remark;
        });
    }

    [Fact]
    public void T93_destination_replacement_blocks_delete()
    {
        Probe.Cross("T93", "跨卷提交后删除并重建目标文件，使身份变化", "源文件保留，不把新目标当成已校验副本", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "dest-replaced.txt", new string('C', 2048));
            var original = File.ReadAllBytes(path);
            NativeFileSystem.FileIdentity? before = null;
            NativeFileSystem.FileIdentity? after = null;
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteEntry = current =>
                {
                    if (!current.Equals(path, StringComparison.OrdinalIgnoreCase))
                        return;
                    var dest = OfficialCopy(area.Archive, "dest-replaced.txt");
                    before = NativeFileSystem.TryGetIdentity(dest);
                    var bytes = File.ReadAllBytes(dest);
                    File.Delete(dest);
                    File.WriteAllBytes(dest, bytes);
                    after = NativeFileSystem.TryGetIdentity(dest);
                }
            });
            var item = Probe.One(result, "dest-replaced.txt");
            Assert.NotEqual(before, after);
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.True(File.Exists(item.TargetPath));
            return "替换前身份 " + before?.ToString() + "，替换后 " + after?.ToString() + "，" + item.Remark;
        });
    }

    [Fact]
    public void T94_open_handle_blocks_delete()
    {
        Probe.Cross("T94", "删除前用写入句柄占用源文件", "无法取得独占句柄时保留源文件", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "held.txt", "held-body");
            FileStream? held = null;
            try
            {
                var result = area.Execute(area.Preview(), new SafeMoveHooks
                {
                    BeforeDeleteEntry = current =>
                    {
                        if (current.Equals(path, StringComparison.OrdinalIgnoreCase))
                            held = new FileStream(current, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                    }
                });
                var item = Probe.One(result, "held.txt");
                Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
                held?.Dispose();
                held = null;
                Assert.Equal("held-body", File.ReadAllText(path));
                Assert.True(File.Exists(item.TargetPath));
                return item.Remark;
            }
            finally
            {
                held?.Dispose();
            }
        });
    }

    [Fact]
    public void T95_partial_source_directory_keeps_staging()
    {
        Evidence.Check("T95", "恢复检查时源目录只剩一部分文件", "临时副本保留，并提示可能仍有唯一数据", () =>
        {
            using var area = WorkArea.Create();
            var source = Path.Combine(area.Source, "box");
            WorkArea.WriteFile(source, "a.txt", "aaa");
            WorkArea.WriteFile(source, "b.txt", "bbb");
            var staging = Path.Combine(area.Archive, ".dfo-staging", "manual", "box");
            CopyDirectory(source, staging);
            var hash = new SafeMoveService().ComputeContentHash(staging, true);
            File.Delete(Path.Combine(source, "b.txt"));
            WriteJournal(area, source, Path.Combine(area.Archive, "final-box"), staging, hash);
            var finding = area.History.InspectRecovery().Single(x => x.Source.Equals(source, StringComparison.OrdinalIgnoreCase));
            Assert.False(finding.CanDeleteStaging);
            LegacyDisplay.Contains(finding.Message, "唯一数据");
            Assert.Equal(0, area.History.CleanupUncommittedStaging(new[] { finding }));
            Assert.Equal("bbb", File.ReadAllText(Path.Combine(staging, "b.txt")));
            Assert.False(File.Exists(Path.Combine(source, "b.txt")));
            return finding.Message;
        });
    }

    [Fact]
    public void T96_replaced_source_keeps_staging()
    {
        Evidence.Check("T96", "源路径仍在，但内容已被其他程序替换", "不因为路径存在就删除临时副本", () =>
        {
            using var area = WorkArea.Create();
            var source = WorkArea.WriteFile(area.Source, "only.txt", "original");
            var staging = Path.Combine(area.Archive, ".dfo-staging", "manual", "only.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(staging)!);
            File.Copy(source, staging);
            var hash = new SafeMoveService().ComputeContentHash(staging, false);
            File.WriteAllText(source, "ORIGINAL");
            WriteJournal(area, source, Path.Combine(area.Archive, "final-only.txt"), staging, hash);
            var finding = area.History.InspectRecovery().Single(x => x.Source.Equals(source, StringComparison.OrdinalIgnoreCase));
            Assert.False(finding.CanDeleteStaging);
            Assert.Equal(0, area.History.CleanupUncommittedStaging(new[] { finding }));
            Assert.Equal("original", File.ReadAllText(staging));
            Assert.Equal("ORIGINAL", File.ReadAllText(source));
            return finding.Message;
        });
    }

    [Fact]
    public void T97_deep_folder_moves_after_full_scan()
    {
        Evidence.Check("T97", "超过快速扫描深度的普通目录先完整扫描再移动", "快速扫描要求完整扫描；完整扫描通过后文件夹被移动", () =>
        {
            using var area = WorkArea.Create();
            var folder = Path.Combine(area.Source, "deep-notes");
            var leaf = Nest(folder, 8);
            File.WriteAllText(Path.Combine(leaf, "note.txt"), "deep");
            var preview = area.Preview();
            var item = Probe.One(preview, "deep-notes");
            Assert.Equal(ItemStatus.NeedsFullScan, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "需要先检查这个大文件夹");
            area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
            Assert.Equal(ItemStatus.PendingMove, item.StatusCode);
            Assert.True(item.FullScanAccepted);
            var result = area.Execute(preview);
            var moved = Probe.One(result, "deep-notes");
            Assert.Equal(ItemStatus.Success, moved.StatusCode);
            Assert.False(Directory.Exists(folder));
            Assert.Contains("note.txt", Directory.EnumerateFiles(area.Archive, "note.txt", SearchOption.AllDirectories).First());
            return moved.Remark;
        });
    }

    [Fact]
    public void T98_many_files_move_after_full_scan()
    {
        Evidence.Check("T98", "401 个普通文件的目录超过快速清单预算", "不永久禁止；完整扫描后可以移动", () =>
        {
            using var area = WorkArea.Create();
            var folder = Path.Combine(area.Source, "many-notes");
            Directory.CreateDirectory(folder);
            for (var i = 0; i < 401; i++)
                File.WriteAllText(Path.Combine(folder, "n" + i.ToString("000") + ".txt"), "n" + i);
            var preview = area.Preview();
            var item = Probe.One(preview, "many-notes");
            Assert.Equal(ItemStatus.NeedsFullScan, item.StatusCode);
            area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
            Assert.Equal(ItemStatus.PendingMove, item.StatusCode);
            var result = area.Execute(preview);
            Assert.Equal(ItemStatus.Success, Probe.One(result, "many-notes").StatusCode);
            Assert.False(Directory.Exists(folder));
            return "401 个文件已移动";
        });
    }

    [Fact]
    public void T99_deep_project_marker_stays_protected()
    {
        Evidence.Check("T99", "开发目录标记放在快速扫描看不到的深层", "完整扫描识别后保护，不移动", () =>
        {
            using var area = WorkArea.Create();
            var folder = Path.Combine(area.Source, "looks-plain");
            var leaf = Nest(folder, 8);
            Directory.CreateDirectory(Path.Combine(leaf, ".git"));
            File.WriteAllText(Path.Combine(leaf, "readme.txt"), "code");
            var preview = area.Preview();
            var item = Probe.One(preview, "looks-plain");
            Assert.Equal(ItemStatus.NeedsFullScan, item.StatusCode);
            area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
            Assert.Equal(ItemStatus.Protected, item.StatusCode);
            Assert.Contains(".git", item.Remark);
            var result = area.Execute(preview);
            Assert.True(Directory.Exists(folder));
            Assert.Equal(ItemStatus.Protected, Probe.One(result, "looks-plain").StatusCode);
            return item.Remark;
        });
    }

    [Fact]
    public void T100_deep_junction_stays_protected()
    {
        Evidence.Check("T100", "联接点放在快速扫描看不到的深层", "完整扫描发现后保护，不跟随联接点", () =>
        {
            using var area = WorkArea.Create();
            var folder = Path.Combine(area.Source, "with-link");
            var leaf = Nest(folder, 8);
            var outside = Path.Combine(area.Logs, "outside-target");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
            var link = Path.Combine(leaf, "jump");
            Assert.True(WorkArea.Link("mklink /J \"" + link + "\" \"" + outside + "\"", out var output), output);
            var preview = area.Preview();
            var item = Probe.One(preview, "with-link");
            Assert.Equal(ItemStatus.NeedsFullScan, item.StatusCode);
            area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
            Assert.Equal(ItemStatus.Protected, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "联接点");
            area.Execute(preview);
            Assert.True(Directory.Exists(folder));
            Assert.Equal("secret", File.ReadAllText(Path.Combine(outside, "secret.txt")));
            Assert.True(!Directory.Exists(area.Archive) || !Directory.EnumerateFiles(area.Archive, "secret.txt", SearchOption.AllDirectories).Any());
            return item.Remark;
        });
    }

    [Fact]
    public void T101_cancelled_full_scan_does_not_allow_move()
    {
        Evidence.Check("T101", "完整扫描过程中取消", "文件夹保持需要完整扫描，文件留在原位", () =>
        {
            using var area = WorkArea.Create();
            var folder = Path.Combine(area.Source, "cancel-scan");
            Directory.CreateDirectory(folder);
            for (var i = 0; i < 401; i++)
                File.WriteAllText(Path.Combine(folder, "f" + i + ".txt"), "x");
            var preview = area.Preview();
            var item = Probe.One(preview, "cancel-scan");
            Assert.Equal(ItemStatus.NeedsFullScan, item.StatusCode);
            using var cts = new CancellationTokenSource();
            var progress = new Progress<int>(count =>
            {
                if (count >= 8)
                    cts.Cancel();
            });
            Assert.Throws<OperationCanceledException>(() => area.Service.ApplyFullScan(item, area.Setting, cts.Token, progress));
            Assert.Equal(ItemStatus.NeedsFullScan, item.StatusCode);
            Assert.False(item.FullScanAccepted);
            var result = area.Execute(preview);
            Assert.True(Directory.Exists(folder));
            Assert.Equal(401, Directory.GetFiles(folder).Length);
            Assert.Equal(ItemStatus.NeedsFullScan, Probe.One(result, "cancel-scan").StatusCode);
            return "取消后仍不可移动";
        });
    }

    [Fact]
    public void T102_large_ordinary_folders_move_after_scan()
    {
        Evidence.Check("T102", "50MB、100MB，以及空间允许时的 500MB 和 1GB 普通目录", "完整扫描通过后同卷移动；空间不足的体积明确未执行", () =>
        {
            using var area = WorkArea.Create();
            var free = new DriveInfo(Path.GetPathRoot(area.Source)!).AvailableFreeSpace;
            var notes = new List<string>();
            notes.Add(MoveSized(area, "docs-50", 50, oneFile: true));
            notes.Add(MoveSized(area, "photos-100", 100, oneFile: false));
            if (free > 900L * 1024 * 1024)
                notes.Add(MoveSized(area, "docs-500", 500, oneFile: false));
            else
                notes.Add("500MB 未执行：可用空间 " + free);
            if (free > 1600L * 1024 * 1024)
                notes.Add(MoveSized(area, "docs-1000", 1000, oneFile: true));
            else
                notes.Add("1GB 未执行：可用空间 " + free);
            return string.Join("；", notes);
        });
    }

    [Fact]
    public void T103_activity_grace_follows_last_action()
    {
        Evidence.Check("T103", "自动化：最后一次操作、确认窗口和时钟变化", "操作会延长宽限；确认窗口阻止自动整理；鼠标移动没有对应入口", () =>
        {
            var main = File.ReadAllText(Path.Combine(Evidence.RepoRoot(), "DesktopFileOrganizer", "Forms", "FrmMain.cs"));
            Assert.DoesNotContain("MouseMove", main);
            var dir = TempDir();
            var service = new SettingService(Path.Combine(dir, "settings.json"));
            service.Save(new AppSetting
            {
                EnableAutoClean = true,
                ArchiveRootPath = Path.Combine(dir, "archive"),
                AutoCleanIntervalMinutes = 120,
                IgnoreRecentModifiedMinutes = 0,
                WhiteListNames = new List<string>()
            });
            var calls = 0;
            var scheduler = new AutoCleanScheduler(service, (_, _) =>
            {
                calls++;
                return Task.FromResult(AutoRunResult.Ok());
            })
            {
                PreviewGrace = TimeSpan.FromSeconds(30)
            };
            try
            {
                scheduler.ManualPreviewActive = true;
                scheduler.LastInteraction = DateTime.Now.AddMinutes(-5);
                scheduler.NoteInteraction();
                var active = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                LegacyDisplay.Contains(active, "剩余空闲");
                Assert.Equal(0, calls);
                scheduler.SetActivity(AppActivity.UserPrompt);
                var prompt = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                LegacyDisplay.Contains(prompt, "确认");
                Assert.Equal(0, calls);
                scheduler.ManualPreviewActive = true;
                scheduler.LastInteraction = DateTime.Now.AddMinutes(20);
                var backward = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                LegacyDisplay.Contains(backward, "剩余空闲");
                scheduler.LastInteraction = DateTime.Now.AddHours(-2);
                var forward = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                Assert.Equal(1, calls);
                LegacyDisplay.DoesNotContain(forward, "剩余空闲");
                return "宽限文本：" + active + "；时钟前跳后执行：" + forward + "。未做真实系统休眠。";
            }
            finally
            {
                scheduler.Dispose();
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T104_saved_settings_survive_restart()
    {
        Evidence.Check("T104", "真实界面保存设置后关闭，再用发布前的程序导出设置", "间隔、白名单和自动整理开关与保存结果一致", () =>
        {
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            var config = Path.Combine(root, "config");
            var logs = Path.Combine(root, "logs");
            var shots = Path.Combine(root, "shots");
            var dump = Path.Combine(root, "dump.json");
            Directory.CreateDirectory(source);
            WorkArea.WriteFile(source, "note.txt", "note");
            WorkArea.WriteFile(source, "keep.lnk", "link");
            WriteSettings(config, Path.Combine(root, "archive"), 120, false, new List<string>(), recentMinutes: 0);
            var args = "--automation --exercise-ui=\"" + shots + "\" --exercise-save --config-dir=\"" + config + "\" --logs-dir=\"" + logs + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\"";
            using (var process = Start(Exe(), args))
            {
                Assert.True(process.WaitForExit(180000), "保存设置的界面进程没有退出");
                var error = Path.Combine(shots, "exercise-error.txt");
                Assert.False(File.Exists(error), File.Exists(error) ? File.ReadAllText(error) : string.Empty);
                Assert.Equal(0, process.ExitCode);
            }

            var saved = new SettingService(Path.Combine(config, "settings.json")).Load();
            Assert.False(saved.IsCorrupt);
            Assert.Equal(45, saved.Setting.AutoCleanIntervalMinutes);
            Assert.Contains("exercise-whitelist", saved.Setting.WhiteListNames);
            Assert.False(saved.Setting.EnableAutoClean);
            using (var process = Start(Exe(), "--automation --dump-settings=\"" + dump + "\" --config-dir=\"" + config + "\" --logs-dir=\"" + logs + "\" --mutex-name=\"" + MutexName() + "\""))
            {
                Assert.True(process.WaitForExit(20000));
                Assert.Equal(0, process.ExitCode);
            }

            var dumped = new SettingService(dump).Load();
            Assert.Equal(45, dumped.Setting.AutoCleanIntervalMinutes);
            Assert.Contains("exercise-whitelist", dumped.Setting.WhiteListNames);
            Assert.False(dumped.Setting.EnableAutoClean);
            Assert.Contains(L.Format("Phrase.SourceExistsAfterUndo", true).Trim(), File.ReadAllText(Path.Combine(shots, "exercise-log.txt")), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(shots, "confirm-undo.png")));
            return "间隔 45，白名单已恢复，自动整理关闭";
        });
    }

    [Fact]
    public void T105_failed_save_is_not_reported_as_success()
    {
        Evidence.Check("T105", "把配置文件设为只读后点击保存", "不关闭为成功，磁盘内容不变", () =>
        {
            var dir = TempDir();
            var path = Path.Combine(dir, "settings.json");
            var service = new SettingService(path);
            service.Save(new AppSetting
            {
                ArchiveRootPath = Path.Combine(Path.GetDirectoryName(dir)!, "archive-" + Path.GetFileName(dir)),
                EnableAutoClean = false,
                AutoCleanIntervalMinutes = 120,
                IgnoreRecentModifiedMinutes = 30,
                WhiteListNames = new List<string>()
            });
            var before = Evidence.Sha256(path);
            Exception? error = null;
            string actual = string.Empty;
            var done = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                try
                {
                    var form = new DesktopFileOrganizer.Forms.FrmSettings(service.Load().Setting, service, new AutoStartService(runKeyPath: IsolatedRunKey()), dir);
                    form.InteractiveErrors = false;
                    form.CreateControl();
                    File.SetAttributes(path, FileAttributes.ReadOnly);
                    form.GetType().GetMethod("PrepareExerciseValues")!.Invoke(form, new object[] { 15, "不会写入" });
                    form.SaveForTest();
                    actual = "结果=" + form.DialogResult + " 已保存对象=" + (form.SavedSetting == null ? "无" : "有") + " 错误=" + form.ErrorText;
                    LegacyDisplay.Contains(form.ErrorText, "保存失败");
                    Assert.NotEqual(DialogResult.OK, form.DialogResult);
                    Assert.Null(form.SavedSetting);
                    form.Dispose();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    done.Set();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(done.Wait(20000), "保存失败测试没有结束");
            if (error != null)
                throw error;
            Assert.Equal(before, Evidence.Sha256(path));
            return actual;
        });
    }

    [Fact]
    public void T106_test_paths_cannot_overlap_real_locations()
    {
        Evidence.Check("T106", "真实进程：隔离目录指向真实桌面和正式归档字样", "退出码为 4，不创建该目录，正式用户目录不变", () =>
        {
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer");
            var before = Snapshot(profile);
            var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "dfo-must-not-create-" + Guid.NewGuid().ToString("N"));
            using (var process = Start(Exe(), "--automation --data-dir=\"" + desktop + "\" --source=\"" + desktop + "\" --mutex-name=\"" + MutexName() + "\""))
            {
                Assert.True(process.WaitForExit(15000));
                Assert.Equal(4, process.ExitCode);
            }

            Assert.False(Directory.Exists(desktop));
            var archiveName = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N") + "-桌面归档");
            using (var process = Start(Exe(), "--automation --data-dir=\"" + archiveName + "\" --mutex-name=\"" + MutexName() + "\""))
            {
                Assert.True(process.WaitForExit(15000));
                Assert.Equal(4, process.ExitCode);
            }

            Assert.False(Directory.Exists(archiveName));
            Assert.Equal(before, Snapshot(profile));
            return "两个重叠路径都被拒绝";
        });
    }

    [Fact]
    public void T107_release_rejects_crash_driver()
    {
        var publish = Path.Combine(Evidence.RepoRoot(), "DesktopFileOrganizer", "bin", "Publish", "v1.1.11", "DesktopFileOrganizer.exe");
        if (!File.Exists(publish))
        {
            Evidence.Skip("T107", "正式发布 EXE 传入崩溃阶段", "退出码为 4，不执行故障注入", "v1.1.11 发布目录还不存在");
            return;
        }

        Evidence.Check("T107", "正式发布 EXE 传入崩溃阶段", "退出码为 4，源文件不动，正式用户目录不变", () =>
        {
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            Directory.CreateDirectory(source);
            var file = WorkArea.WriteFile(source, "crash.txt", "keep");
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer");
            var before = Snapshot(profile);
            var args = "--automation --crash-stage=before-commit --crash-file=\"" + file + "\" --data-dir=\"" + Path.Combine(root, "data") + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\"";
            using var process = Start(publish, args);
            Assert.True(process.WaitForExit(15000));
            Assert.Equal(4, process.ExitCode);
            Assert.Equal("keep", File.ReadAllText(file));
            Assert.Equal(before, Snapshot(profile));
            return "发布程序拒绝故障注入";
        });
    }

    [Fact]
    public void T108_autostart_test_does_not_touch_real_run_key()
    {
        Evidence.Check("T108", "向隔离注册表位置写入并清除开机启动", "真实 Run 键的 DesktopFileOrganizer 值不变", () =>
        {
            object? before;
            using (var real = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                before = real?.GetValue("DesktopFileOrganizer");
            var key = IsolatedRunKey();
            try
            {
                var service = new AutoStartService(Exe(), key);
                service.SetAutoStart(true);
                using (var created = Registry.CurrentUser.OpenSubKey(key, false))
                    Assert.Contains("DesktopFileOrganizer.exe", created?.GetValue("DesktopFileOrganizer") as string);
                service.SetAutoStart(false);
                using (var created = Registry.CurrentUser.OpenSubKey(key, false))
                    Assert.Null(created?.GetValue("DesktopFileOrganizer"));
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(key, false);
            }

            object? after;
            using (var real = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                after = real?.GetValue("DesktopFileOrganizer");
            Assert.Equal(before, after);
            return "真实开机启动值保持 " + (before ?? "空");
        });
    }

    [Fact]
    public void T109_realistic_sizes_and_cancel()
    {
        Evidence.Check("T109", "隔离目录中的混合文件扫描、大目录和校验取消", "记录实际耗时；取消发生在提交之前，源文件和已写出的临时副本都保留", () =>
        {
            var lines = new List<string>();
            using (var area = WorkArea.Create())
            {
                lines.Add(TimePreview(area, "100 个混合文件", 100, 32 * 1024));
                lines.Add(TimePreview(area, "1000 个混合文件", 1000, 8 * 1024));
                lines.Add(TimePreview(area, "10000 个小文件", 10000, 1024));
            }

            var cross = WorkArea.TryCreateCrossVolume();
            if (cross == null)
            {
                lines.Add("校验中取消未执行：没有第二块可写卷");
            }
            else
            {
                using (cross)
                {
                    var folder = Path.Combine(cross.Source, "verify-cancel");
                    Directory.CreateDirectory(folder);
                    WriteMegabytes(Path.Combine(folder, "body.bin"), 8);
                    var preview = cross.Preview();
                    var item = Probe.One(preview, "verify-cancel");
                    if (item.StatusCode == ItemStatus.NeedsFullScan)
                        cross.Service.ApplyFullScan(item, cross.Setting, CancellationToken.None, null);
                    using var cts = new CancellationTokenSource();
                    var progress = new Progress<MoveProgressInfo>(info =>
                    {
                        if (info.StageCode == MoveStage.Verifying)
                            cts.Cancel();
                    });
                    var request = new ExecuteRequest
                    {
                        Items = preview.Items.Select(x => x.Clone()).ToList(),
                        Setting = cross.Setting.Clone(),
                        SourceRoot = cross.Source,
                        PreviewSignature = preview.Signature,
                        PreviewValid = true,
                        Mode = CleanMode.Manual
                    };
                    var result = cross.Service.Execute(request, progress, cts.Token);
                    var moved = Probe.One(result, "verify-cancel");
                    Assert.Equal(ItemStatus.Cancelled, moved.StatusCode);
                    Assert.True(Directory.Exists(folder));
                    LegacyDisplay.Contains(moved.Remark, "已保留");
                    var copies = Directory.EnumerateFiles(cross.Archive, "body.bin", SearchOption.AllDirectories).ToList();
                    Assert.NotEmpty(copies);
                    Assert.All(copies, file => Assert.Contains(".dfo-staging", file, StringComparison.OrdinalIgnoreCase));
                    lines.Add("校验开始时取消，源目录仍在，正式目标不存在，临时副本保留");
                }
            }

            var report = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "Performance-1.1.2.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(report)!);
            File.WriteAllText(report, string.Join(Environment.NewLine, lines));
            return string.Join("；", lines);
        });
    }

    private static string MoveSized(WorkArea area, string name, int megabytes, bool oneFile)
    {
        var folder = Path.Combine(area.Source, name);
        Directory.CreateDirectory(folder);
        var watch = Stopwatch.StartNew();
        if (oneFile)
            WriteMegabytes(Path.Combine(folder, "data.bin"), megabytes);
        else
        {
            var parts = 4;
            for (var i = 0; i < parts; i++)
                WriteMegabytes(Path.Combine(folder, "img" + i + ".jpg"), megabytes / parts);
        }

        var written = watch.ElapsedMilliseconds;
        var preview = area.Preview();
        var item = Probe.One(preview, name);
        Assert.Equal(ItemStatus.NeedsFullScan, item.StatusCode);
        var scan = Stopwatch.StartNew();
        area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
        scan.Stop();
        Assert.Equal(ItemStatus.PendingMove, item.StatusCode);
        var move = Stopwatch.StartNew();
        var result = area.Execute(preview);
        move.Stop();
        var done = Probe.One(result, name);
        Assert.Equal(ItemStatus.Success, done.StatusCode);
        Assert.False(Directory.Exists(folder));
        return name + " 写入 " + written + " ms，扫描 " + scan.ElapsedMilliseconds + " ms，移动 " + move.ElapsedMilliseconds + " ms";
    }

    private static string TimePreview(WorkArea area, string title, int count, int bytesEach)
    {
        for (var i = 0; i < count; i++)
        {
            var extension = new[] { ".pdf", ".xlsx", ".docx", ".jpg", ".png", ".zip", ".txt" }[i % 7];
            var path = Path.Combine(area.Source, "m" + i + extension);
            WriteBytes(path, bytesEach, (byte)(i % 251));
        }

        var process = Process.GetCurrentProcess();
        var handles = process.HandleCount;
        var memory = process.WorkingSet64;
        var cpu = process.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        var preview = area.Preview();
        watch.Stop();
        process.Refresh();
        foreach (var item in preview.Items.Where(x => x.Kind == ItemKind.File).ToList())
            File.Delete(item.SourcePath);
        return title + " 共 " + count + " 个、约 " + (count * (long)bytesEach) + " 字节，扫描 " + watch.ElapsedMilliseconds
               + " ms，CPU " + (process.TotalProcessorTime - cpu).TotalMilliseconds.ToString("0")
               + " ms，工作集 " + memory + " -> " + process.WorkingSet64
               + "，句柄 " + handles + " -> " + process.HandleCount
               + "，项目 " + preview.Items.Count;
    }

    private static void WriteMegabytes(string path, int megabytes)
    {
        var buffer = new byte[1024 * 1024];
        for (var i = 0; i < buffer.Length; i++)
            buffer[i] = (byte)(i * 13);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        for (var i = 0; i < megabytes; i++)
        {
            buffer[0] = (byte)i;
            stream.Write(buffer, 0, buffer.Length);
        }
    }

    private static void WriteBytes(string path, int count, byte seed)
    {
        var buffer = new byte[count];
        for (var i = 0; i < buffer.Length; i++)
            buffer[i] = (byte)(seed + i);
        File.WriteAllBytes(path, buffer);
    }

    private static string Nest(string root, int levels)
    {
        var path = root;
        for (var i = 0; i < levels; i++)
            path = Path.Combine(path, "d" + i);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
    }

    private static void WriteJournal(WorkArea area, string source, string target, string staging, string hash)
    {
        var journal = Path.Combine(area.Logs, "batches", "manual.journal.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        var line = new JournalLine
        {
            Time = DateTime.Now,
            ItemId = "manual",
            Stage = MoveStages.Verified,
            Source = source,
            Target = target,
            Staging = staging,
            ContentHash = hash
        };
        File.WriteAllText(journal, JsonSerializer.Serialize(line, JsonHelper.CompactOptions) + Environment.NewLine);
    }

    private static string OfficialCopy(string archive, string name)
    {
        return Directory.EnumerateFiles(archive, name, SearchOption.AllDirectories)
            .Single(path => !path.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase));
    }

    private static void WriteSettings(string configDirectory, string archive, int interval, bool auto, List<string> whitelist, int recentMinutes = 30)
    {
        Directory.CreateDirectory(configDirectory);
        AtomicFile.WriteAllText(Path.Combine(configDirectory, "settings.json"), JsonHelper.Serialize(new AppSetting
        {
            ConfigVersion = 2,
            ArchiveRootPath = archive,
            EnableAutoClean = auto,
            EnableAutoCleanFolders = false,
            EnableAutoStart = false,
            AutoCleanIntervalMinutes = interval,
            IgnoreRecentModifiedMinutes = recentMinutes,
            WhiteListNames = whitelist
        }));
    }

    private static string IsolatedRunKey() => @"Software\DesktopFileOrganizerTests\" + Guid.NewGuid().ToString("N");

    private static string Snapshot(string path)
    {
        if (!Directory.Exists(path))
            return "missing";
        return string.Join("|", Directory.GetFiles(path, "*", SearchOption.AllDirectories).Select(file => file + ":" + new FileInfo(file).Length + ":" + Evidence.Sha256(file)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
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
