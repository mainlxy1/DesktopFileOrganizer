namespace DesktopFileOrganizer.Tests;

public class OrganizerMoveTests
{
    [Fact]
    public void T10_cross_volume_folder_move()
    {
        Probe.Cross("T10", "把普通文件夹从系统临时目录复制校验到另一块 NTFS 卷", "文件夹整体到达目标卷，来源消失，移动方式为跨卷校验复制", area =>
        {
            var folder = Path.Combine(area.Source, "资料");
            Directory.CreateDirectory(folder);
            WorkArea.WriteFile(folder, "a.txt", "alpha");
            var item = Probe.One(area.Execute(area.Preview()), "资料");
            Assert.Equal(ItemStatus.Success, item.StatusCode);
            Assert.Equal(MoveMethod.CrossVolumeVerifiedCopy, item.MoveMethod);
            Assert.Contains(Path.Combine(L.Segment(CategoryKey.Folders), "资料"), item.TargetPath);
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(item.TargetPath, "a.txt")));
            Assert.False(Directory.Exists(folder));
            Assert.False(string.Equals(NativeFileSystem.GetVolumeGuid(item.TargetPath), area.SourceVolume, StringComparison.OrdinalIgnoreCase));
            return item.TargetPath;
        });
    }

    [Fact]
    public void T11_nested_and_empty_directories_survive()
    {
        Probe.Cross("T11", "跨卷移动包含空目录和三层文件的文件夹", "相对目录和空目录都保留，文件没有被拆到分类目录", area =>
        {
            var root = Path.Combine(area.Source, "多层");
            Directory.CreateDirectory(Path.Combine(root, "empty"));
            WorkArea.WriteFile(Path.Combine(root, "a", "b"), "c.txt", "nested");
            var beforeDirs = Probe.RelativeDirectories(root);
            var item = Probe.One(area.Execute(area.Preview()), "多层");
            Assert.Equal(ItemStatus.Success, item.StatusCode);
            Assert.Equal(beforeDirs, Probe.RelativeDirectories(item.TargetPath));
            Assert.True(Directory.Exists(Path.Combine(item.TargetPath, "empty")));
            Assert.Equal("nested", File.ReadAllText(Path.Combine(item.TargetPath, "a", "b", "c.txt")));
            Assert.Single(Directory.EnumerateFiles(area.Archive, "c.txt", SearchOption.AllDirectories));
            return item.TargetPath;
        });
    }

    [Fact]
    public void T12_cross_volume_hashes_and_progress()
    {
        Probe.Cross("T12", "跨卷复制约 300KB 文件并记录复制进度", "移动前后每个文件 SHA256 相同，进度包含真实字节和当前文件", area =>
        {
            var root = Path.Combine(area.Source, "校验");
            WorkArea.WriteFile(root, "small.txt", "small");
            WorkArea.WriteFile(root, "large.bin", new string('q', 300 * 1024));
            var before = Probe.Hashes(root);
            var progress = new ListProgress();
            var preview = area.Preview();
            var result = area.Service.Execute(new ExecuteRequest
            {
                Items = preview.Items.Select(x => x.Clone()).ToList(),
                Setting = area.Setting.Clone(),
                SourceRoot = area.Source,
                PreviewSignature = preview.Signature,
                PreviewValid = true,
                Mode = CleanMode.Manual
            }, progress);
            var item = Probe.One(result, "校验");
            Assert.True(item.StatusCode == ItemStatus.Success, item.StatusText + " | " + item.Remark + " | " + item.ErrorMessage);
            var after = Probe.Hashes(item.TargetPath);
            Assert.Equal(before.Count, after.Count);
            foreach (var pair in before)
                Assert.Equal(pair.Value, after[pair.Key]);
            Assert.Contains(progress.Items, x => x.BytesDone > 0 && x.BytesTotal >= 300 * 1024 && x.CurrentFile.Contains("large.bin", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(progress.Items, x => x.StageCode == MoveStage.Copying);
            return "进度事件 " + progress.Items.Count + "，最大字节 " + progress.Items.Max(x => x.BytesDone);
        });
    }

    [Fact]
    public void T25_failed_copy_keeps_source()
    {
        Probe.Cross("T25", "真实跨卷复制开始前抛出异常", "状态为失败，源文件字节不变，目标文件不存在", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "keep.txt", "original");
            var hash = Evidence.Sha256(path);
            var preview = area.Preview();
            var planned = Probe.One(preview, "keep.txt").PlannedTargetPath;
            var result = area.Execute(preview, new SafeMoveHooks
            {
                BeforeCopyFile = _ => throw new InvalidOperationException("模拟复制中断")
            });
            var item = Probe.One(result, "keep.txt");
            Assert.Equal(ItemStatus.Failed, item.StatusCode);
            LegacyDisplay.Contains(item.ErrorMessage, "模拟复制中断");
            Assert.Equal(hash, Evidence.Sha256(path));
            Assert.False(File.Exists(planned));
            Assert.False(Directory.Exists(Path.Combine(area.Archive, ".dfo-staging")));
            return item.ErrorMessage;
        });
    }

    [Fact]
    public void T26_insufficient_space_keeps_source()
    {
        Probe.Cross("T26", "在真实跨卷路径上把可用空间注入为 0。没有写满磁盘", "复制开始前失败，源文件保留，目标文件不存在", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "space.txt", "space");
            var hash = Evidence.Sha256(path);
            var preview = area.Preview();
            var planned = Probe.One(preview, "space.txt").PlannedTargetPath;
            var result = area.Execute(preview, new SafeMoveHooks { FreeBytesOverride = _ => 0 });
            var item = Probe.One(result, "space.txt");
            Assert.Equal(ItemStatus.Failed, item.StatusCode);
            LegacyDisplay.Contains(item.ErrorMessage, "空间");
            Assert.Equal(hash, Evidence.Sha256(path));
            Assert.False(File.Exists(planned));
            return "注入可用空间 0。" + item.ErrorMessage;
        });
    }

    [Fact]
    public void T27_cancel_during_copy_keeps_source()
    {
        Probe.Cross("T27", "真实跨卷复制第一个文件前抛出取消", "状态为已取消，源文件保留，临时副本被清理", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "cancel.txt", "cancel");
            var hash = Evidence.Sha256(path);
            var preview = area.Preview();
            var planned = Probe.One(preview, "cancel.txt").PlannedTargetPath;
            var result = area.Execute(preview, new SafeMoveHooks
            {
                BeforeCopyFile = _ => throw new OperationCanceledException("模拟取消")
            });
            var item = Probe.One(result, "cancel.txt");
            Assert.Equal(ItemStatus.Cancelled, item.StatusCode);
            Assert.Equal(hash, Evidence.Sha256(path));
            Assert.False(File.Exists(planned));
            Assert.False(Directory.Exists(Path.Combine(area.Archive, ".dfo-staging")));
            return item.Remark;
        });
    }

    [Fact]
    public void T28_partial_when_source_delete_fails()
    {
        Probe.Cross("T28", "真实跨卷校验提交后，删除源之前抛出异常", "目标完整，源仍在，状态为部分完成而不是成功", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "partial.txt", "partial");
            var hash = Evidence.Sha256(path);
            var item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteSource = _ => throw new InvalidOperationException("模拟源清理失败")
            }), "partial.txt");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "模拟源清理失败");
            Assert.False(item.SourceDeleted);
            Assert.Equal(hash, Evidence.Sha256(path));
            Assert.Equal(hash, Evidence.Sha256(item.TargetPath));
            return item.Remark + " " + item.TargetPath;
        });
    }

    [Fact]
    public void T33_one_failure_does_not_stop_the_batch()
    {
        Probe.Cross("T33", "同一次真实跨卷批次中，只让其中一个文件在复制前失败", "失败项保留，另一个文件移动成功", area =>
        {
            var bad = WorkArea.WriteFile(area.Source, "fail.txt", "bad");
            WorkArea.WriteFile(area.Source, "good.txt", "good");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeCopyFile = path =>
                {
                    if (Path.GetFileName(path).Equals("fail.txt", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("模拟单个文件失败");
                }
            });
            var failed = Probe.One(result, "fail.txt");
            var good = Probe.MovedFile(result, "good.txt", "good");
            Assert.Equal(ItemStatus.Failed, failed.StatusCode);
            Assert.Equal("bad", File.ReadAllText(bad));
            Assert.Equal(MoveMethod.CrossVolumeVerifiedCopy, good.MoveMethod);
            return failed.ErrorMessage + "；成功 " + good.TargetPath;
        });
    }

    [Fact]
    public void T34_journal_is_durable_before_source_delete()
    {
        Probe.Cross("T34", "删除源之前读取已经刷盘的日志，然后抛出异常", "日志在源删除前已经包含 Committed，源文件仍可读取", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "trace.txt", "trace");
            string journal = string.Empty;
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteSource = _ =>
                {
                    journal = string.Join(Environment.NewLine, Directory.GetFiles(Path.Combine(area.Logs, "batches"), "*.journal.jsonl").Select(File.ReadAllText));
                    throw new InvalidOperationException("读取日志后中断");
                }
            });
            Assert.Contains("\"Stage\":\"Committed\"", journal);
            Assert.Contains("trace.txt", journal);
            Assert.Equal("trace", File.ReadAllText(path));
            Assert.Equal(ItemStatus.PartialComplete, Probe.One(result, "trace.txt").StatusCode);
            Assert.True(File.Exists(result.BatchFilePath));
            return "日志字节 " + journal.Length + "，批次 " + result.BatchId;
        });
    }

    [Fact]
    public void T35_undo_restores_cross_volume_move()
    {
        Probe.Cross("T35", "真实跨卷移动后按批次日志撤销", "文件回到原路径，归档副本消失，内容一致，不留下临时目录", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "undo.txt", "undo");
            var hash = Evidence.Sha256(path);
            var result = area.Execute(area.Preview());
            var moved = Probe.MovedFile(result, "undo.txt", "undo");
            var undo = area.History.Undo(result.BatchFilePath, null, CancellationToken.None);
            Assert.True(undo.Started);
            Assert.Equal(ItemStatus.Success, Assert.Single(undo.Items).Status);
            Assert.Equal(hash, Evidence.Sha256(path));
            Assert.False(File.Exists(moved.TargetPath));
            Assert.False(Directory.Exists(Path.Combine(area.Archive, ".dfo-staging")));
            Assert.False(Directory.Exists(Path.Combine(area.Source, ".dfo-staging")));
            return undo.Message;
        });
    }

    [Fact]
    public void T36_undo_does_not_overwrite_existing_source()
    {
        Evidence.Check("T36", "同卷移动后在原位置新建同名文件再撤销", "撤销失败，新文件和归档文件都保持原内容", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "undo.txt", "old");
            var result = area.Execute(area.Preview());
            var moved = Probe.MovedFile(result, "undo.txt", "old");
            File.WriteAllText(moved.SourcePath, "new");
            var undo = area.History.Undo(result.BatchFilePath, _ => true, CancellationToken.None);
            var outcome = Assert.Single(undo.Items);
            Assert.Equal(ItemStatus.Failed, outcome.Status);
            LegacyDisplay.Contains(outcome.Message, "未覆盖");
            Assert.Equal("new", File.ReadAllText(moved.SourcePath));
            Assert.Equal("old", File.ReadAllText(moved.TargetPath));
            return outcome.Message;
        });
    }

    [Fact]
    public void T40_preview_does_not_create_or_move()
    {
        Evidence.Check("T40", "只调用预览，不调用执行", "归档目录不存在，源文件哈希不变", () =>
        {
            using var area = WorkArea.Create();
            var path = WorkArea.WriteFile(area.Source, "a.pdf", "pdf");
            var hash = Evidence.Sha256(path);
            var preview = area.Preview();
            Assert.True(preview.Success);
            Assert.Equal(ItemStatus.PendingMove, Probe.One(preview, "a.pdf").StatusCode);
            Assert.False(Directory.Exists(area.Archive));
            Assert.Equal(hash, Evidence.Sha256(path));
            return "预览项目 " + preview.Items.Count;
        });
    }

    [Fact]
    public void T41_auto_mode_skips_ordinary_folders()
    {
        Evidence.Check("T41", "自动整理关闭文件夹选项后执行自动预览和自动批次", "普通文件移动，普通文件夹留在原地", () =>
        {
            using var area = WorkArea.Create();
            Assert.False(area.Setting.EnableAutoCleanFolders);
            WorkArea.WriteFile(area.Source, "a.pdf", "pdf");
            var folder = Path.Combine(area.Source, "资料");
            Directory.CreateDirectory(folder);
            WorkArea.WriteFile(folder, "b.txt", "b");
            var preview = area.Preview(CleanMode.Auto);
            var dir = Probe.One(preview, "资料");
            Assert.Equal(ItemStatus.Skipped, dir.StatusCode);
            Assert.False(dir.IsSelected);
            LegacyDisplay.Contains(dir.Remark, "未包含普通文件夹");
            var result = area.Execute(preview, mode: CleanMode.Auto);
            Probe.MovedFile(result, "a.pdf", "pdf");
            Assert.Equal(ItemStatus.Skipped, Probe.One(result, "资料").StatusCode);
            Assert.Equal("b", File.ReadAllText(Path.Combine(folder, "b.txt")));
            return dir.Remark;
        });
    }

    [Fact]
    public void T42_failed_scan_is_not_success()
    {
        Evidence.Check("T42", "对不存在的目录和文件路径调用预览", "预览失败且项目列表为空，不返回空的成功结果", () =>
        {
            using var area = WorkArea.Create();
            var missing = area.Service.Preview(area.Setting, Path.Combine(area.Source, "missing"), CleanMode.Manual);
            Assert.False(missing.Success);
            LegacyDisplay.Contains(missing.Error, "扫描失败");
            Assert.Empty(missing.Items);
            var file = WorkArea.WriteFile(area.Source, "a.txt", "a");
            var fileAsDir = area.Service.Preview(area.Setting, file, CleanMode.Manual);
            Assert.False(fileAsDir.Success);
            Assert.Empty(fileAsDir.Items);
            return missing.Error;
        });
    }

    [Fact]
    public void T44_incomplete_migration_can_be_identified()
    {
        Probe.Cross("T44", "制造源未删除的已提交迁移，以及未提交临时目录，然后执行恢复检查", "已提交项和未提交临时副本都不自动删除，源文件保留", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "partial.txt", "partial");
            var hash = Evidence.Sha256(path);
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteSource = _ => throw new InvalidOperationException("模拟异常退出")
            });
            var findings = area.History.InspectRecovery();
            var partial = Assert.Single(findings, x => x.Source.Equals(path, StringComparison.OrdinalIgnoreCase));
            LegacyDisplay.Contains(partial.Message, "已复制，源未完全清理");
            Assert.False(partial.CanDeleteStaging);
            Assert.Equal(0, area.History.CleanupUncommittedStaging(findings));
            Assert.Equal(hash, Evidence.Sha256(path));
            Assert.Equal(hash, Evidence.Sha256(Probe.One(result, "partial.txt").TargetPath));

            var leftoverSource = WorkArea.WriteFile(area.Source, "left.txt", "left");
            var staging = Path.Combine(area.Archive, ".dfo-staging", "manual", "copy");
            Directory.CreateDirectory(Path.GetDirectoryName(staging)!);
            File.Copy(leftoverSource, staging);
            var journal = Path.Combine(area.Logs, "batches", "manual.journal.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
            var wrong = new JournalLine
            {
                Time = DateTime.Now,
                ItemId = "left",
                Stage = MoveStages.Verified,
                Source = leftoverSource,
                Target = Path.Combine(area.Archive, "final.txt"),
                Staging = staging,
                ContentHash = "test"
            };
            File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(wrong, JsonHelper.CompactOptions) + Environment.NewLine);
            var mismatched = area.History.InspectRecovery();
            var blocked = Assert.Single(mismatched, x => x.Source.Equals(leftoverSource, StringComparison.OrdinalIgnoreCase));
            Assert.False(blocked.CanDeleteStaging);
            Assert.Equal(0, area.History.CleanupUncommittedStaging(mismatched));
            Assert.True(File.Exists(staging));
            wrong.ContentHash = new SafeMoveService().ComputeContentHash(staging, false);
            File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(wrong, JsonHelper.CompactOptions) + Environment.NewLine);
            var again = area.History.InspectRecovery();
            var staged = Assert.Single(again, x => x.Source.Equals(leftoverSource, StringComparison.OrdinalIgnoreCase));
            Assert.False(staged.CanDeleteStaging);
            Assert.Equal(0, area.History.CleanupUncommittedStaging(again));
            Assert.True(File.Exists(staging));
            Assert.Equal("left", File.ReadAllText(leftoverSource));
            return partial.Message;
        });
    }

    [Fact]
    public void T45_modified_archive_requires_confirmation()
    {
        Evidence.Check("T45", "同卷移动后修改归档内容，先拒绝确认再同意撤销", "未确认时不撤销；确认后恢复修改后的内容", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "changed.txt", "old");
            var result = area.Execute(area.Preview());
            var moved = Probe.MovedFile(result, "changed.txt", "old");
            File.WriteAllText(moved.TargetPath, "edited");
            var refused = area.History.Undo(result.BatchFilePath, _ => false, CancellationToken.None);
            Assert.Equal(ItemStatus.Skipped, Assert.Single(refused.Items).Status);
            Assert.False(File.Exists(moved.SourcePath));
            Assert.Equal("edited", File.ReadAllText(moved.TargetPath));
            var accepted = area.History.Undo(result.BatchFilePath, _ => true, CancellationToken.None);
            Assert.Equal(ItemStatus.Success, Assert.Single(accepted.Items).Status);
            Assert.Equal("edited", File.ReadAllText(moved.SourcePath));
            Assert.False(File.Exists(moved.TargetPath));
            return accepted.Message;
        });
    }

    [Fact]
    public void T46_alternate_stream_and_zone_identifier()
    {
        Evidence.Check("T46", "给 NTFS 文件写入 Zone.Identifier 和其他备用数据流", "只有下载标记的文件可整理，其他数据流受保护", () =>
        {
            using var area = WorkArea.Create();
            var zone = WorkArea.WriteFile(area.Source, "zone.txt", "zone");
            var other = WorkArea.WriteFile(area.Source, "stream.txt", "stream");
            File.WriteAllText(zone + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            File.WriteAllText(other + ":secret", "hidden");
            var preview = area.Preview();
            var zoneItem = Probe.One(preview, "zone.txt");
            var otherItem = Probe.One(preview, "stream.txt");
            Assert.Equal(ItemStatus.PendingMove, zoneItem.StatusCode);
            LegacyDisplay.Contains(zoneItem.Remark, "下载标记");
            Assert.Equal(ItemStatus.Protected, otherItem.StatusCode);
            LegacyDisplay.Contains(otherItem.Remark, "备用数据流");
            var moved = Probe.MovedFile(area.Execute(preview), "zone.txt", "zone");
            Assert.Equal("stream", File.ReadAllText(other));
            Assert.Equal("hidden", File.ReadAllText(other + ":secret"));
            return moved.Remark + "；" + otherItem.Remark;
        });
    }

    [Fact]
    public void T47_hard_link_is_protected()
    {
        const string id = "T47";
        const string method = "用 mklink /H 创建硬链接后预览";
        const string expected = "硬链接文件受保护且两个链接都还在";
        using var area = WorkArea.Create();
        var source = WorkArea.WriteFile(area.Source, "hard.txt", "hard");
        var link = Path.Combine(area.Source, "hard-link.txt");
        if (!WorkArea.Link("mklink /H \"" + link + "\" \"" + source + "\"", out var output))
        {
            Evidence.Skip(id, method, expected, "未能创建硬链接：" + output.Trim());
            return;
        }

        Evidence.Check(id, method, expected, () =>
        {
            var item = Probe.One(area.Preview(), "hard.txt");
            Assert.Equal(ItemStatus.Protected, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "硬链接");
            Assert.Equal("hard", File.ReadAllText(source));
            Assert.Equal("hard", File.ReadAllText(link));
            return item.Remark;
        });
    }

    [Fact]
    public void T48_zero_minutes_keeps_other_protection()
    {
        Evidence.Check("T48", "保护分钟数为 0 时检查快捷方式和未来时间", "快捷方式仍受保护，未来时间受保护，普通旧规则关闭后的新文件可以移动", () =>
        {
            using var area = WorkArea.Create(0);
            WorkArea.WriteFile(area.Source, "a.lnk", "lnk");
            var future = WorkArea.WriteFile(area.Source, "future.txt", "future");
            File.SetLastWriteTimeUtc(future, DateTime.UtcNow.AddHours(3));
            WorkArea.WriteFile(area.Source, "now.txt", "now");
            var preview = area.Preview();
            Assert.Equal(ItemStatus.Protected, Probe.One(preview, "a.lnk").StatusCode);
            LegacyDisplay.Contains(Probe.One(preview, "future.txt").Remark, "时间异常");
            var moved = Probe.MovedFile(area.Execute(preview), "now.txt", "now");
            Assert.Equal("future", File.ReadAllText(future));
            return moved.MoveMethod.ToString();
        });
    }

    [Fact]
    public void T51_legacy_log_cannot_be_undone()
    {
        Evidence.Check("T51", "写入缺少校验信息的旧版 JSON 数组并调用撤销", "历史记录标记为不可撤销，撤销不会报告成功", () =>
        {
            using var area = WorkArea.Create();
            var legacy = Path.Combine(area.Logs, "clean_old.json");
            File.WriteAllText(legacy, "[{\"Name\":\"a.txt\",\"Status\":\"成功\",\"SourcePath\":\"C:\\\\temp\\\\a.txt\",\"TargetPath\":\"D:\\\\temp\\\\a.txt\"}]");
            var entry = Assert.Single(area.History.List(), x => x.IsLegacy);
            Assert.False(entry.CanUndo);
            LegacyDisplay.Contains(entry.UndoBlockReason, "不能自动撤销");
            var undo = area.History.Undo(legacy, null, CancellationToken.None);
            Assert.False(undo.Started);
            Assert.Contains(L.Get("Phrase.TheOldLogLacksReliableRecovery"), undo.Message, StringComparison.Ordinal);
            Assert.False(LegacyDisplay.Shows(undo.Message, "Undo.Finished"), undo.Message);
            Assert.False(LegacyDisplay.Shows(undo.Message, "Undo.FinishedOne"), undo.Message);
            return entry.UndoBlockReason + "；" + undo.Message;
        });
    }
}
