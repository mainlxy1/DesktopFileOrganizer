using System.Diagnostics;
using System.Reflection;
using DesktopFileOrganizer.Forms;

namespace DesktopFileOrganizer.Tests;

public class Round5Tests
{
    [Fact]
    public void T128_source_child_removed_during_copy_keeps_staging()
    {
        Probe.Cross("T128", "复制中由其他操作删除源目录里的另一个文件", "不能证明临时副本安全时保留，不删除已写出的副本", area =>
        {
            var root = Path.Combine(area.Source, "bundle");
            var kept = WorkArea.WriteFile(root, "a.txt", "aaa");
            var removed = WorkArea.WriteFile(root, "b.txt", "bbb");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                DuringCopy = _ =>
                {
                    if (File.Exists(removed))
                        File.Delete(removed);
                }
            });
            var item = Probe.One(result, "bundle");
            Assert.NotEqual(ItemStatus.Success, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "已保留");
            Assert.True(Directory.Exists(Path.Combine(area.Archive, ".dfo-staging")));
            Assert.True(File.Exists(kept));
            Assert.False(File.Exists(removed));
            return item.Remark;
        });
    }

    [Fact]
    public void T129_replaced_staging_is_not_deleted_on_cancel()
    {
        Probe.Cross("T129", "取消前把临时文件换成另一份内容", "替换后的临时副本保留，源文件不删", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "swap.txt", "original");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeCommit = _ =>
                {
                    var staging = Directory.EnumerateFiles(area.Archive, "*", SearchOption.AllDirectories)
                        .First(file => file.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase));
                    File.WriteAllText(staging, "UNIQUE-STAGING-DATA");
                    throw new OperationCanceledException("替换后取消");
                }
            });
            var item = Probe.One(result, "swap.txt");
            Assert.Equal(ItemStatus.Cancelled, item.StatusCode);
            Assert.Equal("original", File.ReadAllText(path));
            var kept = Directory.EnumerateFiles(area.Archive, "*", SearchOption.AllDirectories)
                .First(file => file.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("UNIQUE-STAGING-DATA", File.ReadAllText(kept));
            LegacyDisplay.Contains(item.Remark, "已保留");
            return item.Remark;
        });
    }

    [Fact]
    public void T130_unique_or_changed_staging_is_not_auto_deleted()
    {
        Evidence.Check("T130", "临时副本含唯一数据、检查后源变化、正文一致但备用数据流不同", "三种情况都不自动删除", () =>
        {
            using var area = WorkArea.Create();
            var source = WorkArea.WriteFile(area.Source, "only.txt", "original");
            var staging = Path.Combine(area.Archive, ".dfo-staging", "manual", "only.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(staging)!);
            File.Copy(source, staging);
            File.WriteAllText(staging + ":dfo-extra", "only-here");
            var journal = Path.Combine(area.Logs, "batches", "manual.journal.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
            var line = new JournalLine
            {
                Time = DateTime.Now,
                ItemId = "only",
                Stage = MoveStages.Verified,
                Source = source,
                Target = Path.Combine(area.Archive, "final.txt"),
                Staging = staging,
                ContentHash = new SafeMoveService().ComputeContentHash(source, false)
            };
            File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(line, JsonHelper.CompactOptions) + Environment.NewLine);
            var first = area.History.InspectRecovery();
            var finding = Assert.Single(first, x => x.Source.Equals(source, StringComparison.OrdinalIgnoreCase));
            Assert.False(finding.CanDeleteStaging);
            Assert.Equal(0, area.History.CleanupUncommittedStaging(first));
            Assert.Equal("only-here", File.ReadAllText(staging + ":dfo-extra"));

            File.WriteAllText(source, "changed-after-inspect");
            var second = area.History.InspectRecovery();
            Assert.Equal(0, area.History.CleanupUncommittedStaging(second));
            Assert.Equal("original", File.ReadAllText(staging));
            Assert.Equal("only-here", File.ReadAllText(staging + ":dfo-extra"));
            return "临时副本和备用数据流都还在";
        });
    }

    [Fact]
    public void T131_zone_change_after_side_check_keeps_source()
    {
        Probe.Cross("T131", "SideStillMatches 之后、最终删除之前改写源 Zone.Identifier", "源文件保留", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "late-zone.txt", "zone");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                AfterSideCheck = file =>
                {
                    if (file.Equals(path, StringComparison.OrdinalIgnoreCase))
                        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=4\r\n");
                }
            });
            var item = Probe.One(result, "late-zone.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.Equal("zone", File.ReadAllText(path));
            Assert.Contains("ZoneId=4", File.ReadAllText(path + ":Zone.Identifier"));
            return item.Remark;
        });
    }

    [Fact]
    public void T132_acl_change_after_side_check_keeps_source()
    {
        Probe.Cross("T132", "SideStillMatches 之后、最终删除之前改写源 DACL", "源文件保留", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "late-acl.txt", "acl");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                AfterSideCheck = file =>
                {
                    if (!file.Equals(path, StringComparison.OrdinalIgnoreCase))
                        return;
                    var process = Process.Start(new ProcessStartInfo("icacls", "\"" + file + "\" /deny *S-1-5-32-546:R")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    Assert.NotNull(process);
                    Assert.True(process.WaitForExit(15000));
                    Assert.Equal(0, process.ExitCode);
                }
            });
            var item = Probe.One(result, "late-acl.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.Equal("acl", File.ReadAllText(path));
            return item.Remark;
        });
    }

    [Fact]
    public void T133_verified_commit_does_not_archive_twice()
    {
        Probe.Cross("T133", "目标已提交但日志仍停在 Verified 时再次自动整理", "不产生第二份归档", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "once.txt", "once");
            var first = area.Execute(area.Preview(), new SafeMoveHooks
            {
                AfterCommitBeforeJournal = _ => throw new InvalidOperationException("提交后日志未写入")
            }, mode: CleanMode.Auto);
            var item = Probe.One(first, "once.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.True(File.Exists(path));
            Assert.True(File.Exists(item.TargetPath));
            var second = area.Execute(area.Preview(), mode: CleanMode.Auto);
            var again = Probe.One(second, "once.txt");
            Assert.Equal(ItemStatus.Protected, again.StatusCode);
            Assert.Contains(item.TargetPath, again.Remark);
            var copies = Directory.EnumerateFiles(area.Archive, "once.txt", SearchOption.AllDirectories)
                .Count(file => !file.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(1, copies);
            return again.Remark;
        });
    }

    [Fact]
    public void T134_renamed_target_is_recorded_before_commit()
    {
        Probe.Cross("T134", "重名避让后、完成日志写入前中断", "日志中的实际目标就是避让后的路径，且没有第二份", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "note.txt", "body");
            var preview = area.Preview();
            var planned = Probe.One(preview, "note.txt").PlannedTargetPath;
            Directory.CreateDirectory(Path.GetDirectoryName(planned)!);
            File.WriteAllText(planned, "blocker");
            var first = area.Execute(preview, new SafeMoveHooks
            {
                AfterCommitBeforeJournal = _ => throw new InvalidOperationException("避让后日志未完成")
            });
            var item = Probe.One(first, "note.txt");
            Assert.NotEqual(planned, item.TargetPath);
            Assert.Equal("blocker", File.ReadAllText(planned));
            Assert.Equal("body", File.ReadAllText(item.TargetPath));
            Assert.Equal(item.TargetPath, area.History.OpenMigrationTarget(path));
            var second = area.Execute(area.Preview(), mode: CleanMode.Auto);
            Assert.Equal(ItemStatus.Protected, Probe.One(second, "note.txt").StatusCode);
            Assert.Equal(1, Directory.EnumerateFiles(area.Archive, "note_*.txt", SearchOption.AllDirectories)
                .Count(file => !file.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase)));
            return item.TargetPath;
        });
    }

    [Fact]
    public void T135_manual_repeat_is_blocked()
    {
        Probe.Cross("T135", "部分完成后再次手动整理", "提示已有迁移，不复制第二份", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "again.txt", "again");
            Environment.SetEnvironmentVariable("DFO_TEST_MUTATE_BEFORE_DELETE", "1");
            try
            {
                var first = area.Execute(area.Preview());
                Assert.Equal(ItemStatus.PartialComplete, Probe.One(first, "again.txt").StatusCode);
                var second = area.Execute(area.Preview(), mode: CleanMode.Manual);
                var again = Probe.One(second, "again.txt");
                Assert.Equal(ItemStatus.Protected, again.StatusCode);
                Assert.True(LegacyDisplay.Shows(again.Remark, "Organize.StillOpenTarget") || LegacyDisplay.Shows(again.Remark, "Organize.StillOpenCopy"), again.Remark);
                Assert.Contains(Probe.One(first, "again.txt").TargetPath, again.Remark);
                Assert.Equal(1, Directory.EnumerateFiles(area.Archive, "again.txt", SearchOption.AllDirectories)
                    .Count(file => !file.Contains(".dfo-staging", StringComparison.OrdinalIgnoreCase)));
                Assert.True(File.Exists(path));
                return again.Remark;
            }
            finally
            {
                Environment.SetEnvironmentVariable("DFO_TEST_MUTATE_BEFORE_DELETE", null);
            }
        });
    }

    [Fact]
    public void T136_acknowledge_allows_a_new_same_name_file()
    {
        Probe.Cross("T136", "人工确认处理后，新建同名文件再次整理", "旧记录不再阻止，新文件可以移动，旧目标仍在", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "fresh.txt", "old");
            Environment.SetEnvironmentVariable("DFO_TEST_MUTATE_BEFORE_DELETE", "1");
            ExecuteResult first;
            try
            {
                first = area.Execute(area.Preview());
            }
            finally
            {
                Environment.SetEnvironmentVariable("DFO_TEST_MUTATE_BEFORE_DELETE", null);
            }

            var oldTarget = Probe.One(first, "fresh.txt").TargetPath;
            Assert.Equal(1, area.History.AcknowledgeBatch(first.BatchFilePath));
            Assert.False(area.History.HasOpenMigration(path));
            File.Delete(path);
            WorkArea.WriteFile(area.Source, "fresh.txt", "new");
            var second = area.Execute(area.Preview());
            var item = Probe.One(second, "fresh.txt");
            Assert.Equal(ItemStatus.Success, item.StatusCode);
            Assert.Equal("new", File.ReadAllText(item.TargetPath));
            Assert.Equal("old", File.ReadAllText(oldTarget));
            return item.TargetPath;
        });
    }

    [Fact]
    public void T137_success_and_cancel_is_not_full_success()
    {
        Probe.Cross("T137", "同一批次 10 个成功、20 个取消、0 个失败", "不得记为完整成功", area =>
        {
            for (var i = 0; i < 30; i++)
                WorkArea.WriteFile(area.Source, "n" + i.ToString("00") + ".txt", "n");
            var seen = 0;
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeCopyFile = _ =>
                {
                    seen++;
                    if (seen == 11)
                        throw new OperationCanceledException("后面取消");
                }
            });
            var success = result.Items.Count(x => x.StatusCode == ItemStatus.Success);
            var cancelled = result.Items.Count(x => x.StatusCode == ItemStatus.Cancelled);
            var failed = result.Items.Count(x => x.StatusCode == ItemStatus.Failed);
            Assert.Equal(10, success);
            Assert.Equal(20, cancelled);
            Assert.Equal(0, failed);
            var entry = Assert.Single(area.History.List());
            Assert.Equal("CancelledPartial", entry.Summary);
            var classified = Classify(result);
            Assert.NotEqual(AutoRunKind.Success, classified.Kind);
            LegacyDisplay.Contains(classified.Detail, "已取消，部分项目已经完成");
            return entry.Summary + " " + classified.Detail;
        });
    }

    [Fact]
    public void T138_cancel_during_directory_delete_is_partial()
    {
        Probe.Cross("T138", "跨卷目录删除部分子文件后取消", "历史能识别清理过程中取消，不声称源数据完整保留", area =>
        {
            var root = Path.Combine(area.Source, "pack");
            WorkArea.WriteFile(root, "a.txt", "a");
            WorkArea.WriteFile(root, "b.txt", "b");
            WorkArea.WriteFile(root, "c.txt", "c");
            var files = 0;
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteEntry = file =>
                {
                    if (!File.Exists(file))
                        return;
                    files++;
                    if (files == 2)
                        throw new OperationCanceledException("清理中取消");
                }
            });
            var item = Probe.One(result, "pack");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "清理过程中取消");
            Assert.False(LegacyDisplay.Shows(item.Remark, "Phrase.TheSnapshotWasCheckedAgainThe"), item.Remark);
            Assert.True(Directory.Exists(root));
            var finding = area.History.InspectRecovery().Single(x => x.Source.Equals(root, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(MoveStages.Partial, finding.Stage);
            Assert.Equal("PartialComplete", Assert.Single(area.History.List()).Summary);
            return item.Remark;
        });
    }

    [Fact]
    public void T139_settings_cannot_save_archive_outside_isolation()
    {
        Evidence.Check("T139", "隔离模式通过设置把归档改到隔离范围外", "保存前阻止，不写入该目录", () =>
        {
            using var area = WorkArea.Create();
            var sim = Path.Combine(Path.GetTempPath(), "dfo-protected-sim");
            Directory.CreateDirectory(sim);
            var marker = Path.Combine(sim, "do-not-write.txt");
            if (File.Exists(marker))
                File.Delete(marker);
            var archive = new DirectoryInfo(@"D:\桌面归档");
            var archiveTime = archive.Exists ? archive.LastWriteTimeUtc : DateTime.MinValue;
            string error = string.Empty;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var data = Path.Combine(area.Logs, "runtime");
                    using (AppRuntime.OverrideForTest(data))
                    {
                        var dialog = new FrmSettings(area.Setting, new SettingService(Path.Combine(data, "Config", "settings.json")), new AutoStartService(null, @"Software\DesktopFileOrganizerTests\Isolated"), area.Source)
                        {
                            InteractiveErrors = false
                        };
                        dialog.SetArchiveForTest(sim);
                        dialog.SaveForTest();
                        Assert.Null(dialog.SavedSetting);
                        error = dialog.ErrorText;
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(20000));
            if (failure != null)
                throw failure;
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.False(File.Exists(marker));
            if (archive.Exists)
                Assert.Equal(archiveTime, archive.LastWriteTimeUtc);
            return error;
        });
    }

    private static AutoRunResult Classify(ExecuteResult result)
    {
        var method = typeof(FrmMain).GetMethod("ClassifyAuto", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return (AutoRunResult)method.Invoke(null, new object[] { result })!;
    }
}
