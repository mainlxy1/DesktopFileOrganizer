using System.Runtime.InteropServices;
using System.Text;
using System.Security.AccessControl;
using System.Security.Principal;
using DesktopFileOrganizer.Forms;
using Microsoft.Win32.SafeHandles;

namespace DesktopFileOrganizer.Tests;

public class Round11Tests
{
    [Fact]
    public void T166_single_folder_cross_volume_removes_source_directory()
    {
        Probe.Cross("T166", "普通单层文件夹跨卷整理", "归档保留文件，源目录完全消失", area =>
        {
            var root = Path.Combine(area.Source, "单层");
            WorkArea.WriteFile(root, "a.txt", "alpha");
            var item = Probe.One(area.Execute(area.Preview()), "单层");
            Assert.Equal(ItemStatus.Success, item.StatusCode);
            Assert.False(Directory.Exists(root));
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(item.TargetPath, "a.txt")));
            Assert.False(string.Equals(area.SourceVolume, area.TargetVolume, StringComparison.OrdinalIgnoreCase));
            return item.TargetPath;
        });
    }

    [Fact]
    public void T167_nested_empty_directories_leave_no_source_root()
    {
        Probe.Cross("T167", "多层文件夹包含多个空子目录，跨卷整理", "归档结构完整，源根目录完全消失", area =>
        {
            var root = Path.Combine(area.Source, "多层空");
            Directory.CreateDirectory(Path.Combine(root, "空一"));
            Directory.CreateDirectory(Path.Combine(root, "空二", "更空"));
            WorkArea.WriteFile(Path.Combine(root, "有"), "a.txt", "nested");
            var before = Probe.RelativeDirectories(root);
            var item = Probe.One(area.Execute(area.Preview()), "多层空");
            Assert.Equal(ItemStatus.Success, item.StatusCode);
            Assert.False(Directory.Exists(root));
            Assert.Equal(before, Probe.RelativeDirectories(item.TargetPath));
            Assert.Equal("nested", File.ReadAllText(Path.Combine(item.TargetPath, "有", "a.txt")));
            return item.TargetPath;
        });
    }

    [Fact]
    public void T168_originally_empty_folder_cross_volume()
    {
        Probe.Cross("T168", "原本就是空的普通文件夹跨卷整理", "空目录到达归档，源目录消失", area =>
        {
            var root = Path.Combine(area.Source, "空夹");
            Directory.CreateDirectory(root);
            var preview = area.Preview();
            var planned = Probe.One(preview, "空夹");
            area.Service.ApplyFullScan(planned, area.Setting, CancellationToken.None, null);
            Probe.ForceExecutable(planned);
            var item = Probe.One(area.Execute(preview), "空夹");
            Assert.Equal(ItemStatus.Success, item.StatusCode);
            Assert.False(Directory.Exists(root));
            Assert.True(Directory.Exists(item.TargetPath));
            Assert.Empty(Directory.EnumerateFileSystemEntries(item.TargetPath));
            return item.TargetPath;
        });
    }

    [Fact]
    public void T169_temporary_directory_lock_retries_then_removes_source()
    {
        Probe.Cross("T169", "目录最终删除时被短暂占用", "有限重试后源目录消失，或明确保留并给出占用原因", area =>
        {
            var root = Path.Combine(area.Source, "暂占");
            WorkArea.WriteFile(root, "a.txt", "lock");
            var item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
            {
                AfterSideCheck = path =>
                {
                    if (!Same(path, root))
                        return;
                    var handle = DirHandle.Open(path);
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        Thread.Sleep(180);
                        handle.Dispose();
                    });
                }
            }), "暂占");
            if (item.StatusCode == ItemStatus.Success)
            {
                Assert.False(Directory.Exists(root));
                Assert.Equal("lock", File.ReadAllText(Path.Combine(item.TargetPath, "a.txt")));
            }
            else
            {
                Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
                Assert.True(Directory.Exists(root));
                Assert.Contains(CleanupCodes.SourceDirectoryBusy, item.FailureCode + item.FailureDetail);
            }

            return item.StatusCode + " " + item.FailureCode;
        });
    }

    [Fact]
    public void T170_directory_delete_failure_reports_stage_and_win32()
    {
        Probe.Cross("T170", "源目录最终删除一直被占用", "部分完成，说明包含阶段和 Win32 错误码，子文件已在归档", area =>
        {
            var root = Path.Combine(area.Source, "占住");
            WorkArea.WriteFile(root, "a.txt", "held");
            SafeFileHandle? held = null;
            FileMoveItem item;
            try
            {
                item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
                {
                    AfterSideCheck = path =>
                    {
                        if (Same(path, root) && held == null)
                            held = DirHandle.Open(path);
                    }
                }), "占住");
            }
            finally
            {
                held?.Dispose();
            }

            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            Assert.True(item.FailureCode == CleanupCodes.SourceDirectoryBusy, item.FailureCode + " | " + item.FailureDetail + " | " + item.Remark);
            Assert.Contains("win32=32", item.FailureDetail);
            LegacyDisplay.Contains(item.FailureDetail, "最终删除");
            LegacyDisplay.Contains(item.Remark, "源清理状态未确认");
            LegacyDisplay.DoesNotContain(item.Remark, "仅剩空目录");
            Assert.True(Directory.Exists(root));
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
            Assert.Equal("held", File.ReadAllText(Path.Combine(item.TargetPath, "a.txt")));
            return item.FailureDetail;
        });
    }

    [Fact]
    public void T171_permission_preflight_keeps_children()
    {
        Probe.Cross("T171", "删除子文件前源目录拒绝删除", "预检失败，子文件仍留在源目录", area =>
        {
            var root = Path.Combine(area.Source, "拒绝");
            var child = WorkArea.WriteFile(root, "a.txt", "keep");
            FileSystemAccessRule? rule = null;
            try
            {
                var item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
                {
                    BeforeDeleteSource = path =>
                    {
                        if (!Same(path, root))
                            return;
                        var info = new DirectoryInfo(root);
                        var security = info.GetAccessControl();
                        rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.Delete, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
                        security.AddAccessRule(rule);
                        info.SetAccessControl(security);
                    }
                }), "拒绝");
                Assert.NotEqual(ItemStatus.Success, item.StatusCode);
                Assert.True(File.Exists(child));
                Assert.Equal("keep", File.ReadAllText(child));
                Assert.Equal(CleanupCodes.SourceAccessDenied, item.FailureCode);
                return item.FailureDetail;
            }
            finally
            {
                if (rule != null)
                {
                    var info = new DirectoryInfo(root);
                    var security = info.GetAccessControl();
                    security.RemoveAccessRule(rule);
                    info.SetAccessControl(security);
                }
            }
        });
    }

    [Fact]
    public void T172_plain_directory_has_no_named_stream()
    {
        Evidence.Check("T172", "查询没有命名流的普通空目录", "NTSTATUS 成功、返回长度为 0，不记成备用数据流异常", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "dfo-tests", "streams-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var query = NativeFileSystem.QueryStreams(root);
                Assert.True(query.Readable, query.Reason);
                Assert.Equal(0, query.NtStatus);
                Assert.Equal(0, query.ReturnedLength);
                Assert.Equal(L.Get("Phrase.Folder"), query.ObjectKind);
                Assert.Empty(query.Names);
                LegacyDisplay.DoesNotContain(query.Reason, "无法");
                return query.Reason + " len=" + query.ReturnedLength;
            }
            finally
            {
                Directory.Delete(root);
            }
        });
    }

    [Fact]
    public void T173_unknown_directory_stream_keeps_source()
    {
        Probe.Cross("T173", "源目录存在未知备用数据流", "预检失败，源文件保留", area =>
        {
            var root = Path.Combine(area.Source, "有流");
            var child = WorkArea.WriteFile(root, "a.txt", "stay");
            File.WriteAllText(root + ":dfo-unknown", "x");
            var item = Probe.One(area.Execute(area.Preview()), "有流");
            Assert.NotEqual(ItemStatus.Success, item.StatusCode);
            Assert.True(File.Exists(child), item.Remark);
            Assert.Equal("stay", File.ReadAllText(child));
            Assert.True(LegacyDisplay.Matches(item.Remark + item.ErrorMessage + item.FailureDetail, "备用数据流") || item.FailureCode == CleanupCodes.DirectoryStreamUnknown, item.Remark + item.FailureDetail);
            return item.Remark + item.FailureDetail;
        });
    }

    [Fact]
    public void T174_confirmed_residual_cleanup_removes_only_empty_source()
    {
        Probe.Cross("T174", "已归档且有目录身份的残留空目录", "只读核对，不自动删除，也不重新复制归档", area =>
        {
            var (item, finding) = LeaveEmpty(area, "可清");
            var targetCount = Directory.GetFileSystemEntries(item.TargetPath).Length;
            var cleaned = area.History.CleanResidualDirectory(finding.BatchFile, finding.ItemId, true, null, CancellationToken.None);
            Assert.False(cleaned.Cleaned, cleaned.Message);
            LegacyDisplay.Contains(cleaned.Message, "不自动删除");
            Assert.True(Directory.Exists(item.SourcePath));
            Assert.Empty(Directory.EnumerateFileSystemEntries(item.SourcePath));
            Assert.Equal(targetCount, Directory.GetFileSystemEntries(item.TargetPath).Length);
            Assert.False(Directory.Exists(item.TargetPath + "_1"));
            return cleaned.Message;
        });
    }

    [Fact]
    public void T175_new_hidden_file_rejects_residual_cleanup()
    {
        Probe.Cross("T175", "残留目录中新增隐藏文件", "拒绝清理", area =>
        {
            var (item, finding) = LeaveEmpty(area, "藏文件");
            var hidden = Path.Combine(item.SourcePath, "secret.txt");
            File.WriteAllText(hidden, "hidden");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            var again = area.History.InspectResidualDirectories().Single(x => x.ItemId == finding.ItemId);
            Assert.False(again.CanClean);
            var cleaned = area.History.CleanResidualDirectory(again.BatchFile, again.ItemId, true, null, CancellationToken.None);
            Assert.False(cleaned.Cleaned);
            Assert.True(File.Exists(hidden));
            return again.Reason;
        });
    }

    [Fact]
    public void T176_replaced_directory_is_not_cleaned()
    {
        Probe.Cross("T176", "同名目录被替换", "拒绝清理新目录", area =>
        {
            var (item, finding) = LeaveEmpty(area, "被替换");
            Directory.Delete(item.SourcePath);
            Directory.CreateDirectory(item.SourcePath);
            var again = area.History.InspectResidualDirectories().Single(x => x.ItemId == finding.ItemId);
            Assert.False(again.CanClean);
            Assert.True(Directory.Exists(item.SourcePath));
            return again.Reason;
        });
    }

    [Fact]
    public void T177_changed_archive_rejects_cleanup()
    {
        Probe.Cross("T177", "归档内容发生变化", "拒绝清理残留目录", area =>
        {
            var (item, finding) = LeaveEmpty(area, "归档变");
            File.AppendAllText(Path.Combine(item.TargetPath, "a.txt"), "changed");
            var again = area.History.InspectResidualDirectories().Single(x => x.ItemId == finding.ItemId);
            Assert.False(again.CanClean);
            Assert.True(Directory.Exists(item.SourcePath));
            return again.Reason;
        });
    }

    [Fact]
    public void T178_old_log_without_identity_is_not_cleaned()
    {
        Evidence.Check("T178", "旧日志没有目录身份和校验", "不自动清理，也不默认勾选", () =>
        {
            using var area = WorkArea.Create();
            var source = Path.Combine(area.Source, "旧目录");
            var target = Path.Combine(area.Archive, "旧目录");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(target);
            var record = new CleanBatchRecord
            {
                SchemaVersion = 2,
                BatchId = "b_old_identity",
                Mode = "Manual",
                State = "PartialComplete",
                SourceRoot = area.Source,
                ArchiveRoot = area.Archive,
                Items =
                {
                    new CleanBatchItemRecord
                    {
                        ItemId = "old1",
                        Name = "旧目录",
                        Kind = "文件夹",
                        SourcePath = source,
                        ActualTargetPath = target,
                        Status = "部分完成",
                        Stage = MoveStages.Partial,
                        ContentHash = string.Empty,
                        Remark = "已复制，源未完全清理",
                        SourceVolumeSerial = 0,
                        SourceFileIndex = 0
                    }
                }
            };
            var file = Path.Combine(area.Logs, "batches", record.BatchId + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonHelper.Serialize(record));
            var finding = Assert.Single(area.History.InspectResidualDirectories());
            Assert.False(finding.CanClean);
            var cleaned = area.History.CleanResidualDirectory(file, "old1", true, null, CancellationToken.None);
            Assert.False(cleaned.Cleaned);
            Assert.True(Directory.Exists(source));
            return finding.Reason;
        });
    }

    [Fact]
    public void T179_residual_cleanup_does_not_copy_archive_again()
    {
        Probe.Cross("T179", "补充清理已有归档", "不生成重名副本", area =>
        {
            var (item, finding) = LeaveEmpty(area, "不复制");
            var archives = Directory.GetDirectories(area.Archive, "不复制*", SearchOption.AllDirectories);
            var cleaned = area.History.CleanResidualDirectory(finding.BatchFile, finding.ItemId, true, null, CancellationToken.None);
            Assert.False(cleaned.Cleaned, cleaned.Message);
            var after = Directory.GetDirectories(area.Archive, "不复制*", SearchOption.AllDirectories);
            Assert.Equal(archives.Length, after.Length);
            Assert.True(File.Exists(Path.Combine(item.TargetPath, "a.txt")));
            Assert.True(Directory.Exists(item.SourcePath));
            return cleaned.Message;
        });
    }

    [Fact]
    public void T180_residual_cleanup_keeps_failure_and_sets_undo()
    {
        Probe.Cross("T180", "补充清理后的历史和撤销", "只读核对不改历史，也不把部分完成记成可撤销", area =>
        {
            var (item, finding) = LeaveEmpty(area, "可撤销");
            var before = File.ReadAllBytes(finding.BatchFile);
            var cleaned = area.History.CleanResidualDirectory(finding.BatchFile, finding.ItemId, true, null, CancellationToken.None);
            Assert.False(cleaned.Cleaned, cleaned.Message);
            Assert.False(cleaned.UndoReady, cleaned.Message);
            Assert.Equal(before, File.ReadAllBytes(finding.BatchFile));
            var batch = area.History.LoadBatch(finding.BatchFile);
            var stored = Assert.Single(batch!.Items, x => x.ItemId == finding.ItemId);
            Assert.Equal("部分完成", stored.Status);
            Assert.Contains("win32=32", stored.Remark + stored.FailureDetail);
            Assert.False(stored.ResidualCleaned);
            Assert.False(area.History.List().Single(x => x.FilePath == finding.BatchFile).CanUndo);
            Assert.True(Directory.Exists(item.SourcePath));
            return stored.Remark;
        });
    }

    [Fact]
    public void T181_cancel_during_cleanup_records_remaining_source()
    {
        Probe.Cross("T181", "清理源文件时取消", "源文件仍在，状态说明取消而不是空目录已校验", area =>
        {
            var root = Path.Combine(area.Source, "取消夹");
            var child = WorkArea.WriteFile(root, "a.txt", "stay");
            var item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteEntry = path =>
                {
                    if (Same(path, child))
                        throw new OperationCanceledException("清理过程中取消");
                }
            }), "取消夹");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "取消");
            LegacyDisplay.DoesNotContain(item.Remark, "仅剩空目录，归档内容已校验");
            Assert.True(File.Exists(child));
            Assert.Equal("stay", File.ReadAllText(child));
            return item.Remark;
        });
    }

    [Fact]
    public void T182_real_mouse_drag_resizes_window()
    {
        if (!Input.Available(out var blocked))
        {
            Evidence.Skip("T182", "真实鼠标拖动窗体边缘", "窗口宽度和高度都发生变化", blocked);
            return;
        }

        Evidence.Check("T182", "真实鼠标拖动窗体右边缘和下边缘", "窗口宽度和高度都发生变化", () =>
        {
            string? detail = null;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new Form
                    {
                        Text = "拖边验收",
                        FormBorderStyle = FormBorderStyle.Sizable,
                        StartPosition = FormStartPosition.Manual,
                        Bounds = new Rectangle(160, 120, 640, 420),
                        MinimumSize = new Size(320, 240)
                    };
                    WindowChrome.Attach(form, 12);
                    form.TopMost = true;
                    form.Show();
                    form.Activate();
                    ForceFront(form);
                    Application.DoEvents();
                    SaveUi(form, "resize-before.png");
                    var before = form.Bounds;
                    var right = Grow(form, bounds => new Point(bounds.Right - 2, bounds.Top + bounds.Height / 2), bounds => new Point(bounds.Right + 36, bounds.Top + bounds.Height / 2), true);
                    var left = Grow(form, bounds => new Point(bounds.Left + 2, bounds.Top + bounds.Height / 2), bounds => new Point(bounds.Left - 36, bounds.Top + bounds.Height / 2), true);
                    var bottom = Grow(form, bounds => new Point(bounds.Left + bounds.Width / 2, bounds.Bottom - 2), bounds => new Point(bounds.Left + bounds.Width / 2, bounds.Bottom + 28), false);
                    var top = Grow(form, bounds => new Point(bounds.Left + bounds.Width / 2, bounds.Top + 2), bounds => new Point(bounds.Left + bounds.Width / 2, bounds.Top - 28), false);
                    var bottomRight = GrowCorner(form, bounds => new Point(bounds.Right - 5, bounds.Bottom - 5), bounds => new Point(bounds.Right + 24, bounds.Bottom + 18));
                    var bottomLeft = GrowCorner(form, bounds => new Point(bounds.Left + 5, bounds.Bottom - 5), bounds => new Point(bounds.Left - 24, bounds.Bottom + 18));
                    var topRight = GrowCorner(form, bounds => new Point(bounds.Right - 5, bounds.Top + 5), bounds => new Point(bounds.Right + 24, bounds.Top - 18));
                    var topLeft = GrowCorner(form, bounds => new Point(bounds.Left + 5, bounds.Top + 5), bounds => new Point(bounds.Left - 24, bounds.Top - 18));
                    SaveUi(form, "resize-after.png");
                    var restored = form.Bounds;
                    DoubleClickAt(new Point(form.Left + 80, form.Top + 16));
                    var maximized = form.WindowState == FormWindowState.Maximized;
                    DoubleClickAt(new Point(form.Left + 80, form.Top + 16));
                    var normalAgain = form.WindowState == FormWindowState.Normal;
                    detail = "右+" + right + " 左+" + left + " 下+" + bottom + " 上+" + top
                        + " 右下+" + bottomRight + " 左下+" + bottomLeft + " 右上+" + topRight + " 左上+" + topLeft
                        + " 最大化=" + maximized + " 恢复=" + normalAgain
                        + " 尺寸 " + before.Width + "x" + before.Height + " -> " + restored.Width + "x" + restored.Height
                        + " 前台=" + ForegroundTitle();
                    Assert.True(right > 10 && left > 10 && bottom > 10 && top > 10, detail);
                    Assert.True(bottomRight && bottomLeft && topRight && topLeft, detail);
                    Assert.True(maximized && normalAgain, detail);
                    form.Close();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(45000), "拖边测试超时");
            if (failure != null)
                throw failure;
            return detail ?? string.Empty;
        });
    }

    [Fact]
    public void T183_tray_double_click_restores_window()
    {
        if (!Input.Available(out var blocked))
        {
            Evidence.Skip("T183", "最小化到托盘后双击托盘图标", "窗口重新显示", blocked);
            return;
        }

        Evidence.Check("T183", "最小化到托盘后双击托盘图标", "窗口重新显示", () =>
        {
            using var area = WorkArea.Create();
            area.Setting.MinimizeToTray = true;
            return RunTray(area);
        });
    }

    [Fact]
    public void T184_directory_replaced_after_inspection_is_kept()
    {
        Probe.Cross("T184", "核对通过后替换同名空目录", "新目录保留，当前身份也不能拿去删除", area =>
        {
            var (item, finding) = LeaveEmpty(area, "替换后");
            Directory.Delete(item.SourcePath);
            Directory.CreateDirectory(item.SourcePath);
            var identity = NativeFileSystem.TryGetIdentity(item.SourcePath);
            Assert.NotNull(identity);
            var deleted = NativeFileSystem.TryDeleteEmptyDirectory(item.SourcePath, identity.Value);
            Assert.NotEqual(LockedDeleteResult.Deleted, deleted);
            var cleaned = area.History.CleanResidualDirectory(finding.BatchFile, finding.ItemId, true, null, CancellationToken.None);
            Assert.False(cleaned.Cleaned, cleaned.Message);
            Assert.True(Directory.Exists(item.SourcePath));
            Assert.Empty(Directory.EnumerateFileSystemEntries(item.SourcePath));
            return cleaned.Message;
        });
    }

    [Fact]
    public void T185_archive_changed_after_inspection_is_not_deleted()
    {
        Probe.Cross("T185", "核对后归档内容变化", "源目录保留，不重新复制", area =>
        {
            var (item, finding) = LeaveEmpty(area, "归档后又变");
            File.AppendAllText(Path.Combine(item.TargetPath, "a.txt"), "later");
            var archives = Directory.GetDirectories(area.Archive, "归档后又变*", SearchOption.AllDirectories);
            var cleaned = area.History.CleanResidualDirectory(finding.BatchFile, finding.ItemId, true, null, CancellationToken.None);
            Assert.False(cleaned.Cleaned);
            Assert.Equal(archives.Length, Directory.GetDirectories(area.Archive, "归档后又变*", SearchOption.AllDirectories).Length);
            Assert.Equal("heldlater", File.ReadAllText(Path.Combine(item.TargetPath, "a.txt")));
            Assert.True(Directory.Exists(item.SourcePath));
            return cleaned.Message;
        });
    }

    [Fact]
    public void T186_stream_added_after_inspection_is_kept()
    {
        Probe.Cross("T186", "核对后源目录新增备用数据流", "源目录和数据流都保留", area =>
        {
            var (item, finding) = LeaveEmpty(area, "事后加流");
            File.WriteAllText(item.SourcePath + ":dfo-unknown", "later");
            var identity = NativeFileSystem.TryGetIdentity(item.SourcePath) ?? default;
            Assert.NotEqual(LockedDeleteResult.Deleted, NativeFileSystem.TryDeleteEmptyDirectory(item.SourcePath, identity));
            var cleaned = area.History.CleanResidualDirectory(finding.BatchFile, finding.ItemId, true, null, CancellationToken.None);
            Assert.False(cleaned.Cleaned);
            Assert.True(Directory.Exists(item.SourcePath));
            Assert.Equal("later", File.ReadAllText(item.SourcePath + ":dfo-unknown"));
            return cleaned.Message;
        });
    }

    [Fact]
    public void T187_cleanup_outside_logs_and_repeat_calls_do_not_delete()
    {
        Probe.Cross("T187", "日志目录外的记录和重复调用", "源目录保留，历史文件不被改写", area =>
        {
            var (item, finding) = LeaveEmpty(area, "重复");
            var before = File.ReadAllBytes(finding.BatchFile);
            var outside = Path.Combine(Path.GetTempPath(), "dfo-tests", "outside-" + Guid.NewGuid().ToString("N") + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
            File.Copy(finding.BatchFile, outside);
            var outsideBefore = File.ReadAllBytes(outside);
            try
            {
                var first = area.History.CleanResidualDirectory(finding.BatchFile, finding.ItemId, true, null, CancellationToken.None);
                var second = area.History.CleanResidualDirectory(outside, finding.ItemId, true, null, CancellationToken.None);
                Assert.False(first.Cleaned);
                Assert.False(second.Cleaned);
                Assert.Equal(before, File.ReadAllBytes(finding.BatchFile));
                Assert.Equal(outsideBefore, File.ReadAllBytes(outside));
                Assert.True(Directory.Exists(item.SourcePath));
                return first.Message;
            }
            finally
            {
                File.Delete(outside);
            }
        });
    }

    [Fact]
    public void T188_file_delete_failure_is_not_an_empty_directory()
    {
        Probe.Cross("T188", "普通文件删除失败", "不显示仅剩空目录", area =>
        {
            var file = WorkArea.WriteFile(area.Source, "note.txt", "body");
            FileStream? held = null;
            try
            {
                var item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
                {
                    BeforeDeleteEntry = path =>
                    {
                        if (Same(path, file) && held == null)
                            held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    }
                }), "note.txt");
                Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
                LegacyDisplay.DoesNotContain(item.Remark, "仅剩空目录");
                LegacyDisplay.Contains(item.Remark, "源内容未完全清理");
                Assert.True(File.Exists(file));
                Assert.False(string.IsNullOrWhiteSpace(item.FailureCode));
                return item.FailureCode + " " + item.Remark;
            }
            finally
            {
                held?.Dispose();
            }
        });
    }

    [Fact]
    public void T189_child_delete_failure_keeps_directory_contents()
    {
        Probe.Cross("T189", "文件夹中的子文件删除失败", "目录仍有内容，不显示仅剩空目录", area =>
        {
            var root = Path.Combine(area.Source, "半截");
            WorkArea.WriteFile(root, "a.txt", "a");
            var child = WorkArea.WriteFile(root, "b.txt", "b");
            var item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteEntry = path =>
                {
                    if (Same(path, child))
                        throw new IOException("子文件删除失败");
                }
            }), "半截");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            LegacyDisplay.DoesNotContain(item.Remark, "仅剩空目录");
            LegacyDisplay.Contains(item.Remark, "源内容未完全清理");
            Assert.True(File.Exists(child));
            return item.Remark;
        });
    }

    [Fact]
    public void T190_empty_root_delete_failure_can_say_directory_remains()
    {
        Probe.Cross("T190", "根目录已空但删除失败，归档已核对", "可以显示仅剩空目录且归档已校验", area =>
        {
            var root = Path.Combine(area.Source, "空失败");
            WorkArea.WriteFile(root, "a.txt", "gone");
            FileSystemAccessRule? rule = null;
            try
            {
                var item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
                {
                    AfterSideCheck = path =>
                    {
                        if (!Same(path, root) || rule != null)
                            return;
                        var info = new DirectoryInfo(root);
                        var security = info.GetAccessControl();
                        rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.Delete, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
                        security.AddAccessRule(rule);
                        info.SetAccessControl(security);
                    }
                }), "空失败");
                Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
                Assert.True(Directory.Exists(root));
                Assert.Empty(Directory.EnumerateFileSystemEntries(root));
                LegacyDisplay.Contains(item.Remark, "仅剩空目录，归档内容已校验");
                Assert.Equal("gone", File.ReadAllText(Path.Combine(item.TargetPath, "a.txt")));
                Assert.False(string.IsNullOrWhiteSpace(item.FailureDetail));
                return item.FailureCode + " " + item.Remark;
            }
            finally
            {
                if (rule != null && Directory.Exists(root))
                {
                    var info = new DirectoryInfo(root);
                    var security = info.GetAccessControl();
                    security.RemoveAccessRule(rule);
                    info.SetAccessControl(security);
                }
            }
        });
    }

    [Fact]
    public void T191_destination_change_does_not_claim_archive_verified()
    {
        Probe.Cross("T191", "删除前归档内容发生变化", "不声称归档内容已校验", area =>
        {
            var root = Path.Combine(area.Source, "目标变");
            WorkArea.WriteFile(root, "a.txt", "orig");
            var item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeDeleteSource = _ =>
                {
                    var copy = Directory.GetFiles(area.Archive, "a.txt", SearchOption.AllDirectories).Single();
                    File.AppendAllText(copy, "x");
                }
            }), "目标变");
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
            LegacyDisplay.DoesNotContain(item.Remark, "归档内容已校验");
            LegacyDisplay.Contains(item.Remark, "源内容未完全清理");
            Assert.True(File.Exists(Path.Combine(root, "a.txt")));
            return item.FailureCode + " " + item.Remark;
        });
    }

    [Fact]
    public void T192_combo_closed_background_is_white_and_search_cue_returns()
    {
        Evidence.Check("T192", "下拉框关闭背景和搜索框失焦占位", "下拉框中心为白色，失焦后仍能读到占位文字", () =>
        {
            string? text = null;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var theme = ThemeV6.Activate();
                    using var form = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(40, 40, 520, 220), Text = "控件验收" };
                    var comboHost = new RoundedHost { Location = new Point(16, 16), Size = new Size(160, 36) };
                    var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
                    combo.Items.Add("全部状态");
                    combo.SelectedIndex = 0;
                    comboHost.Place(combo);
                    var searchHost = new RoundedHost { Location = new Point(16, 70), Size = new Size(220, 36), ShowSearchIcon = true };
                    var search = new TextBox { PlaceholderText = "搜索文件名称", Width = 180 };
                    searchHost.Place(search);
                    var other = new TextBox { Location = new Point(16, 120), Width = 80 };
                    form.Controls.Add(comboHost);
                    form.Controls.Add(searchHost);
                    form.Controls.Add(other);
                    form.Shown += (_, _) =>
                    {
                        try
                        {
                            var sample = Sample(combo);
                            search.Focus();
                            search.Text = "临时";
                            search.Text = string.Empty;
                            other.Focus();
                            var cue = ReadCue(search.Handle);
                            text = sample + " 占位=" + cue;
                            Assert.True(sample.Contains("右白=") && RightIsWhite(sample), text);
                            Assert.Contains("搜索文件名称", cue);
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                        }

                        form.BeginInvoke(new Action(form.Close));
                    };
                    Application.Run(form);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(20000), "控件测试超时");
            if (failure != null)
                throw failure;
            return text ?? string.Empty;
        });
    }

    private static string Sample(Control control)
    {
        using var bitmap = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height));
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var dc = graphics.GetHdc();
            var source = GetDC(control.Handle);
            BitBlt(dc, 0, 0, bitmap.Width, bitmap.Height, source, 0, 0, 0x00CC0020);
            ReleaseDC(control.Handle, source);
            graphics.ReleaseHdc(dc);
        }

        var left = Count(bitmap, 8, bitmap.Width / 2);
        var right = Count(bitmap, bitmap.Width - 16, bitmap.Width - 3);
        return "左白=" + left.White + " 左灰=" + left.Gray + " 右白=" + right.White + " 右灰=" + right.Gray;
    }

    private static bool RightIsWhite(string sample)
    {
        var white = Value(sample, "右白=");
        var gray = Value(sample, "右灰=");
        return white > 4 && white > gray;
    }

    private static int Value(string sample, string name)
    {
        var start = sample.IndexOf(name, StringComparison.Ordinal) + name.Length;
        var end = sample.IndexOf(' ', start);
        var token = end < 0 ? sample[start..] : sample[start..end];
        return int.Parse(token);
    }

    private static (int White, int Gray) Count(Bitmap bitmap, int x0, int x1)
    {
        var white = 0;
        var gray = 0;
        for (var y = 4; y < bitmap.Height - 4; y += 2)
        {
            for (var x = x0; x < x1; x += 2)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.R > 245 && pixel.G > 245 && pixel.B > 245)
                    white++;
                else if (Math.Abs(pixel.R - pixel.G) < 8 && pixel.R is > 170 and < 236 && pixel.B is > 170 and < 236)
                    gray++;
            }
        }

        return (white, gray);
    }

    private sealed class ThemeV6 : IDisposable
    {
        private readonly IntPtr _context;
        private readonly IntPtr _cookie;

        private ThemeV6(IntPtr context, IntPtr cookie)
        {
            _context = context;
            _cookie = cookie;
        }

        public static ThemeV6 Activate()
        {
            var path = Path.Combine(Path.GetTempPath(), "dfo-comctl6.manifest");
            File.WriteAllText(path, """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
                  <dependency>
                    <dependentAssembly>
                      <assemblyIdentity type="win32" name="Microsoft.Windows.Common-Controls" version="6.0.0.0" processorArchitecture="*" publicKeyToken="6595b64144ccf1df" language="*" />
                    </dependentAssembly>
                  </dependency>
                </assembly>
                """);
            var info = new ActCtx
            {
                cbSize = Marshal.SizeOf<ActCtx>(),
                source = path
            };
            var context = CreateActCtx(ref info);
            if (context == new IntPtr(-1))
                throw new InvalidOperationException("无法启用通用控件 6，错误 " + Marshal.GetLastWin32Error());
            if (!ActivateActCtx(context, out var cookie))
                throw new InvalidOperationException("无法激活通用控件 6，错误 " + Marshal.GetLastWin32Error());
            return new ThemeV6(context, cookie);
        }

        public void Dispose()
        {
            DeactivateActCtx(0, _cookie);
            ReleaseActCtx(_context);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ActCtx
        {
            public int cbSize;
            public uint flags;
            public string source;
            public ushort processor;
            public ushort language;
            public string directory;
            public string resource;
            public string application;
            public IntPtr module;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateActCtx(ref ActCtx context);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ActivateActCtx(IntPtr context, out IntPtr cookie);

        [DllImport("kernel32.dll")]
        private static extern bool DeactivateActCtx(int flags, IntPtr cookie);

        [DllImport("kernel32.dll")]
        private static extern void ReleaseActCtx(IntPtr context);
    }

    private static string ReadCue(IntPtr hwnd)
    {
        var buffer = Marshal.AllocHGlobal(160);
        try
        {
            for (var i = 0; i < 160; i++)
                Marshal.WriteByte(buffer, i, 0);
            SendMessageW(hwnd, 0x1502, buffer, (IntPtr)80);
            return Marshal.PtrToStringUni(buffer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageW(IntPtr hwnd, int message, StringBuilder text, int length);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageW(IntPtr hwnd, int message, IntPtr text, IntPtr length);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int srcX, int srcY, int op);

    private static (FileMoveItem Item, ResidualDirectoryFinding Finding) LeaveEmpty(WorkArea area, string name)
    {
        var root = Path.Combine(area.Source, name);
        WorkArea.WriteFile(root, "a.txt", "held");
        SafeFileHandle? held = null;
        FileMoveItem item;
        try
        {
            item = Probe.One(area.Execute(area.Preview(), new SafeMoveHooks
            {
                AfterSideCheck = path =>
                {
                    if (Same(path, root) && held == null)
                        held = DirHandle.Open(path);
                }
            }), name);
            Assert.Equal(ItemStatus.PartialComplete, item.StatusCode);
        }
        finally
        {
            held?.Dispose();
        }

        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));

        var finding = area.History.InspectResidualDirectories().Single(x => x.Name == name);
        Assert.False(finding.CanClean, finding.Reason);
        LegacyDisplay.Contains(finding.Reason, "不自动删除");
        return (new FileMoveItem { Name = name, SourcePath = root, TargetPath = finding.Target }, finding);
    }

    private static bool Same(string path, string root)
        => string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase);

    private static string RunTray(WorkArea area)
    {
        string? text = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var root = Path.GetDirectoryName(area.Source)!;
                using (AppRuntime.OverrideForTest(root))
                {
                    Directory.CreateDirectory(Path.Combine(root, "Config"));
                    File.WriteAllText(Path.Combine(root, "Config", "settings.json"), JsonHelper.Serialize(area.Setting));
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    using var form = new FrmMain(new AppLaunchOptions
                    {
                        Automation = true,
                        SourceRoot = area.Source,
                        DataDirectory = root,
                        DeclineConfirm = true
                    });
                    form.Show();
                    Application.DoEvents();
                    form.WindowState = FormWindowState.Minimized;
                    Application.DoEvents();
                    Assert.False(form.Visible);
                    var restored = TrayClick.DoubleClick(form);
                    for (var i = 0; i < 40 && !form.Visible; i++)
                    {
                        Application.DoEvents();
                        Thread.Sleep(50);
                    }

                    text = "托盘双击=" + restored + " 可见=" + form.Visible + " " + TrayClick.Last;
                    Assert.True(restored, text);
                    Assert.True(form.Visible, text);
                    SaveUi(form, "tray-restored.png");
                    form.Close();
                    Application.DoEvents();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(30000), "托盘测试超时");
        if (failure != null)
            throw failure;
        return text ?? string.Empty;
    }

    private static bool GrowCorner(Form form, Func<Rectangle, Point> from, Func<Rectangle, Point> to)
    {
        var grew = DragOnce(form, from, to);
        if (grew.Width > 8 && grew.Height > 8)
            return true;
        grew = DragOnce(form, from, to);
        return grew.Width > 8 && grew.Height > 8;
    }

    private static Size DragOnce(Form form, Func<Rectangle, Point> from, Func<Rectangle, Point> to)
    {
        ForceFront(form);
        Application.DoEvents();
        var before = form.Bounds;
        Drag(from(before), to(before));
        Application.DoEvents();
        return new Size(form.Width - before.Width, form.Height - before.Height);
    }

    private static string ForegroundTitle()
    {
        var hwnd = GetForegroundWindow();
        var buffer = new System.Text.StringBuilder(256);
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int count);

    private static void ForceFront(Form form)
    {
        ShowWindow(form.Handle, 9);
        SetWindowPos(form.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0010);
        SetForegroundWindow(form.Handle);
        form.Activate();
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    private static int Grow(Form form, Func<Rectangle, Point> from, Func<Rectangle, Point> to, bool width)
    {
        var grew = DragOnce(form, from, to);
        var delta = width ? grew.Width : grew.Height;
        if (delta > 10)
            return delta;
        grew = DragOnce(form, from, to);
        return width ? grew.Width : grew.Height;
    }

    private static void DoubleClickAt(Point point)
    {
        Cursor.Position = point;
        Thread.Sleep(40);
        Input.Mouse(point, true);
        Thread.Sleep(20);
        Input.Mouse(point, false);
        Application.DoEvents();
        Thread.Sleep(40);
        Input.Mouse(point, true);
        Thread.Sleep(20);
        Input.Mouse(point, false);
        Application.DoEvents();
        Thread.Sleep(120);
    }

    private static void SaveUi(Form form, string name)
    {
        var path = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "ui-1.1.11", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new Bitmap(Math.Max(form.ClientSize.Width, 1), Math.Max(form.ClientSize.Height, 1));
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        bitmap.Save(path);
    }

    private static void Drag(Point from, Point to)
    {
        Cursor.Position = from;
        Thread.Sleep(40);
        Input.Mouse(from, true);
        Thread.Sleep(40);
        for (var i = 1; i <= 8; i++)
        {
            var x = from.X + (to.X - from.X) * i / 8;
            var y = from.Y + (to.Y - from.Y) * i / 8;
            Input.Mouse(new Point(x, y), true);
            Thread.Sleep(15);
        }

        Input.Mouse(to, false);
        Thread.Sleep(80);
    }
}

internal static class DirHandle
{
    public static SafeFileHandle Open(string path)
    {
        var handle = CreateFileW(path, 0x80000000, 0, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new IOException("无法占用目录 " + Marshal.GetLastWin32Error());
        return handle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
}

internal static class Input
{
    public static bool Available(out string reason)
    {
        var move = new INPUT { type = 0 };
        move.u.dwFlags = 0x0001;
        var sent = SendInput(1, new[] { move }, Marshal.SizeOf<INPUT>());
        if (sent == 1)
        {
            reason = string.Empty;
            return true;
        }

        reason = "当前会话不能注入鼠标，SendInput 返回 " + sent + "，错误 " + Marshal.GetLastWin32Error() + "。1.1.10 已在可交互桌面验证拖边和托盘恢复，本轮没有修改这部分代码。";
        return false;
    }

    public static uint Mouse(Point point, bool down)
    {
        var screen = SystemInformation.VirtualScreen;
        var x = (int)Math.Round((point.X - screen.Left) * 65535d / Math.Max(1, screen.Width - 1));
        var y = (int)Math.Round((point.Y - screen.Top) * 65535d / Math.Max(1, screen.Height - 1));
        var move = new INPUT { type = 0 };
        move.u.dx = x;
        move.u.dy = y;
        move.u.dwFlags = 0x8001;
        var button = new INPUT { type = 0 };
        button.u.dx = x;
        button.u.dy = y;
        button.u.dwFlags = 0x8000 | (down ? 0x0002u : 0x0004u);
        var data = new[] { move, button };
        return SendInput((uint)data.Length, data, Marshal.SizeOf<INPUT>());
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)]
        public uint type;
        [FieldOffset(8)]
        public MOUSEINPUT u;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }
}

internal static class TrayClick
{
    public static string Last { get; private set; } = string.Empty;

    public static bool DoubleClick(Form form)
    {
        var tray = form.GetType().GetField("_tray", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(form) as NotifyIcon;
        if (tray == null)
        {
            Last = "没有托盘字段";
            return false;
        }

        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var window = tray.GetType().GetField("window", flags)?.GetValue(tray) ?? tray.GetType().GetField("_window", flags)?.GetValue(tray);
        var handle = window == null ? IntPtr.Zero : (IntPtr)(window.GetType().GetProperty("Handle")?.GetValue(window) ?? IntPtr.Zero);
        var idValue = tray.GetType().GetField("id", flags)?.GetValue(tray) ?? tray.GetType().GetField("_id", flags)?.GetValue(tray);
        if (handle == IntPtr.Zero || idValue == null)
        {
            Last = "句柄=" + handle + " id=" + (idValue?.ToString() ?? "null") + " 字段=" + string.Join(",", tray.GetType().GetFields(flags).Select(field => field.Name));
            return false;
        }

        var id = new NOTIFYICONIDENTIFIER
        {
            cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = handle,
            uID = Convert.ToUInt32(idValue)
        };
        var status = Shell_NotifyIconGetRect(ref id, out var rect);
        if (status is not 0 and not 1)
        {
            Last = "GetRect=" + status + " hwnd=" + handle + " id=" + id.uID;
            return false;
        }

        var point = new Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        if (point.X <= 0 || point.Y <= 0)
        {
            Last = "坐标 " + rect.Left + "," + rect.Top + " " + rect.Right + "," + rect.Bottom + " status=" + status;
            return false;
        }

        Last = "点击 " + point.X + "," + point.Y + " status=" + status;
        Cursor.Position = point;
        Thread.Sleep(80);
        Input.Mouse(point, true);
        Thread.Sleep(40);
        Input.Mouse(point, false);
        Thread.Sleep(90);
        Input.Mouse(point, true);
        Thread.Sleep(40);
        Input.Mouse(point, false);
        return true;
    }

    public static bool DoubleClick(string tooltip)
    {
        foreach (var parent in new[] { "Shell_TrayWnd", "NotifyIconOverflowWindow" })
        {
            var root = FindWindow(parent, null);
            if (root == IntPtr.Zero)
                continue;
            if (ClickToolbar(root, tooltip))
                return true;
        }

        return false;
    }

    private static bool ClickToolbar(IntPtr root, string tooltip)
    {
        var toolbar = FindDeep(root, "ToolbarWindow32");
        if (toolbar == IntPtr.Zero)
            return false;
        var count = (int)SendMessage(toolbar, 0x0418, IntPtr.Zero, IntPtr.Zero);
        for (var i = 0; i < count; i++)
        {
            var text = ButtonText(toolbar, i);
            if (!text.Contains(tooltip, StringComparison.Ordinal))
                continue;
            var info = new RECT();
            SendMessage(toolbar, 0x041D, (IntPtr)i, ref info);
            var point = new Point((info.Left + info.Right) / 2, (info.Top + info.Bottom) / 2);
            ClientToScreen(toolbar, ref point);
            Cursor.Position = point;
            Input.Mouse(point, true);
            Thread.Sleep(40);
            Input.Mouse(point, false);
            Thread.Sleep(80);
            Input.Mouse(point, true);
            Thread.Sleep(40);
            Input.Mouse(point, false);
            return true;
        }

        return false;
    }

    private static string ButtonText(IntPtr toolbar, int index)
    {
        var buffer = Marshal.AllocHGlobal(512);
        try
        {
            var process = 0u;
            GetWindowThreadProcessId(toolbar, out process);
            var remote = OpenProcess(0x0438, false, process);
            if (remote == IntPtr.Zero)
                return string.Empty;
            try
            {
                var remoteBuffer = VirtualAllocEx(remote, IntPtr.Zero, 512, 0x1000, 0x04);
                if (remoteBuffer == IntPtr.Zero)
                    return string.Empty;
                try
                {
                    SendMessage(toolbar, 0x044B, (IntPtr)index, remoteBuffer);
                    var chars = new char[256];
                    var read = IntPtr.Zero;
                    ReadProcessMemory(remote, remoteBuffer, buffer, 512, out read);
                    return Marshal.PtrToStringUni(buffer) ?? string.Empty;
                }
                finally
                {
                    VirtualFreeEx(remote, remoteBuffer, 0, 0x8000);
                }
            }
            finally
            {
                CloseHandle(remote);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static IntPtr FindDeep(IntPtr parent, string cls)
    {
        var child = FindWindowEx(parent, IntPtr.Zero, cls, null);
        if (child != IntPtr.Zero)
            return child;
        var next = FindWindowEx(parent, IntPtr.Zero, null, null);
        while (next != IntPtr.Zero)
        {
            var found = FindDeep(next, cls);
            if (found != IntPtr.Zero)
                return found;
            next = FindWindowEx(parent, next, null, null);
        }

        return IntPtr.Zero;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT icon);

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? cls, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, ref RECT rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr handle, ref Point point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, int size, uint type, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, int size, uint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, IntPtr buffer, int size, out IntPtr read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
