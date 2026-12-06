using System.Drawing;
using DesktopFileOrganizer.Forms;

namespace DesktopFileOrganizer.Tests;

public class Round7Tests
{
    private sealed class CollectProgress : IProgress<ScanProgressInfo>
    {
        public List<ScanProgressInfo> Items { get; } = new();

        public void Report(ScanProgressInfo value) => Items.Add(value);
    }

    [Fact]
    public void T145_preview_clears_old_filter_and_cards_do_not_change_selection()
    {
        Evidence.Check("T145", "失败筛选下重新预览，并点击已选和统计卡片", "恢复全部状态，勾选不变，空列表有说明", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "keep.lnk", "link");
            WorkArea.WriteFile(area.Source, "setup.exe", "exe");
            WorkArea.WriteFile(area.Source, "a.txt", "a");
            WorkArea.WriteFile(area.Source, "b.txt", "b");
            WorkArea.WriteFile(Path.Combine(area.Source, "notes"), "c.txt", "c");
            return RunUi(area, form =>
            {
                var status = Find<ComboBox>(form, "statusFilter");
                var preview = Find<Button>(form, "preview");
                var start = Find<Button>(form, "start");
                var grid = Find<DataGridView>(form, "");
                SelectStatus(status, ItemStatus.Failed);
                preview.PerformClick();
                Assert.Equal(L.Get("Phrase.Scanning"), preview.Text);
                Assert.False(start.Enabled);
                PumpUntil(() => preview.Text == L.Get("Phrase.ScanDesktop") && preview.Enabled && (LegacyDisplay.Shows(Find<Label>(form, "status").Text, "Scan.PreviewDone") || LegacyDisplay.Shows(Find<Label>(form, "status").Text, "Scan.PreviewDoneOne")), 15000);
                Assert.Equal(L.Get("Filter.AllStatuses"), status.SelectedItem!.ToString());
                Assert.True(LegacyDisplay.Shows(Find<Label>(form, "status").Text, "Scan.PreviewDone") || LegacyDisplay.Shows(Find<Label>(form, "status").Text, "Scan.PreviewDoneOne"));
                Assert.True(grid.Rows.Count >= 5);
                Assert.False(Item(grid, "keep.lnk").IsSelected);
                Assert.False(Item(grid, "setup.exe").IsSelected);
                Assert.True(Item(grid, "a.txt").IsSelected);
                var all = Rows(grid).ToList();
                var before = Snap(all);
                ClickLink(Find<LinkLabel>(form, "selectedLink"));
                var selectedOnly = Find<CheckBox>(form, "selectedOnly");
                Assert.True(selectedOnly.Checked);
                Assert.Equal(L.Get("Filter.AllStatuses"), status.SelectedItem!.ToString());
                Assert.True(grid.Rows.Count > 0);
                Assert.All(Rows(grid), item => Assert.True(item.IsSelected));
                Assert.Equal(before, Snap(all));
                Shot(form, "selected-only.png");
                selectedOnly.Checked = false;
                Find<TextBox>(form, "search").Text = "a";
                Assert.Equal(before, Snap(all));
                Find<TextBox>(form, "search").Text = string.Empty;
                ClickStat(form, "Failed");
                Assert.Equal(L.Status(ItemStatus.Failed), status.SelectedItem!.ToString());
                Assert.Equal(0, grid.Rows.Count);
                Assert.Equal(L.Format("Filter.NoneOfStatus", L.Status(ItemStatus.Failed)), Find<Label>(form, "emptyText").Text);
                Assert.True(Find<Panel>(form, "emptyPanel").Visible);
                Assert.Equal(before, Snap(all));
                Find<Button>(form, "clearFilter").PerformClick();
                Assert.Equal(L.Get("Filter.AllStatuses"), status.SelectedItem!.ToString());
                Assert.True(grid.Rows.Count >= 5);
                ClickStat(form, "All");
                ClickStat(form, "PendingMove");
                Assert.Equal(L.Status(ItemStatus.PendingMove), status.SelectedItem!.ToString());
                Assert.All(Rows(grid), item => Assert.Equal(ItemStatus.PendingMove, item.StatusCode));
                ClickStat(form, "Protected");
                Assert.Contains("keep.lnk", Rows(grid).Select(x => x.Name));
                ClickStat(form, "PendingConfirm");
                Assert.Contains("setup.exe", Rows(grid).Select(x => x.Name));
                ClickStat(form, "NeedsFullScan");
                ClickStat(form, "Success");
                Assert.Equal(L.Format("Filter.NoneOfStatus", L.Status(ItemStatus.Success)), Find<Label>(form, "emptyText").Text);
                ClickStat(form, "PartialComplete");
                Assert.Equal(L.Format("Filter.NoneOfStatus", L.Status(ItemStatus.PartialComplete)), Find<Label>(form, "emptyText").Text);
                ClickStat(form, "All");
                Assert.Equal(before, Snap(all));
                Shot(form, "preview-complete.png");
                SelectStatus(status, ItemStatus.Failed);
                var hidden = Find<LinkLabel>(form, "selectedLink").Text;
                Assert.True(LegacyDisplay.Shows(hidden, "Main.SelectedHidden")
                    || LegacyDisplay.Shows(hidden, "Main.SelectedHiddenOne")
                    || LegacyDisplay.Shows(hidden, "Main.SelectedHiddenOneOne")
                    || LegacyDisplay.Shows(hidden, "Main.SelectedHiddenManyOne"), hidden);
                return Find<Label>(form, "status").Text;
            });
        });
    }

    [Fact]
    public void T146_preview_shows_real_progress_and_cancel_restores_buttons()
    {
        Evidence.Check("T146", "真实窗口预览大量文件夹，扫描中取消，并制造扫描失败", "立即出现进度，取消后不能整理，失败后按钮恢复", () =>
        {
            using var area = WorkArea.Create();
            var pack = Path.Combine(area.Source, "pack");
            Directory.CreateDirectory(pack);
            for (var i = 0; i < 2200; i++)
                File.WriteAllText(Path.Combine(pack, i.ToString("0000") + ".txt"), "x");
            return RunUi(area, form =>
            {
                var preview = Find<Button>(form, "preview");
                var start = Find<Button>(form, "start");
                var progress = Find<ScanProgressBar>(form, "progress");
                var cancel = Find<Button>(form, "cancelScan");
                preview.PerformClick();
                Assert.Equal(L.Get("Phrase.Scanning"), preview.Text);
                Assert.False(start.Enabled);
                Assert.False(preview.Enabled);
                Assert.True(progress.Visible);
                Assert.True(progress.Indeterminate);
                Assert.Equal(0, progress.Value);
                Assert.DoesNotContain("%", Find<Label>(form, "status").Text);
                LegacyDisplay.Contains(Find<Label>(form, "status").Text, "扫描");
                Shot(form, "scanning.png");
                cancel.PerformClick();
                PumpUntil(() => preview.Text == L.Get("Phrase.ScanDesktop") && preview.Enabled, 30000);
                var status = Find<Label>(form, "status").Text;
                LegacyDisplay.Contains(status, "扫描已取消，请重新预览");
                Assert.False(start.Enabled);
                Assert.False(progress.Visible);
                Directory.Delete(area.Source, true);
                preview.PerformClick();
                PumpUntil(() => preview.Text == L.Get("Phrase.ScanDesktop") && preview.Enabled, 20000);
                LegacyDisplay.Contains(Find<Label>(form, "status").Text, "扫描失败");
                Assert.False(start.Enabled);
                Assert.False(progress.Visible);
                Assert.False(Find<Button>(form, "preview").Text == L.Get("Phrase.Scanning"));
                return status;
            });
        });
    }

    [Fact]
    public void T147_full_scan_shows_progress_and_updates_the_list()
    {
        Evidence.Check("T147", "真实窗口对需要完整扫描的文件夹显示进度并完成", "进度显示文件夹和数量，完成后统计与列表更新", () =>
        {
            using var area = WorkArea.Create();
            var pack = Path.Combine(area.Source, "album");
            Directory.CreateDirectory(Path.Combine(pack, "inner"));
            for (var i = 0; i < 700; i++)
                File.WriteAllText(Path.Combine(pack, i.ToString("0000") + ".txt"), "x");
            File.WriteAllText(Path.Combine(pack, "inner", "deep.txt"), "deep");
            return RunUi(area, form =>
            {
                var preview = Find<Button>(form, "preview");
                preview.PerformClick();
                PumpUntil(() => preview.Text == L.Get("Phrase.ScanDesktop") && preview.Enabled, 30000);
                Shot(form, "scan-complete.png");
                var grid = Find<DataGridView>(form, "");
                Assert.Equal(ItemStatus.NeedsFullScan, Item(grid, "album").StatusCode);
                Assert.False(Item(grid, "album").IsSelected);
                var scan = Find<Button>(form, "fullScan");
                var progress = Find<ScanProgressBar>(form, "progress");
                var start = Find<Button>(form, "start");
                scan.PerformClick();
                Assert.Equal(L.Get("Phrase.Scanning"), preview.Text);
                Assert.False(start.Enabled);
                Assert.False(scan.Enabled);
                Assert.True(progress.Visible);
                Assert.True(progress.Indeterminate);
                Assert.Equal(0, progress.Value);
                PumpUntil(() => Find<Label>(form, "status").Text.Contains("album", StringComparison.OrdinalIgnoreCase)
                    || Find<Label>(form, "current").Text.Contains("album", StringComparison.OrdinalIgnoreCase), 20000);
                Shot(form, "full-scan.png");
                PumpUntil(() => preview.Enabled && preview.Text == L.Get("Phrase.ScanDesktop") && LegacyDisplay.Shows(Find<Label>(form, "status").Text, "Scan.FullDone"), 60000);
                Assert.True(LegacyDisplay.Shows(Find<Label>(form, "status").Text, "Scan.FullDone"));
                Assert.False(progress.Visible);
                Assert.NotEqual(ItemStatus.NeedsFullScan, Item(grid, "album").StatusCode);
                return Find<Label>(form, "status").Text;
            });
        });
    }

    [Fact]
    public void T148_preview_progress_counts_desktop_items_and_cancel_keeps_files()
    {
        Evidence.Check("T148", "预览进度按桌面项目计数，取消不产生归档", "总数是桌面项目数，取消结果不能当成功预览", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "a.txt", "a");
            WorkArea.WriteFile(Path.Combine(area.Source, "pack"), "inner.txt", "inner");
            var progress = new CollectProgress();
            var result = area.Service.Preview(area.Setting, area.Source, CleanMode.Manual, CancellationToken.None, progress);
            Assert.True(result.Success);
            Assert.Contains(progress.Items, item => !item.TotalKnown);
            var known = progress.Items.Where(item => item.TotalKnown).ToList();
            Assert.NotEmpty(known);
            Assert.All(known, item => Assert.Equal(2, item.Total));
            Assert.Contains(progress.Items, item => item.CurrentPath.Contains("inner", StringComparison.OrdinalIgnoreCase) || item.ScopeName.Contains("pack", StringComparison.OrdinalIgnoreCase));
            Assert.False(Directory.Exists(area.Archive));

            var pack = Path.Combine(area.Source, "wide");
            Directory.CreateDirectory(pack);
            for (var i = 0; i < 400; i++)
                File.WriteAllText(Path.Combine(pack, i.ToString("000") + ".txt"), "x");
            using var cancel = new CancellationTokenSource();
            var gate = new CollectProgress();
            IProgress<ScanProgressInfo> stop = new ProgressProxy(info =>
            {
                gate.Report(info);
                if (info.FileCount > 40)
                    cancel.Cancel();
            });
            var stopped = area.Service.Preview(area.Setting, area.Source, CleanMode.Manual, cancel.Token, stop);
            Assert.False(stopped.Success);
            LegacyDisplay.Contains(stopped.Error, "取消");
            Assert.True(File.Exists(Path.Combine(area.Source, "a.txt")));
            Assert.False(Directory.Exists(area.Archive));
            return "桌面项目 " + known[0].Total + "，取消=" + stopped.Error;
        });
    }

    private sealed class ProgressProxy : IProgress<ScanProgressInfo>
    {
        private readonly Action<ScanProgressInfo> _report;

        public ProgressProxy(Action<ScanProgressInfo> report) => _report = report;

        public void Report(ScanProgressInfo value) => _report(value);
    }

    private static string RunUi(WorkArea area, Func<FrmMain, string> body)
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
                    Application.ThreadException += (_, e) => failure ??= e.Exception;
                    using var form = new FrmMain(new AppLaunchOptions
                    {
                        Automation = true,
                        SourceRoot = area.Source,
                        DataDirectory = root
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
                failure ??= ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(180000), "界面测试超时");
        if (failure != null)
            throw failure;
        return text ?? string.Empty;
    }

    private static void PumpUntil(Func<bool> done, int milliseconds)
    {
        var start = Environment.TickCount64;
        while (!done())
        {
            Application.DoEvents();
            if (Environment.TickCount64 - start > milliseconds)
                throw new TimeoutException("界面没有在时限内恢复");
            Thread.Sleep(15);
        }
    }

    private static void Shot(Form form, string name)
    {
        var path = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "ui-1.1.11", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var width = Math.Max(form.ClientSize.Width, 1);
        var height = Math.Max(form.ClientSize.Height, 1);
        using var bitmap = new Bitmap(width, height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        bitmap.Save(path);
    }

    private static void ClickLink(LinkLabel link)
    {
        var method = typeof(LinkLabel).GetMethod("OnLinkClicked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        var linkArea = link.Links.Count == 0 ? null : link.Links[0];
        Assert.NotNull(linkArea);
        method.Invoke(link, new object[] { new LinkLabelLinkClickedEventArgs(linkArea) });
    }

    private static string Snap(IEnumerable<FileMoveItem> items)
    {
        return string.Join("|", items.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Select(item => item.Name + "=" + item.IsSelected));
    }

    private static void SelectStatus(ComboBox status, ItemStatus value)
    {
        foreach (var item in status.Items)
        {
            if (item?.ToString() == L.Status(value))
            {
                status.SelectedItem = item;
                return;
            }
        }

        throw new InvalidOperationException(value.ToString());
    }

    private static void ClickStat(Form form, string status)
    {
        var card = Find<Panel>(form, "stat:" + status);
        card.PerformLayout();
        InvokeClick(card);
    }

    private static void InvokeClick(Control control)
    {
        var method = typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(control, new object[] { EventArgs.Empty });
    }

    private static T Find<T>(Control root, string name) where T : Control
    {
        foreach (Control control in Walk(root))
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

    private static List<FileMoveItem> Rows(DataGridView grid)
    {
        return grid.Rows.Cast<DataGridViewRow>().Select(row => (FileMoveItem)row.DataBoundItem!).ToList();
    }

    private static FileMoveItem Item(DataGridView grid, string name)
    {
        return Rows(grid).Single(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

}
