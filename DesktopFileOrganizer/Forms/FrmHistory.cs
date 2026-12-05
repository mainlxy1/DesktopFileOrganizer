using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmHistory : Form
{
    private readonly CleanHistoryService _history;
    private readonly CleanExecutionHost? _host;
    private readonly AutoCleanScheduler? _scheduler;
    private readonly ListView _list = new();
    private readonly TextBox _detail = new();
    private readonly SplitContainer _split = new();
    private readonly Label _empty = new();
    private readonly IReadOnlyList<string> _whitelist;
    private List<HistoryEntry> _entries = new();

    public FrmHistory(CleanHistoryService history, CleanExecutionHost? host = null, AutoCleanScheduler? scheduler = null, IEnumerable<string>? whitelist = null)
    {
        _history = history;
        _host = host;
        _scheduler = scheduler;
        _whitelist = whitelist?.ToList() ?? new List<string>();
        Build();
        Reload();
    }

    private void Build()
    {
        Text = "整理历史";
        Font = UiTheme.Ui;
        BackColor = UiTheme.AppBack;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(980, 640);
        MinimumSize = new Size(800, 520);
        MaximizeBox = true;
        MinimizeBox = true;
        WindowChrome.Attach(this, 12);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 2, BackColor = UiTheme.AppBack };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var buttons = new FlowLayoutPanel { Height = 80, Dock = DockStyle.Fill, WrapContents = true, BackColor = UiTheme.AppBack };
        var refresh = UiTheme.LightButton("刷新");
        var undo = UiTheme.PrimaryButton("撤销所选批次");
        var open = UiTheme.LightButton("打开归档位置");
        var recovery = UiTheme.LightButton("检查未完成迁移");
        var cleanup = UiTheme.LightButton("查看临时副本");
        var acknowledge = UiTheme.LightButton("标记为已人工处理");
        var residual = UiTheme.LightButton("检查残留目录");
        refresh.Click += (_, _) => Reload();
        undo.Click += (_, _) => UndoSelected();
        open.Click += (_, _) => OpenSelected();
        recovery.Click += (_, _) => ShowRecovery();
        cleanup.Click += (_, _) => ShowStaging();
        acknowledge.Click += (_, _) => Acknowledge();
        residual.Click += (_, _) => ShowResidual();
        buttons.Controls.AddRange(new Control[] { refresh, undo, open, recovery, cleanup, acknowledge, residual });

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = UiTheme.Card;
        _list.GridLines = false;
        _list.Columns.Add("时间", 150);
        _list.Columns.Add("方式", 80);
        _list.Columns.Add("状态", 120);
        _list.Columns.Add("成功", 52);
        _list.Columns.Add("部分完成", 72);
        _list.Columns.Add("失败", 52);
        _list.Columns.Add("取消", 52);
        _list.Columns.Add("说明", 280);
        _list.SelectedIndexChanged += (_, _) => ShowDetail();
        _empty.Text = "暂无整理记录";
        _empty.Dock = DockStyle.Fill;
        _empty.TextAlign = ContentAlignment.MiddleCenter;
        _empty.ForeColor = UiTheme.Muted;
        _empty.BackColor = Color.White;
        _empty.Visible = false;

        _detail.Dock = DockStyle.Fill;
        _detail.Multiline = true;
        _detail.ReadOnly = true;
        _detail.BorderStyle = BorderStyle.None;
        _detail.ScrollBars = ScrollBars.Both;
        _detail.Font = UiTheme.Ui;
        _list.Resize += (_, _) => FitColumns();
        _detail.BackColor = UiTheme.Card;
        var listCard = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Color.White };
        listCard.Controls.Add(_empty);
        listCard.Controls.Add(_list);
        var detailCard = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Color.White };
        detailCard.Controls.Add(_detail);
        _split.Dock = DockStyle.Fill;
        _split.Orientation = Orientation.Horizontal;
        _split.BackColor = UiTheme.AppBack;
        _split.Panel1.Controls.Add(listCard);
        _split.Panel2.Controls.Add(detailCard);
        root.Controls.Add(buttons, 0, 0);
        root.Controls.Add(_split, 0, 1);
        Controls.Add(root);
        Load += (_, _) => AdjustSplit();
    }

    private void AdjustSplit()
    {
        if (_split.Height < 280)
            return;
        _split.Panel1MinSize = 120;
        _split.Panel2MinSize = 120;
        var rows = Math.Max(_list.Items.Count, 1);
        var desired = Math.Min(36 + rows * 24 + 24, _split.Height / 2);
        var upper = _split.Height - _split.Panel2MinSize - _split.SplitterWidth;
        if (upper <= _split.Panel1MinSize)
            return;
        try
        {
            _split.SplitterDistance = Math.Clamp(desired, _split.Panel1MinSize, upper);
        }
        catch (InvalidOperationException)
        {
            return;
        }
    }

    private void FitColumns()
    {
        if (_list.Columns.Count == 0 || _list.ClientSize.Width < 80)
            return;
        var used = 0;
        for (var i = 0; i < _list.Columns.Count - 1; i++)
            used += _list.Columns[i].Width;
        _list.Columns[_list.Columns.Count - 1].Width = Math.Max(120, _list.ClientSize.Width - used - 8);
    }

    private string Describe(HistoryEntry entry)
    {
        if (entry.IsLegacy)
            return "旧版日志。下面是原始内容，没有改写文件。" + Environment.NewLine + Environment.NewLine + _history.ReadDetail(entry);
        var batch = _history.LoadBatch(entry.FilePath);
        if (batch == null)
            return _history.ReadDetail(entry);
        var lines = new List<string>
        {
            "时间：" + entry.Time.ToString("yyyy-MM-dd HH:mm:ss"),
            "方式：" + DescribeMode(entry.Mode),
            "状态：" + DescribeState(entry.State),
            "成功：" + CountText(entry, entry.SuccessCount),
            "部分完成：" + CountText(entry, entry.PartialCount),
            "失败：" + CountText(entry, entry.FailedCount),
            "取消：" + CountText(entry, entry.CancelledCount),
            "归档：" + batch.ArchiveRoot,
            string.Empty
        };
        foreach (var item in batch.Items.Take(40))
        {
            var reason = string.IsNullOrWhiteSpace(item.FailureCode) ? item.Remark : item.FailureCode + "｜" + item.Remark;
            if (!string.IsNullOrWhiteSpace(item.FailureDetail))
                reason += "｜" + item.FailureDetail;
            if (item.ResidualCleaned)
                reason += "｜残留空目录已清理｜" + item.ResidualDetail;
            lines.Add(item.Name + "｜" + item.Status + "｜" + reason);
        }
        if (batch.Items.Count > 40)
            lines.Add("其余 " + (batch.Items.Count - 40) + " 项没有展开。");
        return string.Join(Environment.NewLine, lines);
    }

    private void Reload()
    {
        _entries = _history.List().ToList();
        _list.Items.Clear();
        foreach (var entry in _entries)
        {
            var item = new ListViewItem(entry.Time.ToString("yyyy-MM-dd HH:mm:ss"));
            item.SubItems.Add(DescribeMode(entry.Mode));
            item.SubItems.Add(DescribeState(entry.State));
            item.SubItems.Add(CountText(entry, entry.SuccessCount));
            item.SubItems.Add(CountText(entry, entry.PartialCount));
            item.SubItems.Add(CountText(entry, entry.FailedCount));
            item.SubItems.Add(CountText(entry, entry.CancelledCount));
            item.SubItems.Add(entry.CanUndo ? "可以撤销" : entry.UndoBlockReason);
            item.Tag = entry;
            _list.Items.Add(item);
        }

        _empty.Visible = _list.Items.Count == 0;
        _list.Visible = _list.Items.Count > 0;
        if (_list.Items.Count > 0)
            _list.Items[0].Selected = true;
        else
            _detail.Text = "暂无整理记录";
        if (IsHandleCreated)
            AdjustSplit();
    }

    private static string DescribeMode(string mode) => HistoryLabels.Mode(mode);

    private static string DescribeState(string state) => HistoryLabels.State(state);

    private static string CountText(HistoryEntry entry, int value) => entry.CountsKnown ? value.ToString() : "—";

    private HistoryEntry? Selected() => _list.SelectedItems.Count == 0 ? null : _list.SelectedItems[0].Tag as HistoryEntry;

    private void ShowDetail()
    {
        var entry = Selected();
        if (entry == null)
        {
            _detail.Text = "请选择批次查看详细记录";
            return;
        }

        try
        {
            _detail.Text = Describe(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _detail.Text = "无法读取详情：" + ex.Message;
        }
    }

    private void UndoSelected()
    {
        var entry = Selected();
        if (entry == null)
            return;
        if (!entry.CanUndo)
        {
            MessageBox.Show(this, entry.UndoBlockReason, "不能撤销", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using (var confirm = new FrmConfirm("撤销整理", "将按批次记录把文件移回原位置。原位置已有同名项目时不会覆盖。", "撤销", "取消"))
        {
            if (confirm.ShowDialog(this) != DialogResult.OK)
                return;
        }

        if (!EnterExclusive())
            return;
        UndoResult result;
        try
        {
            result = _history.Undo(entry.FilePath, item =>
            {
                using var changed = new FrmConfirm("内容已变化", item.Name + " 在归档后内容已变化。仍然移回原位置？", "仍然移回", "跳过");
                return changed.ShowDialog(this) == DialogResult.OK;
            }, CancellationToken.None);
        }
        finally
        {
            LeaveExclusive();
        }
        MessageBox.Show(this, result.Message, "撤销结果", MessageBoxButtons.OK, result.Items.Any(x => x.Status == ItemStatus.Failed) ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        Reload();
    }

    private void OpenSelected()
    {
        var entry = Selected();
        if (entry == null || entry.IsLegacy)
            return;
        try
        {
            var batch = _history.LoadBatch(entry.FilePath);
            var path = batch?.ArchiveRoot ?? string.Empty;
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                MessageBox.Show(this, "归档目录不存在。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, ex.Message, "无法打开", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowResidual()
    {
        using var dialog = new FrmResidual(_history, _whitelist);
        dialog.ShowDialog(this);
        Reload();
    }

    private void ShowRecovery()
    {
        var findings = _history.InspectRecovery();
        if (findings.Count == 0)
        {
            MessageBox.Show(this, "没有发现未完成的迁移记录。", "恢复检查", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _detail.Text = string.Join(Environment.NewLine + Environment.NewLine, findings.Select(x => x.Stage + " | " + x.Message + Environment.NewLine + x.Source + Environment.NewLine + x.Target + Environment.NewLine + x.Staging));
    }

    private void ShowStaging()
    {
        var findings = _history.InspectRecovery().Where(x => !string.IsNullOrWhiteSpace(x.Staging)).ToList();
        if (findings.Count == 0)
        {
            MessageBox.Show(this, "没有需要人工处理的临时副本。", "临时副本", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var text = string.Join(Environment.NewLine + Environment.NewLine, findings.Select(x =>
            x.Stage + Environment.NewLine + x.Message + Environment.NewLine + "位置：" + x.Staging));
        _detail.Text = "自动删除已关闭。以下临时副本已保留，请打开位置后人工处理。" + Environment.NewLine + Environment.NewLine + text;
        MessageBox.Show(this, "有 " + findings.Count + " 个临时副本已保留，没有自动删除。详情已显示在窗口下方。", "临时副本", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void Acknowledge()
    {
        var entry = Selected();
        if (entry == null)
        {
            MessageBox.Show(this, "请先选择一条历史记录。", "人工处理", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var answer = MessageBox.Show(this, "确认后只把这条记录标成已人工处理，不删除源文件和目标文件。之后新建的同名文件可以再次整理。", "标记为已人工处理", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes)
            return;
        var count = _history.AcknowledgeBatch(entry.FilePath);
        MessageBox.Show(this, "已更新 " + count + " 条恢复记录。没有删除任何文件。", "人工处理", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private bool EnterExclusive()
    {
        if (_host == null)
            return true;
        if (!_host.TryBegin(CleanTrigger.Manual))
        {
            MessageBox.Show(this, "已有整理任务正在执行。", "请稍后", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        _scheduler?.SetActivity(AppActivity.RecoveryOrUndo);
        return true;
    }

    private void LeaveExclusive()
    {
        _host?.End();
        _scheduler?.SetActivity(AppActivity.UserPrompt);
    }
}

public static class HistoryLabels
{
    public static string Mode(string mode) => mode switch
    {
        "Manual" => "手动整理",
        "Auto" => "自动整理",
        "历史" => "历史记录",
        "" => "—",
        _ => mode
    };

    public static string State(string state) => state switch
    {
        "PartialComplete" => "部分完成",
        "Completed" => "成功",
        "Cancelled" => "已取消",
        "CancelledPartial" => "取消，部分完成",
        "Failed" => "失败",
        "CompletedWithErrors" => "完成，有失败",
        "Running" => "进行中",
        "Undone" => "已撤销",
        "PartiallyUndone" => "部分撤销",
        "Legacy" => "旧版记录",
        "" => "—",
        _ => state
    };
}
