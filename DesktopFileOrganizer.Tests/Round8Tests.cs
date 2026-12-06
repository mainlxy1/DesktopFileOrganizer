using System.Diagnostics;
using System.Text;
using DesktopFileOrganizer.Forms;

namespace DesktopFileOrganizer.Tests;

public class Round8Tests
{
    [Fact]
    public void T149_start_shows_preparing_before_history_scan_and_cancel_moves_nothing()
    {
        Evidence.Check("T149", "真实窗口点击开始整理后立即进入准备状态，取消不移动文件", "准备文字在点击返回前出现，源文件仍在", () =>
        {
            using var area = WorkArea.Create();
            for (var i = 0; i < 40; i++)
                WorkArea.WriteFile(area.Source, "n" + i.ToString("000") + ".txt", "item-" + i);
            var batch = Path.Combine(area.Logs, "batches");
            Directory.CreateDirectory(batch);
            for (var journal = 0; journal < 12; journal++)
            {
                var lines = new StringBuilder();
                for (var row = 0; row < 40; row++)
                {
                    lines.AppendLine(System.Text.Json.JsonSerializer.Serialize(new JournalLine
                    {
                        ItemId = "h" + journal + "_" + row,
                        Stage = MoveStages.Completed,
                        Source = Path.Combine(area.Source, "missing-" + row + ".txt"),
                        Target = Path.Combine(area.Archive, "missing-" + row + ".txt"),
                        Detail = "done"
                    }, JsonHelper.CompactOptions));
                }

                File.WriteAllText(Path.Combine(batch, "old_" + journal.ToString("00") + ".journal.jsonl"), lines.ToString());
            }

            return RunUi(area, form =>
            {
                var preview = Find<Button>(form, "preview");
                preview.PerformClick();
                PumpUntil(() => preview.Text == L.Get("Phrase.ScanDesktop") && preview.Enabled, 60000, form);
                var start = Find<Button>(form, "start");
                var status = Find<Label>(form, "status");
                var watch = Stopwatch.StartNew();
                start.PerformClick();
                var seen = status.Text;
                watch.Stop();
                LegacyDisplay.Contains(seen, "正在准备");
                Find<Button>(form, "cancelScan").PerformClick();
                PumpUntil(() => LegacyDisplay.Matches(status.Text, "已取消") || LegacyDisplay.Matches(status.Text, "未移动"), 60000, form);
                Assert.True(File.Exists(Path.Combine(area.Source, "n000.txt")));
                Assert.False(Directory.Exists(area.Archive) && Directory.EnumerateFiles(area.Archive, "*", SearchOption.AllDirectories).Any());
                var note = "点击到准备状态 " + watch.ElapsedMilliseconds + " ms";
                File.WriteAllText(Path.Combine(Evidence.RepoRoot(), "TestEvidence", "Performance-1.1.11-click.txt"), note);
                return note;
            }, declineConfirm: true);
        });
    }

    [Fact]
    public void T150_open_migration_index_reads_each_journal_once()
    {
        Evidence.Check("T150", "未完成迁移按索引查询，不再按项目重复解析全部日志", "80 次查询的读取次数等于 journal 数，而不是项目数乘 journal 数", () =>
        {
            using var area = WorkArea.Create();
            var batch = Path.Combine(area.Logs, "batches");
            Directory.CreateDirectory(batch);
            var sample = Path.Combine(area.Source, "keep.txt");
            File.WriteAllText(sample, "keep");
            const int journals = 40;
            const int lookups = 80;
            for (var journal = 0; journal < journals; journal++)
            {
                var lines = new StringBuilder();
                for (var row = 0; row < 25; row++)
                {
                    lines.AppendLine(System.Text.Json.JsonSerializer.Serialize(new JournalLine
                    {
                        ItemId = "j" + journal + "_" + row,
                        Stage = MoveStages.Completed,
                        Source = sample,
                        Target = Path.Combine(area.Archive, "keep.txt"),
                        Detail = "done"
                    }, JsonHelper.CompactOptions));
                }

                File.WriteAllText(Path.Combine(batch, "b_" + journal.ToString("00") + ".journal.jsonl"), lines.ToString());
            }

            var oldWatch = Stopwatch.StartNew();
            var oldReads = 0;
            for (var n = 0; n < lookups; n++)
            {
                foreach (var file in Directory.GetFiles(batch, "*.journal.jsonl"))
                {
                    oldReads++;
                    foreach (var _ in File.ReadLines(file))
                    {
                    }
                }
            }

            oldWatch.Stop();
            area.History.InvalidateIndex();
            var newWatch = Stopwatch.StartNew();
            for (var n = 0; n < lookups; n++)
                Assert.False(area.History.HasOpenMigration(sample));
            newWatch.Stop();
            Assert.Equal(journals, area.History.LastIndexReads);
            var text = "旧式读取 " + oldReads + " 次，耗时 " + oldWatch.ElapsedMilliseconds
                       + " ms；索引读取 " + area.History.LastIndexReads + " 次，耗时 " + newWatch.ElapsedMilliseconds + " ms";
            File.WriteAllText(Path.Combine(Evidence.RepoRoot(), "TestEvidence", "Performance-1.1.11-history.txt"), text);
            return text;
        });
    }

    [Fact]
    public void T151_unreadable_journal_is_not_treated_as_absent()
    {
        Evidence.Check("T151", "历史日志无法读取时不能当成没有未完成迁移", "HasOpenMigration 抛出 IOException", () =>
        {
            using var area = WorkArea.Create();
            var batch = Path.Combine(area.Logs, "batches");
            Directory.CreateDirectory(batch);
            var source = Path.Combine(area.Source, "locked.txt");
            File.WriteAllText(source, "locked");
            var journal = Path.Combine(batch, "blocked.journal.jsonl");
            File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(new JournalLine
            {
                ItemId = "one",
                Stage = MoveStages.Partial,
                Source = source,
                Target = Path.Combine(area.Archive, "locked.txt"),
                Detail = "open"
            }, JsonHelper.CompactOptions) + Environment.NewLine);
            area.History.InvalidateIndex();
            using var hold = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.None);
            var error = Assert.Throws<IOException>(() => area.History.HasOpenMigration(source));
            return error.Message;
        });
    }

    [Fact]
    public void T152_progress_mailbox_keeps_only_stage_changes_and_latest_bytes()
    {
        Evidence.Check("T152", "进度邮箱合并同一阶段的字节更新", "8000 次复制更新不会变成 8000 次界面读取", () =>
        {
            var mail = new ProgressMailbox<MoveProgressInfo>(info => info.Stage);
            mail.Reset();
            var epoch = mail.Epoch;
            for (var i = 0; i < 8000; i++)
            {
                mail.Publish(new MoveProgressInfo
                {
                    Stage = "正在复制",
                    BytesDone = i,
                    BytesTotal = 8000,
                    ItemIndex = 0,
                    ItemCount = 1
                });
            }

            mail.Publish(new MoveProgressInfo { Stage = "正在校验", BytesDone = 8000, BytesTotal = 8000, ItemIndex = 0, ItemCount = 1 });
            var taken = 0;
            while (mail.TryTake(epoch, out _))
                taken++;
            Assert.InRange(taken, 1, 4);
            Assert.Equal(8001, mail.Published);
            return "界面可取 " + taken + " 次，后台发布 " + mail.Published + " 次";
        });
    }

    [Fact]
    public void T153_pending_count_stays_when_selection_changes()
    {
        Evidence.Check("T153", "取消勾选不改变待整理数量", "待移动仍是 2，已选变为 1", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "a.txt", "a");
            WorkArea.WriteFile(area.Source, "b.txt", "b");
            return RunUi(area, form =>
            {
                var preview = Find<Button>(form, "preview");
                preview.PerformClick();
                PumpUntil(() => preview.Enabled && preview.Text == L.Get("Phrase.ScanDesktop"), 20000);
                var pending = Find<Label>(form, "statValue:PendingMove");
                Assert.Equal("2", pending.Text);
                var grid = Find<DataGridView>(form, "");
                Item(grid, "a.txt").IsSelected = false;
                Assert.Equal("2", pending.Text);
                var selectedText = Find<LinkLabel>(form, "selectedLink").Text;
                Assert.Contains(L.Format("Main.SelectedOne", 1), selectedText, StringComparison.Ordinal);
                Assert.False(Find<Button>(form, "start").Enabled == false && pending.Text == "0");
                return pending.Text + " " + Find<LinkLabel>(form, "selectedLink").Text;
            });
        });
    }

    [Fact]
    public void T154_manual_preview_survives_idle_when_auto_clean_is_off()
    {
        Evidence.Check("T154", "自动整理关闭时，空闲不会把手动预览标成失效", "预览完成后开始整理仍然可用", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "a.txt", "a");
            return RunUi(area, form =>
            {
                var preview = Find<Button>(form, "preview");
                preview.PerformClick();
                PumpUntil(() => LegacyDisplay.Shows(Find<Label>(form, "status").Text, "Scan.PreviewDone") || LegacyDisplay.Shows(Find<Label>(form, "status").Text, "Scan.PreviewDoneOne"), 20000);
                var until = Environment.TickCount64 + 1500;
                while (Environment.TickCount64 < until)
                {
                    Application.DoEvents();
                    Thread.Sleep(50);
                }

                var status = Find<Label>(form, "status").Text;
                Assert.False(LegacyDisplay.Shows(status, "Phrase.ThePreviewIsStalePreviewAgain"), status);
                Assert.False(LegacyDisplay.Shows(status, "Auto.PreviewInvalidated"), status);
                Assert.True(LegacyDisplay.Shows(status, "Scan.PreviewDone") || LegacyDisplay.Shows(status, "Scan.PreviewDoneOne"));
                Assert.True(Find<Button>(form, "start").Enabled);
                return status;
            });
        });
    }

    [Fact]
    public void T155_copy_progress_is_coalesced_before_the_listener()
    {
        Evidence.Check("T155", "跨卷复制进度在到达监听器之前合并", "回调次数远小于 128KB 分片数；没有第二块卷时只记录未执行", () =>
        {
            var area = WorkArea.TryCreateCrossVolume();
            if (area == null)
                return "未执行跨卷复制计数：没有第二块可写卷。进度邮箱合并见 T152。";
            using (area)
            {
                var folder = Path.Combine(area.Source, "bulk");
                Directory.CreateDirectory(folder);
                var buffer = new byte[128 * 1024];
                using (var stream = new FileStream(Path.Combine(folder, "data.bin"), FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    for (var i = 0; i < 32; i++)
                        stream.Write(buffer);
                }

                var preview = area.Preview();
                var item = Probe.One(preview, "bulk");
                if (item.StatusCode == ItemStatus.NeedsFullScan)
                    area.Service.ApplyFullScan(item, area.Setting, CancellationToken.None, null);
                var progress = new ListProgress();
                var result = area.Service.Execute(new ExecuteRequest
                {
                    Items = preview.Items.Select(entry => entry.Clone()).ToList(),
                    Setting = area.Setting.Clone(),
                    SourceRoot = area.Source,
                    PreviewSignature = preview.Signature,
                    PreviewValid = true,
                    Mode = CleanMode.Manual
                }, progress, CancellationToken.None);
                var done = Probe.One(result, "bulk");
                Assert.Equal(ItemStatus.Success, done.StatusCode);
                var chunks = 32;
                Assert.True(progress.Items.Count < chunks, "进度回调 " + progress.Items.Count + " 没有少于分片 " + chunks);
                var copying = progress.Items.Count(info => info.StageCode == MoveStage.Copying);
                return "分片 " + chunks + "，正在复制回调 " + copying + "，总回调 " + progress.Items.Count;
            }
        });
    }

    private static string RunUi(WorkArea area, Func<FrmMain, string> body, bool declineConfirm = false)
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
                        DeclineConfirm = declineConfirm
                    });
                    form.Show();
                    Application.DoEvents();
                    text = body(form);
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
        Assert.True(thread.Join(180000), "界面测试超时");
        if (failure != null)
            throw failure;
        return text ?? string.Empty;
    }

    private static void PumpUntil(Func<bool> done, int milliseconds, Form? form = null)
    {
        var start = Environment.TickCount64;
        while (!done())
        {
            Application.DoEvents();
            if (Environment.TickCount64 - start > milliseconds)
            {
                var status = form == null ? string.Empty : Find<Label>(form, "status").Text;
                var preview = form == null ? string.Empty : Find<Button>(form, "preview").Text;
                throw new TimeoutException("界面没有在时限内恢复。状态=" + status + " 预览按钮=" + preview);
            }

            Thread.Sleep(15);
        }
    }

    private static T Find<T>(Control root, string name) where T : Control
    {
        foreach (var control in Walk(root))
        {
            if (control is T match && (name.Length == 0 ? control is DataGridView : control.Name == name))
                return match;
        }

        throw new InvalidOperationException("找不到 " + typeof(T).Name + " " + name);
    }

    private static IEnumerable<Control> Walk(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Walk(child))
                yield return nested;
        }
    }

    private static FileMoveItem Item(DataGridView grid, string name)
    {
        return grid.Rows.Cast<DataGridViewRow>().Select(row => (FileMoveItem)row.DataBoundItem!).Single(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}
