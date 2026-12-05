using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmHistory : Form
{
    private readonly CleanHistoryService _history;
    private readonly CleanExecutionHost _host;
    private readonly AutoCleanScheduler? _scheduler;
    private readonly ListView _list = new();
    private readonly TextBox _detail = new();
    private readonly SplitContainer _split = new();
    private readonly Label _empty = new();
    private readonly IReadOnlyList<string> _whitelist;
    private List<HistoryEntry> _entries = new();

    public FrmHistory(CleanHistoryService history, CleanExecutionHost host, AutoCleanScheduler? scheduler = null, IEnumerable<string>? whitelist = null)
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
        Text = L.Get("Zdf16debae8");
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
        var refresh = UiTheme.LightButton(L.Get("Z38108eaa1d"));
        var undo = UiTheme.PrimaryButton(L.Get("Z4de0ca50ea"));
        var open = UiTheme.LightButton(L.Get("Za30eb38891"));
        var recovery = UiTheme.LightButton(L.Get("Z61fbc09dcb"));
        var cleanup = UiTheme.LightButton(L.Get("Ze1013bb0d2"));
        var acknowledge = UiTheme.LightButton(L.Get("Z4fb08632a5"));
        var residual = UiTheme.LightButton(L.Get("Zcb36af8d16"));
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
        _list.Columns.Add(L.Get("Z89b4aa6364"), 150);
        _list.Columns.Add(L.Get("Zaf90809619"), 80);
        _list.Columns.Add(L.Get("Z62e951a692"), 120);
        _list.Columns.Add(L.Get("Z51991a5d11"), 52);
        _list.Columns.Add(L.Get("Z5395180221"), 72);
        _list.Columns.Add(L.Get("Z3e3c8068bb"), 52);
        _list.Columns.Add(L.Get("Z4d0b4688c7"), 52);
        _list.Columns.Add(L.Get("Z26670dda42"), 280);
        _list.SelectedIndexChanged += (_, _) => ShowDetail();
        _empty.Text = L.Get("Z47ecda8100");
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
            return L.Get("Z16b3d54b8c") + Environment.NewLine + Environment.NewLine + _history.ReadDetail(entry);
        var batch = _history.LoadBatch(entry.FilePath);
        if (batch == null)
            return _history.ReadDetail(entry);
        var lines = new List<string>
        {
            L.Get("Z32d77333df") + entry.Time.ToString("yyyy-MM-dd HH:mm:ss"),
            L.Get("Z5ec31ce94e") + DescribeMode(entry.Mode),
            L.Get("Zbf0ac89783") + DescribeState(entry),
            L.Get("Z23579efd66") + CountText(entry, entry.SuccessCount),
            L.Get("Zae41cf87d9") + CountText(entry, entry.PartialCount),
            L.Get("Z8703d7ba63") + CountText(entry, entry.FailedCount),
            L.Get("Z7d4bc1a26b") + CountText(entry, entry.CancelledCount),
            L.Get("Z2c7ed20246") + batch.ArchiveRoot,
            string.Empty
        };
        foreach (var item in batch.Items.Take(40))
        {
            var reason = string.IsNullOrWhiteSpace(item.FailureCode) ? item.Remark : item.FailureCode + L.Get("Zf64438187a") + item.Remark;
            if (!string.IsNullOrWhiteSpace(item.FailureDetail))
                reason += L.Get("Zf64438187a") + item.FailureDetail;
            if (item.ResidualCleaned)
                reason += L.Get("Z5a321179ca") + item.ResidualDetail;
            lines.Add(item.Name + L.Get("Zf64438187a") + item.Status + L.Get("Zf64438187a") + reason);
        }
        if (batch.Items.Count > 40)
            lines.Add(L.Get("Zda01ac55a0") + (batch.Items.Count - 40) + L.Get("Z12bbd0af56"));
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
            item.SubItems.Add(DescribeState(entry));
            item.SubItems.Add(CountText(entry, entry.SuccessCount));
            item.SubItems.Add(CountText(entry, entry.PartialCount));
            item.SubItems.Add(CountText(entry, entry.FailedCount));
            item.SubItems.Add(CountText(entry, entry.CancelledCount));
            item.SubItems.Add(entry.CanUndo ? L.Get("Z55c61d9bfd") : entry.UndoBlockReason);
            item.Tag = entry;
            _list.Items.Add(item);
        }

        _empty.Visible = _list.Items.Count == 0;
        _list.Visible = _list.Items.Count > 0;
        if (_list.Items.Count > 0)
            _list.Items[0].Selected = true;
        else
            _detail.Text = L.Get("Z47ecda8100");
        if (IsHandleCreated)
            AdjustSplit();
    }

    private static string DescribeMode(string mode) => HistoryLabels.Mode(mode);

    private string DescribeState(HistoryEntry entry)
        => HistoryLabels.State(entry.State, entry.State == "Running" && !string.Equals(entry.Id, _history.ActiveBatchId, StringComparison.Ordinal));

    private static string CountText(HistoryEntry entry, int value) => entry.CountsKnown ? value.ToString() : "—";

    private HistoryEntry? Selected() => _list.SelectedItems.Count == 0 ? null : _list.SelectedItems[0].Tag as HistoryEntry;

    private void ShowDetail()
    {
        var entry = Selected();
        if (entry == null)
        {
            _detail.Text = L.Get("Z2165729023");
            return;
        }

        try
        {
            _detail.Text = Describe(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _detail.Text = L.Get("Zc12ad4bcc8") + ex.Message;
        }
    }

    private void UndoSelected()
    {
        var entry = Selected();
        if (entry == null)
            return;
        if (!entry.CanUndo)
        {
            MessageBox.Show(this, entry.UndoBlockReason, L.Get("Z87c12845b0"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using (var confirm = new FrmConfirm(L.Get("Zea036fbebf"), L.Get("Zec77cc2ce6"), L.Get("Z9fcefd8dc8"), L.Get("Z4d0b4688c7")))
        {
            if (confirm.ShowDialog(this) != DialogResult.OK)
                return;
        }

        if (!EnterExclusive())
            return;
        using var cancel = new CancellationTokenSource();
        using var cancelForm = new Form
        {
            Text = L.Get("History.UndoRunning"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(360, 120),
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false
        };
        var cancelButton = new Button { Name = "cancelUndo", Text = L.Get("Common.Cancel"), DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        cancelButton.SetBounds(240, 72, 96, 32);
        cancelButton.Click += (_, _) => cancel.Cancel();
        cancelForm.Controls.Add(cancelButton);
        cancelForm.CancelButton = cancelButton;
        UndoResult result;
        try
        {
            cancelForm.Show(this);
            result = Task.Run(() => _history.Undo(entry.FilePath, item =>
            {
                var accepted = false;
                Invoke(() =>
                {
                    using var changed = new FrmConfirm(L.Get("History.ContentChangedTitle"), L.Format("History.ContentChanged", item.Name), L.Get("History.RestoreAnyway"), L.Get("History.Skip"));
                    accepted = changed.ShowDialog(this) == DialogResult.OK;
                });
                return accepted;
            }, cancel.Token)).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            result = new UndoResult { Started = false, Message = L.Get("History.UndoCancelled") };
        }
        finally
        {
            if (!cancelForm.IsDisposed)
                cancelForm.Close();
            LeaveExclusive();
        }
        MessageBox.Show(this, result.Message, L.Get("History.UndoResult"), MessageBoxButtons.OK, result.Items.Any(x => x.Status == ItemStatus.Failed) ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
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
                MessageBox.Show(this, L.Get("Z7e4aae4c38"), L.Get("Zab3656a956"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, ex.Message, L.Get("Zc804173e3b"), MessageBoxButtons.OK, MessageBoxIcon.Error);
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
        IReadOnlyList<RecoveryFinding> findings;
        try
        {
            findings = Task.Run(() => _history.InspectRecovery()).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, L.Get("History.RecoveryTitle"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (findings.Count == 0)
        {
            MessageBox.Show(this, L.Get("Zc383e5af69"), L.Get("Z67fef6e214"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _detail.Text = string.Join(Environment.NewLine + Environment.NewLine, findings.Select(x => x.Stage + " | " + x.Message + Environment.NewLine + x.Source + Environment.NewLine + x.Target + Environment.NewLine + x.Staging));
    }

    private void ShowStaging()
    {
        List<RecoveryFinding> findings;
        try
        {
            findings = Task.Run(() => _history.InspectRecovery().Where(x => !string.IsNullOrWhiteSpace(x.Staging)).ToList()).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, L.Get("History.StagingTitle"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (findings.Count == 0)
        {
            MessageBox.Show(this, L.Get("Z8844a86963"), L.Get("Z651d04bd34"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var text = string.Join(Environment.NewLine + Environment.NewLine, findings.Select(x =>
            x.Stage + Environment.NewLine + x.Message + Environment.NewLine + L.Get("Zd1d46ad324") + x.Staging));
        _detail.Text = L.Get("Zaaee7eed0b") + Environment.NewLine + Environment.NewLine + text;
        MessageBox.Show(this, L.Get("Z3ad5e153f7") + findings.Count + L.Get("Z432518a865"), L.Get("Z651d04bd34"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void Acknowledge()
    {
        var entry = Selected();
        if (entry == null)
        {
            MessageBox.Show(this, L.Get("Z2328c5203b"), L.Get("Z0dece36d1f"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var answer = MessageBox.Show(this, L.Get("History.AckPrompt"), L.Get("History.AckTitle"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes)
            return;
        if (!EnterExclusive())
            return;
        try
        {
            var count = _history.AcknowledgeBatch(entry.FilePath);
            MessageBox.Show(this, L.Format("History.AckDone", count), L.Get("History.AckTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, L.Get("History.AckFailed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            LeaveExclusive();
        }
    }

    private bool EnterExclusive()
    {
        if (!_host.TryBegin(CleanTrigger.Manual))
        {
            MessageBox.Show(this, L.Get("Zb921e3730b"), L.Get("Z12bfd9474d"), MessageBoxButtons.OK, MessageBoxIcon.Information);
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
    public static string Mode(string mode) => L.Mode(string.IsNullOrEmpty(mode) ? "Empty" : mode);

    public static string State(string state, bool interrupted = false)
    {
        if (interrupted && state == BatchStates.Running)
            return L.BatchState(BatchStates.Interrupted);
        return L.BatchState(string.IsNullOrEmpty(state) ? "Empty" : state);
    }
}
