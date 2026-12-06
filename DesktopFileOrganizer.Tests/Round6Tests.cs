using System.Security.AccessControl;
using System.Security.Principal;

namespace DesktopFileOrganizer.Tests;

public class Round6Tests
{
    [Fact]
    public void T140_failed_copy_with_staging_is_not_copied_again()
    {
        Probe.Cross("T140", "同一目录连续发生复制失败", "第二次整理不得无条件再生成临时副本", area =>
        {
            var root = Path.Combine(area.Source, "bundle");
            WorkArea.WriteFile(root, "a.txt", "aaa");
            var removed = WorkArea.WriteFile(root, "b.txt", "bbb");
            var first = area.Execute(area.Preview(), new SafeMoveHooks
            {
                DuringCopy = _ =>
                {
                    if (File.Exists(removed))
                        File.Delete(removed);
                }
            });
            var failed = Probe.One(first, "bundle");
            Assert.Equal(ItemStatus.Failed, failed.StatusCode);
            var stagingRoot = Path.Combine(area.Archive, ".dfo-staging");
            var before = Directory.EnumerateFiles(stagingRoot, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
            Assert.NotEmpty(before);

            var second = area.Execute(area.Preview());
            var blocked = Probe.One(second, "bundle");
            Assert.Equal(ItemStatus.Protected, blocked.StatusCode);
            Assert.True(LegacyDisplay.Shows(blocked.Remark, "Organize.StillOpenCopy"), blocked.Remark);
            Assert.True(blocked.Remark.Contains("不会删除", StringComparison.Ordinal) || blocked.Remark.Contains("Nothing is deleted", StringComparison.Ordinal), blocked.Remark);
            Assert.Contains(Path.GetDirectoryName(before[0])!, blocked.Remark);
            var after = Directory.EnumerateFiles(stagingRoot, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
            Assert.Equal(before, after);
            return blocked.Remark;
        });
    }

    [Fact]
    public void T141_failed_copy_without_staging_can_retry()
    {
        Probe.Cross("T141", "复制任何字节前失败，且没有留下临时副本", "第二次整理可以正常移动", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "retry.txt", "retry");
            var first = area.Execute(area.Preview(), new SafeMoveHooks
            {
                BeforeCopyFile = _ => throw new IOException("复制前失败")
            });
            var failed = Probe.One(first, "retry.txt");
            Assert.Equal(ItemStatus.Failed, failed.StatusCode);
            Assert.False(Directory.Exists(Path.Combine(area.Archive, ".dfo-staging")));
            Assert.True(File.Exists(path));

            var second = area.Execute(area.Preview());
            var moved = Probe.One(second, "retry.txt");
            Assert.Equal(ItemStatus.Success, moved.StatusCode);
            Assert.False(File.Exists(path));
            Assert.Equal("retry", File.ReadAllText(moved.TargetPath));
            return moved.TargetPath;
        });
    }

    [Fact]
    public void T142_sibling_deleted_during_copy_is_not_marked_intact()
    {
        Probe.Cross("T142", "复制过程中源目录内其他文件被删除，随后失败", "不能把 SourceIntact 标成已确认完整", area =>
        {
            var root = Path.Combine(area.Source, "bundle");
            WorkArea.WriteFile(root, "a.txt", "aaa");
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
            Assert.Equal(ItemStatus.Failed, item.StatusCode);
            Assert.False(item.SourceIntact);
            LegacyDisplay.DoesNotContain(item.Remark, "源数据保留");
            LegacyDisplay.DoesNotContain(item.Remark, "源数据完整");
            Assert.True(LegacyDisplay.Matches(item.Remark, "不一致")
                || LegacyDisplay.Shows(item.Remark, "Phrase.TheSourceStateIsUnconfirmedCheck")
                || LegacyDisplay.Shows(item.Remark, "Phrase.TheSourceStateIsUnconfirmedCheck2")
                || LegacyDisplay.Shows(item.Remark, "Phrase.TheSourceStateIsUnconfirmedCheck3")
                || LegacyDisplay.Shows(item.Remark, "Execute.CancelledUnconfirmed")
                || LegacyDisplay.Shows(item.Remark, "Phrase.CancelledTheSourceStateIsUnconfirmed"));
            return item.Remark;
        });
    }

    [Fact]
    public void T143_destination_directory_metadata_is_rechecked()
    {
        Probe.Cross("T143", "目录身份检查后改掉目标目录的访问控制项", "删除源目录前发现目标元数据变化，源目录保留", area =>
        {
            var root = Path.Combine(area.Source, "pack");
            WorkArea.WriteFile(root, "a.txt", "aaa");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                AfterSideCheck = path =>
                {
                    if (!Directory.Exists(path))
                        return;
                    var destination = Directory.EnumerateDirectories(area.Archive, "pack", SearchOption.AllDirectories)
                        .First(item => item.IndexOf(".dfo-staging", StringComparison.OrdinalIgnoreCase) < 0);
                    var access = new DirectoryInfo(destination).GetAccessControl();
                    access.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Deny));
                    new DirectoryInfo(destination).SetAccessControl(access);
                }
            });
            var item = Probe.One(result, "pack");
            Assert.NotEqual(ItemStatus.Success, item.StatusCode);
            Assert.True(Directory.Exists(root));
            return item.Remark;
        });
    }

    [Fact]
    public void T144_nonstandard_stream_name_keeps_source()
    {
        Probe.Cross("T144", "最终校验前写入名称含 Zone.Identifier 但不是标准下载标记的备用数据流", "不把该流认成标准下载标记，源文件保留", area =>
        {
            var path = WorkArea.WriteFile(area.Source, "plain.txt", "plain");
            var result = area.Execute(area.Preview(), new SafeMoveHooks
            {
                AfterSideCheck = file =>
                {
                    if (file.Equals(path, StringComparison.OrdinalIgnoreCase))
                        File.WriteAllText(file + ":Zone.Identifier.extra", "not-the-standard-mark");
                }
            });
            var item = Probe.One(result, "plain.txt");
            Assert.NotEqual(ItemStatus.Success, item.StatusCode);
            Assert.True(File.Exists(path));
            Assert.Equal("not-the-standard-mark", File.ReadAllText(path + ":Zone.Identifier.extra"));
            return item.Remark;
        });
    }
}
