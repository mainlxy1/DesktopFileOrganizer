using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DesktopFileOrganizer.Tests;

public class Round2Tests
{
    private static readonly object ExerciseGate = new();
    private static string? _exerciseDir;
    private static string _exerciseLog = string.Empty;

    [Fact]
    public void T54_cancel_during_cross_volume_copy()
    {
        Probe.Cross("T54", "故障注入：跨卷复制写出第一块数据后取消", "状态为已取消，源文件保留，已写出的临时副本保留", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "cancel.txt", "cancel-me");
            var hash = Evidence.Sha256(path);
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                DuringCopy = _ => throw new OperationCanceledException("复制过程中取消")
            });
            var item = Probe.One(result, "cancel.txt");
            Assert.Equal(ItemStatus.Cancelled, item.StatusCode);
            Assert.Equal(hash, Evidence.Sha256(path));
            LegacyDisplay.Contains(item.Remark, "已保留");
            Assert.True(Directory.Exists(Path.Combine(area.Archive, ".dfo-staging")));
            return item.Remark;
        });
    }

    [Fact]
    public void T55_io_failure_during_copy()
    {
        Probe.Cross("T55", "故障注入：跨卷复制过程中抛出 IO 异常", "移动失败，源文件保留，已写出的临时副本保留", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "io.txt", "io-body");
            var hash = Evidence.Sha256(path);
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                DuringCopy = _ => throw new IOException("模拟写入中断")
            });
            var item = Probe.One(result, "io.txt");
            Assert.Equal(ItemStatus.Failed, item.StatusCode);
            Assert.Equal(hash, Evidence.Sha256(path));
            LegacyDisplay.Contains(item.Remark, "已保留");
            Assert.True(Directory.Exists(Path.Combine(area.Archive, ".dfo-staging")));
            return item.Remark;
        });
    }

    [Fact]
    public void T56_source_changes_during_copy()
    {
        Probe.Cross("T56", "故障注入：复制读出第一块后修改源文件", "校验失败，不删除源，源保留新内容", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "mutate.txt", "original-content");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                DuringCopy = _ => File.WriteAllText(path, "changed-during-copy")
            });
            var item = Probe.One(result, "mutate.txt");
            Assert.Equal(ItemStatus.Failed, item.StatusCode);
            Assert.Equal("changed-during-copy", File.ReadAllText(path));
            Assert.False(File.Exists(Path.Combine(area.Archive, "文档", "mutate.txt")));
            return item.Remark;
        });
    }

    [Fact]
    public void T57_source_changes_after_verify()
    {
        Probe.Cross("T57", "故障注入：校验完成后、提交目标前修改源文件", "不提交目标，源保留修改后的内容", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "after-verify.txt", "before-commit");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeCommit = _ => File.WriteAllText(path, "changed-before-commit")
            });
            var item = Probe.One(result, "after-verify.txt");
            Assert.Equal(ItemStatus.Failed, item.StatusCode);
            Assert.Equal("changed-before-commit", File.ReadAllText(path));
            Assert.False(File.Exists(Path.Combine(area.Archive, "文档", "after-verify.txt")));
            return item.Remark;
        });
    }

    [Fact]
    public void T58_source_changes_after_commit()
    {
        Probe.Cross("T58", "故障注入：目标提交后、删除源之前修改源文件", "源保留新内容，目标保留旧内容，状态为部分完成", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "after-commit.txt", "committed-body");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteSource = _ => File.WriteAllText(path, "changed-after-commit")
            });
            var item = Probe.One(result, "after-commit.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.Equal("changed-after-commit", File.ReadAllText(path));
            Assert.Equal("committed-body", File.ReadAllText(item.TargetPath));
            return item.Remark;
        });
    }

    [Fact]
    public void T59_new_file_during_directory_delete()
    {
        Probe.Cross("T59", "故障注入：源目录清理过程中创建新文件", "新文件保留，清理停止，状态为部分完成", area =>
        {
            var root = Path.Combine(area.Source, "bundle");
            WorkArea.WriteFile(root, "a.txt", "aaa");
            WorkArea.WriteFile(root, "b.txt", "bbb");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteEntry = path =>
                {
                    if (!File.Exists(path))
                        return;
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "new-during-delete.txt"), "new");
                }
            });
            var item = Probe.One(result, "bundle");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.Equal("new", File.ReadAllText(Path.Combine(root, "new-during-delete.txt")));
            Assert.True(Directory.Exists(root));
            Assert.False(File.Exists(Path.Combine(item.TargetPath, "new-during-delete.txt")));
            return item.Remark;
        });
    }

    [Fact]
    public void T60_replaced_source_is_not_deleted()
    {
        Probe.Cross("T60", "故障注入：删除源文件后写入同名新文件，再进入源清理", "新文件保留，目标仍是旧内容", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "replaced.txt", "old-body");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteSource = source =>
                {
                    File.Delete(source);
                    File.WriteAllText(source, "brand-new");
                }
            });
            var item = Probe.One(result, "replaced.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.Equal("brand-new", File.ReadAllText(path));
            Assert.Equal("old-body", File.ReadAllText(item.TargetPath));
            return item.Remark;
        });
    }

    [Fact]
    public void T61_reparse_replacement_stops_commit()
    {
        Probe.Cross("T61", "故障注入：提交前把源文件换成目录联接", "不提交目标，联接保留", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "link-me.txt", "plain");
            var probeDir = Path.Combine(area.Source, "junction-probe");
            Directory.CreateDirectory(probeDir);
            var probeLink = Path.Combine(area.Source, "junction-probe-link");
            Assert.True(WorkArea.Link("mklink /J \"" + probeLink + "\" \"" + probeDir + "\"", out var probeOutput) && Directory.Exists(probeLink), probeOutput);

            Directory.Delete(probeLink);
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeCommit = source =>
                {
                    var holder = Path.Combine(area.Source, "junction-target");
                    Directory.CreateDirectory(holder);
                    File.Delete(source);
                    if (!WorkArea.Link("mklink /J \"" + source + "\" \"" + holder + "\"", out var output))
                        throw new InvalidOperationException(output);
                }
            });
            var item = Probe.One(result, "link-me.txt");
            Assert.NotEqual(ItemStatus.Success, item.StatusCode);
            Assert.True(Directory.Exists(path) || File.Exists(path));
            Assert.True(NativeFileSystem.IsReparsePoint(path) || File.ReadAllText(path) == "plain");
            Assert.False(File.Exists(Path.Combine(area.Archive, "文档", "link-me.txt")));
            return item.Remark;
        });
    }

    [Fact]
    public void T62_middle_change_with_restored_timestamp()
    {
        Probe.Cross("T62", "真实文件：9MB 文件只改中部并恢复修改时间后再执行", "预览指纹不能放行，源文件不被删除", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "middle.bin", "seed");
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[1024 * 1024];
                Array.Fill(buffer, (byte)'a');
                for (var i = 0; i < 9; i++)
                    stream.Write(buffer);
            }

            var preview = area.Preview();
            var item = Probe.One(preview, "middle.bin");
            var ticks = item.FingerprintTicks;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                stream.Position = 4 * 1024 * 1024;
                stream.WriteByte((byte)'Z');
            }

            File.SetLastWriteTimeUtc(path, new DateTime(ticks, DateTimeKind.Utc));
            var result = area.Execute(preview);
            var moved = Probe.One(result, "middle.bin");
            Assert.Equal(ItemStatus.Skipped, moved.StatusCode);
            Assert.True(File.Exists(path));
            using var check = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            check.Position = 4 * 1024 * 1024;
            Assert.Equal((byte)'Z', check.ReadByte());
            return moved.Remark;
        });
    }

    [Fact]
    public void T63_kill_before_commit() => Crash("T63", "before-commit", "真实进程：目标提交前强制结束", "源保留，正式目标不存在，恢复只允许删除已校验的临时副本", false);

    [Fact]
    public void T64_kill_after_commit_before_journal() => Crash("T64", "after-commit", "真实进程：目标提交后、写入提交状态前强制结束", "源和目标都保留，恢复不删除任何一方", false);

    [Fact]
    public void T65_kill_during_source_delete() => Crash("T65", "during-delete", "真实进程：源目录删除一部分后强制结束", "剩余源文件和目标都保留", true);

    [Fact]
    public void T66_kill_after_source_delete() => Crash("T66", "after-delete", "真实进程：源已删除、完成日志写入前强制结束", "目标保留，恢复不删除目标", false);

    [Fact]
    public void T67_kill_after_same_volume_move() => Crash("T67", "native", "真实进程：同卷移动完成后、完成日志写入前强制结束", "目标保留并提示日志未收尾", false);

    [Fact]
    public void T68_zone_identifier_survives_cross_volume()
    {
        Probe.Cross("T68", "真实跨卷复制带 Zone.Identifier 的文件", "目标保留相同下载标记。读共享加删除共享挡不住重命名，因此源保留", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "download.txt", "payload");
            const string zone = "[ZoneTransfer]\r\nZoneId=3\r\n";
            File.WriteAllText(path + ":Zone.Identifier", zone);
            var result = area.Execute(area.Preview());
            var item = Probe.One(result, "download.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.True(File.Exists(path));
            Assert.Equal(zone, File.ReadAllText(path + ":Zone.Identifier"));
            Assert.Equal(zone, File.ReadAllText(item.TargetPath + ":Zone.Identifier"));
            return item.Remark;
        });
    }

    [Fact]
    public void T69_explicit_acl_is_preserved()
    {
        Probe.Cross("T69", "真实跨卷移动带显式访问控制项的文件", "显式项仍在，权限摘要一致，源被删除", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "acl.txt", "acl-body");
            Assert.True(WorkArea.Link("icacls \"" + path + "\" /grant *S-1-5-32-544:(R)", out var output), output);

            var before = NativeFileSystem.GetDaclDigest(path);
            Assert.False(string.IsNullOrWhiteSpace(before));
            var result = area.Execute(area.Preview());
            var item = Probe.One(result, "acl.txt");
            Assert.Equal(ItemStatus.Success, item.StatusCode);
            Assert.False(File.Exists(path));
            Assert.Equal(before, NativeFileSystem.GetDaclDigest(item.TargetPath));
            Assert.Equal("acl-body", File.ReadAllText(item.TargetPath));
            return item.Remark;
        });
    }

    [Fact]
    public void T70_special_files_stay_in_place()
    {
        Probe.Cross("T70", "尝试创建稀疏、压缩、加密和云占位文件并预览", "能创建的危险类型保持原位；不能创建的类型记为未验证", area =>
        {
            var notes = new List<string>();
            var sparse = WorkArea.WriteFile(area.Source, "sparse.bin", "sparse");
            if (TryMakeSparse(sparse) && NativeFileSystem.IsSparse(sparse))
            {
                var item = Probe.One(area.Preview(), "sparse.bin");
                Assert.Equal(ItemStatus.Protected, item.StatusCode);
                area.Execute(area.Preview());
                Assert.True(File.Exists(sparse));
                notes.Add("稀疏文件已保护并留在原地");
            }
            else
            {
                notes.Add("稀疏文件未验证");
            }

            var compressed = WorkArea.WriteFile(area.Source, "compressed.txt", "compressed");
            WorkArea.Link("compact /c \"" + compressed + "\"", out _);
            if (NativeFileSystem.IsCompressed(compressed))
            {
                var item = Probe.One(area.Preview(), "compressed.txt");
                Assert.Equal(ItemStatus.Protected, item.StatusCode);
                Assert.True(File.Exists(compressed));
                notes.Add("压缩文件已保护");
            }
            else
            {
                notes.Add("压缩文件未验证");
            }

            var encrypted = WorkArea.WriteFile(area.Source, "secret.txt", "secret");
            WorkArea.Link("cipher /e /a \"" + encrypted + "\"", out _);
            if (NativeFileSystem.IsEncrypted(encrypted))
            {
                var item = Probe.One(area.Preview(), "secret.txt");
                Assert.Equal(ItemStatus.Protected, item.StatusCode);
                notes.Add("EFS 文件已保护");
            }
            else
            {
                notes.Add("EFS 未验证");
            }

            notes.Add("云占位文件未验证");
            return string.Join("；", notes);
        });
    }

    [Fact]
    public void T71_preview_does_not_block_forever()
    {
        Evidence.Check("T71", "自动化：预览标记在空闲超过宽限后允许一次自动整理", "最近有操作时跳过；超时后执行一次并通知预览失效", () =>
        {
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
            var expired = 0;
            var scheduler = new AutoCleanScheduler(service, (_, _) =>
            {
                calls++;
                return Task.FromResult(AutoRunResult.Ok());
            })
            {
                PreviewGrace = TimeSpan.FromMinutes(2),
                ManualPreviewActive = true
            };
            scheduler.OnPreviewExpired = () => expired++;
            try
            {
                var recent = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                LegacyDisplay.Contains(recent, "正在查看预览");
                Assert.Equal(0, calls);
                scheduler.LastInteraction = DateTime.Now.AddMinutes(-5);
                var later = scheduler.RunOnceAsync().GetAwaiter().GetResult();
                Assert.Equal(1, calls);
                Assert.Equal(1, expired);
                LegacyDisplay.DoesNotContain(later, "正在查看预览");
                return later;
            }
            finally
            {
                scheduler.Dispose();
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T72_auto_run_invalidates_preview()
    {
        Evidence.Check("T72", "真实进程：自动整理执行后写出预览是否仍有效", "原预览失效，已选数量被清掉", () =>
        {
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            var archive = Path.Combine(root, "archive");
            var config = Path.Combine(root, "config");
            var logs = Path.Combine(root, "logs");
            Directory.CreateDirectory(source);
            WorkArea.WriteFile(source, "note.txt", "note");
            WriteSettings(config, archive, auto: true);
            var result = Path.Combine(root, "auto-once.txt");
            using var process = Start(Exe(), "--automation --config-dir=\"" + config + "\" --logs-dir=\"" + logs + "\" --source=\"" + source + "\" --auto-once=\"" + result + "\" --mutex-name=\"" + MutexName() + "\"");
            Assert.True(process.WaitForExit(60000), "自动整理进程没有退出");
            Assert.Equal(0, process.ExitCode);
            var text = File.ReadAllText(result);
            Assert.Contains("previewValid=False", text);
            Assert.Contains("afterSelected=0", text);
            Assert.False(File.Exists(Path.Combine(source, "note.txt")));
            Assert.True(Directory.EnumerateFiles(archive, "note.txt", SearchOption.AllDirectories).Any());
            return text;
        });
    }

    [Fact]
    public void T73_pause_survives_restart()
    {
        Evidence.Check("T73", "自动化：连续失败三次后新建调度器", "暂停保留，手动恢复后失败计数才归零", () =>
        {
            var dir = TempDir();
            var service = new SettingService(Path.Combine(dir, "settings.json"));
            service.Save(new AppSetting
            {
                EnableAutoClean = true,
                ArchiveRootPath = Path.Combine(dir, "archive"),
                AutoCleanIntervalMinutes = 120,
                WhiteListNames = new List<string>()
            });
            var state = Path.Combine(dir, "scheduler-state.json");
            var calls = 0;
            var first = new AutoCleanScheduler(service, (_, _) =>
            {
                calls++;
                throw new IOException("失败");
            }, statePath: state);
            try
            {
                for (var i = 0; i < 3; i++)
                    first.RunOnceAsync().GetAwaiter().GetResult();
                LegacyDisplay.Contains(first.Status, "暂停");
            }
            finally
            {
                first.Dispose();
            }

            var secondCalls = 0;
            var second = new AutoCleanScheduler(service, (_, _) =>
            {
                secondCalls++;
                throw new IOException("再次失败");
            }, statePath: state);
            try
            {
                second.RunOnceAsync().GetAwaiter().GetResult();
                Assert.Equal(0, secondCalls);
                LegacyDisplay.Contains(second.Status, "暂停");
                second.Resume();
                second.RunOnceAsync().GetAwaiter().GetResult();
                Assert.Equal(1, secondCalls);
                LegacyDisplay.DoesNotContain(second.Status, "连续失败已暂停");
                return second.Status;
            }
            finally
            {
                second.Dispose();
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T74_old_next_run_does_not_catch_up()
    {
        Evidence.Check("T74", "自动化：把下次执行时间写成昨天再加载调度器。未执行真实休眠或系统时间修改", "启动时不补跑，只安排下一次", () =>
        {
            var dir = TempDir();
            var service = new SettingService(Path.Combine(dir, "settings.json"));
            service.Save(new AppSetting
            {
                EnableAutoClean = true,
                ArchiveRootPath = Path.Combine(dir, "archive"),
                AutoCleanIntervalMinutes = 120,
                WhiteListNames = new List<string>()
            });
            var statePath = Path.Combine(dir, "scheduler-state.json");
            AtomicFile.WriteAllText(statePath, JsonHelper.Serialize(new SchedulerState
            {
                NextPlanned = DateTime.Now.AddDays(-2),
                LastResult = "旧计划"
            }));
            var calls = 0;
            var scheduler = new AutoCleanScheduler(service, (_, _) =>
            {
                calls++;
                return Task.FromResult(AutoRunResult.Ok());
            }, statePath: statePath);
            try
            {
                scheduler.ApplySavedSettings();
                Thread.Sleep(300);
                Assert.Equal(0, calls);
                Assert.True(scheduler.NextRun.HasValue && scheduler.NextRun.Value > DateTime.Now.AddMinutes(30));
                scheduler.RunOnceAsync().GetAwaiter().GetResult();
                Assert.Equal(1, calls);
                return "未执行真实休眠。过期计划没有在启动时补跑，手动触发只执行一次。下次：" + scheduler.NextRun;
            }
            finally
            {
                scheduler.Dispose();
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T75_auto_runs_do_not_overlap()
    {
        Evidence.Check("T75", "自动化：两个自动整理调用同时进入", "执行回调不会重叠，第二个调用被拒绝", () =>
        {
            var dir = TempDir();
            var service = new SettingService(Path.Combine(dir, "settings.json"));
            service.Save(new AppSetting
            {
                EnableAutoClean = true,
                ArchiveRootPath = Path.Combine(dir, "archive"),
                AutoCleanIntervalMinutes = 120,
                WhiteListNames = new List<string>()
            });
            var running = 0;
            var max = 0;
            var scheduler = new AutoCleanScheduler(service, async (_, _) =>
            {
                var now = Interlocked.Increment(ref running);
                max = Math.Max(max, now);
                await Task.Delay(200);
                Interlocked.Decrement(ref running);
                return AutoRunResult.Ok();
            });
            try
            {
                var first = scheduler.RunOnceAsync();
                var second = scheduler.RunOnceAsync();
                Task.WhenAll(first, second).GetAwaiter().GetResult();
                var results = Task.WhenAll(first, second).GetAwaiter().GetResult();
                Assert.Equal(1, max);
                Assert.Contains(results, x => LegacyDisplay.Matches(x, "已有整理任务"));
                return "最大重叠 " + max;
            }
            finally
            {
                scheduler.Dispose();
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void T76_legacy_config_migrates_without_enabling_auto()
    {
        Evidence.Check("T76", "隔离目录：迁移一份自动整理为开启的旧配置", "归档路径保留，自动整理被关掉，源文件不变", () =>
        {
            var root = TempDir();
            var legacy = Path.Combine(root, "old", "Config", "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
            var source = new AppSetting
            {
                ArchiveRootPath = Path.Combine(root, "archive-from-old"),
                EnableAutoClean = true,
                AutoCleanIntervalMinutes = 45,
                EnableAutoStart = false,
                IgnoreRecentModifiedMinutes = 15,
                WhiteListNames = new List<string> { "样本" }
            };
            AtomicFile.WriteAllText(legacy, JsonHelper.Serialize(source));
            var before = Evidence.Sha256(legacy);
            var destination = Path.Combine(root, "new", "Config", "settings.json");
            var plan = ConfigMigrationService.Inspect(destination, new[] { legacy });
            Assert.False(plan.Conflict);
            Assert.Single(plan.Candidates);
            var message = ConfigMigrationService.Apply(destination, plan.Candidates[0], Path.Combine(root, "backup"), null, Path.Combine(root, "new", "Logs"), confirmAutoClean: false);
            var migrated = JsonHelper.Deserialize<AppSetting>(File.ReadAllText(destination))!;
            Assert.Equal(source.ArchiveRootPath, migrated.ArchiveRootPath);
            Assert.False(migrated.EnableAutoClean);
            Assert.Equal(45, migrated.AutoCleanIntervalMinutes);
            Assert.Equal(before, Evidence.Sha256(legacy));
            Assert.True(Directory.GetFiles(Path.Combine(root, "backup")).Length > 0);
            return message;
        });
    }

    [Fact]
    public void T77_conflicting_configs_are_not_auto_selected()
    {
        Evidence.Check("T77", "隔离目录：放两份归档路径不同的旧配置", "检查结果为冲突，且不会写出新配置", () =>
        {
            var root = TempDir();
            var first = WriteLegacy(root, "one", Path.Combine(root, "archive-a"));
            var second = WriteLegacy(root, "two", Path.Combine(root, "archive-b"));
            var destination = Path.Combine(root, "new", "settings.json");
            var plan = ConfigMigrationService.Inspect(destination, new[] { first, second });
            Assert.True(plan.Conflict);
            Assert.Equal(2, plan.Candidates.Count);
            Assert.False(File.Exists(destination));
            return plan.Message + " | " + string.Join(" || ", plan.Candidates.Select(x => x.Summary));
        });
    }

    [Fact]
    public void T78_history_copy_is_not_duplicated()
    {
        Evidence.Check("T78", "隔离目录：同一批历史日志复制两次", "第二次不再复制相同内容", () =>
        {
            var root = TempDir();
            var source = Path.Combine(root, "old-logs");
            var destination = Path.Combine(root, "new-logs");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "clean_a.json"), "{\"id\":1}");
            File.WriteAllText(Path.Combine(source, "clean_b.json"), "{\"id\":2}");
            var first = ConfigMigrationService.CopyNewLogs(source, destination);
            var second = ConfigMigrationService.CopyNewLogs(source, destination);
            Assert.Equal(2, first);
            Assert.Equal(0, second);
            Assert.Equal(2, Directory.GetFiles(destination, "*.json").Length);
            return "第一次 " + first + "，第二次 " + second;
        });
    }

    [Fact]
    public void T79_existing_user_config_is_not_replaced()
    {
        Evidence.Check("T79", "隔离目录：目标配置已存在时再次迁移", "目标字节不变", () =>
        {
            var root = TempDir();
            var destination = Path.Combine(root, "Config", "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            AtomicFile.WriteAllText(destination, JsonHelper.Serialize(new AppSetting { ArchiveRootPath = Path.Combine(root, "keep"), EnableAutoClean = false }));
            var hash = Evidence.Sha256(destination);
            var legacy = WriteLegacy(root, "old", Path.Combine(root, "other"));
            var plan = ConfigMigrationService.Inspect(destination, new[] { legacy });
            var message = ConfigMigrationService.Apply(destination, plan.Candidates[0], Path.Combine(root, "backup"), null, Path.Combine(root, "logs"), false);
            LegacyDisplay.Contains(message, "未覆盖");
            Assert.Equal(hash, Evidence.Sha256(destination));
            return message;
        });
    }

    [Fact]
    public void T80_isolated_data_directories_do_not_overlap()
    {
        Evidence.Check("T80", "真实进程：用三个不同的数据目录分别启动", "各自只生成自己的配置，互不覆盖", () =>
        {
            var root = TempDir();
            var markers = new List<string>();
            foreach (var name in new[] { "debug", "release", "publish" })
            {
                var data = Path.Combine(root, name);
                var source = Path.Combine(data, "desktop");
                Directory.CreateDirectory(source);
                WorkArea.WriteFile(source, "marker.txt", name);
                using var process = Start(Exe(), "--automation --data-dir=\"" + data + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\" --hold-ms=1200");
                Assert.True(process.WaitForExit(30000));
                Assert.Equal(0, process.ExitCode);
                var settings = Path.Combine(data, "Config", "settings.json");
                Assert.True(File.Exists(settings));
                markers.Add(name + ":" + Evidence.Sha256(settings));
            }

            Assert.Equal(3, markers.Count);
            Assert.True(File.Exists(Path.Combine(root, "debug", "Config", "settings.json")));
            Assert.True(File.Exists(Path.Combine(root, "release", "Config", "settings.json")));
            Assert.True(File.Exists(Path.Combine(root, "publish", "Config", "settings.json")));
            Assert.False(File.ReadAllText(Path.Combine(root, "debug", "Config", "settings.json")).Contains("release", StringComparison.OrdinalIgnoreCase));
            return string.Join(" | ", markers);
        });
    }

    [Fact]
    public void T81_tray_and_window_screenshots()
    {
        Evidence.Check("T81", "真实界面：托盘暂停恢复和主窗口截图", "截图存在，日志记录托盘操作", () =>
        {
            var dir = EnsureExercise();
            Assert.True(File.Exists(Path.Combine(dir, "main-1024x720.png")));
            LegacyDisplay.Contains(_exerciseLog, "托盘暂停=");
            LegacyDisplay.Contains(_exerciseLog, "托盘恢复=");
            return _exerciseLog;
        });
    }

    [Fact]
    public void T82_tray_pause_and_resume()
    {
        Evidence.Check("T82", "真实界面：点击托盘暂停和恢复", "日志中的暂停状态随后被恢复", () =>
        {
            EnsureExercise();
            LegacyDisplay.Contains(_exerciseLog, "用户已暂停自动整理");
            LegacyDisplay.Contains(_exerciseLog, "托盘恢复=");
            return "已从界面进程日志确认";
        });
    }

    [Fact]
    public void T83_second_process_activates_the_first()
    {
        Evidence.Check("T83", "真实进程：第二个实例启动时通知第一个窗口", "第一个进程写出 activated，第二个进程退出码为 0", () =>
        {
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            var config = Path.Combine(root, "config");
            var logs = Path.Combine(root, "logs");
            Directory.CreateDirectory(source);
            WriteSettings(config, Path.Combine(root, "archive"));
            var ack = Path.Combine(root, "ack.txt");
            var mutex = MutexName();
            var args = "--automation --config-dir=\"" + config + "\" --logs-dir=\"" + logs + "\" --source=\"" + source + "\" --mutex-name=\"" + mutex + "\"";
            using var first = Start(Exe(), args + " --ack-file=\"" + ack + "\" --hold-ms=15000");
            Thread.Sleep(1500);
            using var second = Start(Exe(), args);
            Assert.True(second.WaitForExit(15000));
            Assert.Equal(0, second.ExitCode);
            var seen = SpinWait.SpinUntil(() => File.Exists(ack), 10000);
            Assert.True(seen, "第一个窗口没有收到激活信号");
            if (!first.WaitForExit(16000))
                first.Kill(entireProcessTree: true);
            return File.ReadAllText(ack);
        });
    }

    [Fact]
    public void T84_tray_exit_cancels_running_move()
    {
        var area = WorkArea.TryCreateCrossVolume();
        if (area == null)
        {
            Evidence.Skip("T84", "真实进程：跨卷复制过程中请求退出", "进程退出，源文件仍在且内容不变", "没有第二块可写卷，未能让复制停留在可取消阶段");
            return;
        }

        Evidence.Check("T84", "真实进程：跨卷复制过程中请求退出", "进程退出，源文件仍在且内容不变", () =>
        {
            using (area)
            {
                var file = Path.Combine(area.Source, "slow.bin");
                var buffer = new byte[128 * 1024];
                using (var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    for (var i = 0; i < 16; i++)
                        stream.Write(buffer);
                }

                var hash = Evidence.Sha256(file);
                var config = Path.Combine(area.Logs, "config");
                WriteSettings(config, area.Archive);
                var start = new ProcessStartInfo(Exe(), "--automation --exit-during-clean --config-dir=\"" + config + "\" --logs-dir=\"" + area.Logs + "\" --source=\"" + area.Source + "\" --mutex-name=\"" + MutexName() + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(Exe())!
                };
                start.Environment["DFO_TEST_COPY_DELAY_MS"] = "250";
                using var process = Process.Start(start)!;
                Assert.True(process.WaitForExit(60000), "退出测试进程没有结束");
                Assert.Equal(hash, Evidence.Sha256(file));
                Assert.False(Directory.Exists(area.Archive) && Directory.EnumerateFiles(area.Archive, "slow.bin", SearchOption.AllDirectories).Any());
                return "退出码 " + process.ExitCode + "，源哈希未变";
            }
        });
    }

    [Fact]
    public void T85_hidden_selection_is_mentioned()
    {
        Evidence.Check("T85", "真实界面：筛选后仍有不可见的已选项目时开始整理", "确认文本写明筛选之外的数量", () =>
        {
            var dir = EnsureExercise();
            LegacyDisplay.Contains(_exerciseLog, "筛选之外还有");
            return File.ReadAllText(Path.Combine(dir, "exercise-log.txt"));
        });
    }

    [Fact]
    public void T86_dpi_and_window_sizes()
    {
        Evidence.Check("T86", "真实界面：在当前系统缩放下操作 1024、1366、1920 和最大化窗口", "当前 DPI 的界面操作完成。125%、150%、200% 未执行", () =>
        {
            var dir = EnsureExercise();
            foreach (var name in new[] { "main-1024x720.png", "main-1366x768.png", "main-1920x1080.png", "main-maximized.png", "settings.png", "history.png", "detail.png", "confirm-clean.png", "tray-menu.png" })
                Assert.True(File.Exists(Path.Combine(dir, name)), name);
            Assert.Contains("DPI=", _exerciseLog);
            LegacyDisplay.Contains(_exerciseLog, "整理后成功=");
            return _exerciseLog + " 125%、150%、200% 系统缩放未执行，因为本机当前是日志中的 DPI。";
        });
    }

    [Fact]
    public void T87_scan_performance()
    {
        Evidence.Check("T87", "隔离目录：预览 100、1000、10000 个小文件，并移动 100 个同卷文件", "记录耗时、内存和数据量", () =>
        {
            var lines = new List<string>
            {
                "机器=" + Environment.MachineName,
                "系统=" + Environment.OSVersion,
                "进程位数=" + (Environment.Is64BitProcess ? "64" : "32"),
                "时间=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            foreach (var count in new[] { 100, 1000, 10000 })
            {
                using var area = WorkArea.Create();
                long bytes = 0;
                for (var i = 0; i < count; i++)
                {
                    var content = "file-" + i;
                    WorkArea.WriteFile(area.Source, "f" + i + ".txt", content);
                    bytes += content.Length;
                }

                var before = GC.GetTotalMemory(true);
                var watch = Stopwatch.StartNew();
                var preview = area.Preview();
                watch.Stop();
                var after = GC.GetTotalMemory(false);
                Assert.True(preview.Success, preview.Error);
                Assert.Equal(count, preview.Items.Count);
                lines.Add("预览 " + count + " 个文件，字节 " + bytes + "，耗时 " + watch.ElapsedMilliseconds + " ms，托管内存增量 " + Math.Max(0, after - before));
                if (count == 100)
                {
                    var move = Stopwatch.StartNew();
                    var result = area.Execute(preview);
                    move.Stop();
                    Assert.Equal(count, result.Items.Count(x => x.StatusCode == ItemStatus.Success));
                    lines.Add("同卷移动 100 个文件耗时 " + move.ElapsedMilliseconds + " ms");
                }
            }

            var cross = WorkArea.TryCreateCrossVolume();
            if (cross == null)
            {
                lines.Add("较大文件跨卷移动未执行：没有第二块可写卷");
            }
            else
            {
                using (cross)
                {
                    var path = Path.Combine(cross.Source, "twenty.bin");
                    using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
                        stream.SetLength(20 * 1024 * 1024);
                    var watch = Stopwatch.StartNew();
                    var result = cross.Execute(cross.Preview());
                    watch.Stop();
                    var item = Probe.One(result, "twenty.bin");
                    Assert.Equal(ItemStatus.Success, item.StatusCode);
                    lines.Add("跨卷移动 20MB 耗时 " + watch.ElapsedMilliseconds + " ms，方式 " + item.MoveMethod);
                }
            }

            var memory = Process.GetCurrentProcess().WorkingSet64;
            lines.Add("测试进程工作集 " + memory);
            var report = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "Performance.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(report)!);
            File.WriteAllLines(report, lines);
            return string.Join(" | ", lines);
        });
    }

    [Fact]
    public void T88_idle_process_sample()
    {
        Evidence.Check("T88", "真实进程：隔离配置下空闲约 5 秒", "记录 CPU 时间和工作集。不是长时间浸泡测试", () =>
        {
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            Directory.CreateDirectory(source);
            WriteSettings(Path.Combine(root, "config"), Path.Combine(root, "archive"));
            using var process = Start(Exe(), "--automation --config-dir=\"" + Path.Combine(root, "config") + "\" --logs-dir=\"" + Path.Combine(root, "logs") + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\" --hold-ms=7000");
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            var memory = process.WorkingSet64;
            Thread.Sleep(5000);
            process.Refresh();
            var cpuDelta = process.TotalProcessorTime - cpu;
            var memoryAfter = process.WorkingSet64;
            if (!process.WaitForExit(10000))
                process.Kill(entireProcessTree: true);
            var line = "5 秒 CPU 增量 " + cpuDelta.TotalMilliseconds.ToString("0") + " ms，工作集 " + memory + " -> " + memoryAfter;
            File.AppendAllText(Path.Combine(Evidence.RepoRoot(), "TestEvidence", "Performance.txt"), Environment.NewLine + line);
            Assert.True(cpuDelta < TimeSpan.FromSeconds(2), line);
            return line + "。未做数小时浸泡。";
        });
    }

    [Fact]
    public void T89_published_exe_isolated_flow()
    {
        var publish = Path.Combine(Evidence.RepoRoot(), "DesktopFileOrganizer", "bin", "Publish", "v1.1.11", "DesktopFileOrganizer.exe");
        if (!File.Exists(publish))
        {
            Evidence.Skip("T89", "使用正式发布目录中的 EXE 在隔离目录完成界面流程", "发布程序不读取正式配置", "发布目录还不存在，稍后单独执行");
            return;
        }

        Evidence.Check("T89", "使用 v1.1.11 发布 EXE 在隔离目录完成预览、手动整理、托盘和界面操作", "退出码为 0，且不写入正式用户目录", () => RunPublished(publish));
    }

    [Fact]
    public void T90_invalid_path_does_not_use_real_profile()
    {
        Evidence.Check("T90", "真实进程：传入相对路径的配置目录", "退出码为 4，正式用户目录没有新增或变化", () =>
        {
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer");
            var before = Snapshot(profile);
            using var process = Start(Exe(), "--automation --config-dir=relative-config --logs-dir=C:\\temp\\dfo-should-not-use");
            Assert.True(process.WaitForExit(15000));
            Assert.Equal(4, process.ExitCode);
            var after = Snapshot(profile);
            Assert.Equal(before, after);
            using var empty = Start(Exe(), "--automation --data-dir=");
            Assert.True(empty.WaitForExit(15000));
            Assert.Equal(4, empty.ExitCode);
            Assert.Equal(before, Snapshot(profile));
            return "退出码 4，正式目录快照保持不变";
        });
    }

    private static void Crash(string id, string stage, string method, string expected, bool directory)
    {
        var cross = stage != "native";
        var area = cross ? WorkArea.TryCreateCrossVolume() : WorkArea.Create();
        if (area == null)
        {
            Evidence.Skip(id, method, expected, "没有第二块可写卷，真实进程退出测试未执行");
            return;
        }

        using (area)
        {
            Evidence.Check(id, method, expected, () =>
            {
                string crashFile;
                if (directory)
                {
                    var root = Path.Combine(area.Source, "crash-dir");
                    WorkArea.WriteFile(root, "one.txt", "one");
                    WorkArea.WriteFile(root, "two.txt", "two");
                    crashFile = root;
                }
                else
                {
                    crashFile = WorkArea.WriteFile(area.Source, "crash.txt", "crash-body");
                }

                var config = Path.Combine(area.Logs, "crash-config");
                WriteSettings(config, area.Archive);
                var args = "--automation --crash-stage=" + stage + " --crash-file=\"" + crashFile + "\" --config-dir=\"" + config + "\" --logs-dir=\"" + area.Logs + "\" --source=\"" + area.Source + "\" --mutex-name=\"" + MutexName() + "\"";
                using var process = Start(Exe(), args);
                Assert.True(process.WaitForExit(60000), "测试进程没有退出");
                Assert.NotEqual(5, process.ExitCode);
                Thread.Sleep(200);
                var findings = new CleanHistoryService(area.Logs).InspectRecovery();
                var finding = findings.FirstOrDefault(x => x.Source.Equals(crashFile, StringComparison.OrdinalIgnoreCase));
                var report = DescribeCrash(stage, crashFile, area, finding);
                File.AppendAllText(Path.Combine(Evidence.RepoRoot(), "TestEvidence", "CrashRecovery.txt"), id + " " + report + Environment.NewLine);
                AssertCrash(stage, crashFile, area, finding);
                return report;
            });
        }
    }

    private static string DescribeCrash(string stage, string crashFile, WorkArea area, RecoveryFinding? finding)
    {
        var sourceExists = File.Exists(crashFile) || Directory.Exists(crashFile);
        var message = finding == null ? "没有恢复记录" : finding.Stage + " / " + finding.Message + " / 可删临时=" + finding.CanDeleteStaging;
        return "阶段 " + stage + "，源存在=" + sourceExists + "，" + message + "，归档=" + area.Archive;
    }

    private static void AssertCrash(string stage, string crashFile, WorkArea area, RecoveryFinding? finding)
    {
        Assert.NotNull(finding);
        var history = new CleanHistoryService(area.Logs);
        if (stage == "before-commit")
        {
            Assert.Equal("crash-body", File.ReadAllText(crashFile));
            Assert.False(Directory.Exists(area.Archive) && Directory.EnumerateFiles(area.Archive, "crash.txt", SearchOption.AllDirectories).Any(path => !path.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase)));
            Assert.False(finding!.CanDeleteStaging);
            Assert.Equal(0, history.CleanupUncommittedStaging(new[] { finding }));
            Assert.True(File.Exists(finding.Staging));
            Assert.Equal("crash-body", File.ReadAllText(crashFile));
            return;
        }

        if (stage == "after-commit")
        {
            Assert.Equal("crash-body", File.ReadAllText(crashFile));
            Assert.True(File.Exists(finding!.Target));
            Assert.Equal("crash-body", File.ReadAllText(finding.Target));
            Assert.False(finding.CanDeleteStaging);
            history.CleanupUncommittedStaging(new[] { finding });
            Assert.True(File.Exists(finding.Target));
            Assert.True(File.Exists(crashFile));
            return;
        }

        if (stage == "during-delete")
        {
            Assert.True(Directory.Exists(crashFile));
            Assert.True(File.Exists(Path.Combine(crashFile, "one.txt")) || File.Exists(Path.Combine(crashFile, "two.txt")));
            Assert.True(Directory.Exists(finding!.Target));
            Assert.False(finding.CanDeleteStaging);
            history.CleanupUncommittedStaging(new[] { finding });
            Assert.True(Directory.Exists(finding.Target));
            return;
        }

        if (stage == "after-delete")
        {
            Assert.False(File.Exists(crashFile));
            Assert.True(File.Exists(finding!.Target));
            Assert.Equal("crash-body", File.ReadAllText(finding.Target));
            LegacyDisplay.Contains(finding.Message, "已保留目标");
            history.CleanupUncommittedStaging(new[] { finding });
            Assert.True(File.Exists(finding.Target));
            return;
        }

        Assert.False(File.Exists(crashFile));
        Assert.True(File.Exists(finding!.Target));
        Assert.Equal("crash-body", File.ReadAllText(finding.Target));
        LegacyDisplay.Contains(finding.Message, "已保留目标");
        Assert.False(finding.CanDeleteStaging);
        history.CleanupUncommittedStaging(new[] { finding });
        Assert.True(File.Exists(finding.Target));
    }

    private static string EnsureExercise()
    {
        lock (ExerciseGate)
        {
            if (_exerciseDir != null)
                return _exerciseDir;
            var root = TempDir();
            var source = Path.Combine(root, "desktop");
            var config = Path.Combine(root, "config");
            var logs = Path.Combine(root, "logs");
            var shots = Path.Combine(root, "shots");
            Directory.CreateDirectory(source);
            SeedPreviewFiles(source, "note");
            WriteSettings(config, Path.Combine(root, "archive"));
            using var process = Start(Exe(), "--automation --exercise-ui=\"" + shots + "\" --config-dir=\"" + config + "\" --logs-dir=\"" + logs + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\"");
            Assert.True(process.WaitForExit(180000), "界面练习进程没有退出");
            var error = Path.Combine(shots, "exercise-error.txt");
            Assert.False(File.Exists(error), File.Exists(error) ? File.ReadAllText(error) : string.Empty);
            Assert.Equal(0, process.ExitCode);
            _exerciseDir = shots;
            _exerciseLog = File.ReadAllText(Path.Combine(shots, "exercise-log.txt"));
            var saved = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "ui-1.1.11");
            Directory.CreateDirectory(saved);
            foreach (var file in Directory.GetFiles(shots))
                File.Copy(file, Path.Combine(saved, Path.GetFileName(file)), true);
            return shots;
        }
    }

    private static string RunPublished(string exe)
    {
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer");
        var before = Snapshot(profile);
        var root = TempDir();
        var source = Path.Combine(root, "desktop");
        var config = Path.Combine(root, "config");
        var logs = Path.Combine(root, "logs");
        var shots = Path.Combine(root, "shots");
            Directory.CreateDirectory(source);
            SeedPreviewFiles(source, "published");
        WriteSettings(config, Path.Combine(root, "archive"));
        using var process = Start(exe, "--automation --exercise-ui=\"" + shots + "\" --config-dir=\"" + config + "\" --logs-dir=\"" + logs + "\" --source=\"" + source + "\" --mutex-name=\"" + MutexName() + "\"");
        Assert.True(process.WaitForExit(180000));
        Assert.Equal(0, process.ExitCode);
        Assert.Equal(before, Snapshot(profile));
        Assert.False(File.Exists(Path.Combine(source, "note.txt")));
        Assert.True(Directory.EnumerateFiles(Path.Combine(root, "archive"), "note.txt", SearchOption.AllDirectories).Any());
        var saved = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "ui-publish");
        Directory.CreateDirectory(saved);
        foreach (var file in Directory.GetFiles(shots))
            File.Copy(file, Path.Combine(saved, Path.GetFileName(file)), true);
        return File.ReadAllText(Path.Combine(shots, "exercise-log.txt"));
    }

    private static string WriteLegacy(string root, string name, string archive)
    {
        var path = Path.Combine(root, name, "Config", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteAllText(path, JsonHelper.Serialize(new AppSetting
        {
            ArchiveRootPath = archive,
            EnableAutoClean = false,
            AutoCleanIntervalMinutes = 30,
            WhiteListNames = new List<string>()
        }));
        return path;
    }

    private static void SeedPreviewFiles(string source, string note)
    {
        WorkArea.WriteFile(source, "note.txt", note);
        WorkArea.WriteFile(source, "0-keep.lnk", "link");
        WorkArea.WriteFile(source, "0-report.pdf", "pdf");
        WorkArea.WriteFile(source, "0-sheet.xlsx", "sheet");
        WorkArea.WriteFile(source, "0-photo.jpg", "image");
        Directory.CreateDirectory(Path.Combine(source, "0-a-图片资料"));
        WorkArea.WriteFile(Path.Combine(source, "0-a-图片资料"), "封面.png", "png");
        Directory.CreateDirectory(Path.Combine(source, "0-b-示例项目"));
        WorkArea.WriteFile(Path.Combine(source, "0-b-示例项目"), "package.json", "{}");
        Directory.CreateDirectory(Path.Combine(source, "中文资料"));
        WorkArea.WriteFile(Path.Combine(source, "中文资料"), "说明.txt", "中文目录");
        WorkArea.WriteFile(source, new string('长', 40) + ".txt", "long-name");
        for (var i = 0; i < 8; i++)
            WorkArea.WriteFile(source, "item-" + i.ToString("00") + ".txt", "item " + i);
        var scan = Path.Combine(source, "需要完整扫描");
        Directory.CreateDirectory(scan);
        for (var i = 0; i < 401; i++)
            File.WriteAllText(Path.Combine(scan, "s" + i.ToString("000") + ".txt"), "s");
    }

    private static void WriteSettings(string configDirectory, string archive, bool auto = false)
    {
        Directory.CreateDirectory(configDirectory);
        AtomicFile.WriteAllText(Path.Combine(configDirectory, "settings.json"), JsonHelper.Serialize(new AppSetting
        {
            ArchiveRootPath = archive,
            EnableAutoClean = auto,
            EnableAutoStart = false,
            EnableAutoCleanFolders = false,
            AutoCleanIntervalMinutes = 120,
            IgnoreRecentModifiedMinutes = 0,
            WhiteListNames = new List<string>()
        }));
    }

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

    private static bool TryMakeSparse(string path)
    {
        using var handle = CreateFile(path, 0x40000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            return false;
        return DeviceIoControl(handle, 0x000900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint control, IntPtr input, uint inputSize, IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);
}
