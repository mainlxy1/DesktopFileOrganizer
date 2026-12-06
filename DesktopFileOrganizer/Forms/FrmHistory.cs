using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmHistory : Form
{
    private readonly CleanHistoryService _history;
    private readonly CleanExecutionHost _host;
    private readonly AutoCleanScheduler? _scheduler;
    private readonly ListView _list = new();
    private Button _attention = null!;
    private readonly TextBox _detail = new();
    private readonly SplitContainer _split = new();
    private readonly Label _empty = new();
    private readonly IReadOnlyList<string> _whitelist;
    private readonly Action<bool>? _onSettled;
    private readonly List<Button> _lockButtons = new();
    private List<HistoryEntry> _entries = new();
    private bool _undoing;
    private CancellationTokenSource? _undoCancel;
    private CancellationTokenSource _countCancel = new();

    public FrmHistory(CleanHistoryService history, CleanExecutionHost host, AutoCleanScheduler? scheduler = null, IEnumerable<string>? whitelist = null, Action<bool>? onSettled = null)
    {
        _history = history;
        _host = host;
        _scheduler = scheduler;
        _whitelist = whitelist?.ToList() ?? new List<string>();
        _onSettled = onSettled;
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

        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.F5)
                return;
            e.Handled = true;
            if (_undoing)
                return;
            Reload();
        };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 2, BackColor = UiTheme.AppBack };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var buttons = new FlowLayoutPanel { Height = 44, Dock = DockStyle.Fill, WrapContents = true, BackColor = UiTheme.AppBack };
        var undo = UiTheme.PrimaryButton(L.Get("History.UndoThis"));
        var open = UiTheme.LightButton(L.Get("History.OpenArchive"));
        _attention = UiTheme.LightButton(L.Get("History.NeedsAttentionPending"));
        var close = UiTheme.LightButton(L.Get("Common.Close"));
        undo.Name = "undoBatch";
        open.Name = "openArchive";
        _attention.Name = "needsAttention";
        close.Name = "closeHistory";
        CancelButton = close;
        undo.Click += async (_, _) => await UndoSelectedAsync();
        open.Click += (_, _) => OpenSelected();
        _attention.Click += (_, _) => ShowAttention();
        close.Click += (_, _) => Close();
        _lockButtons.AddRange(new[] { undo, open, _attention, close });
        buttons.Controls.AddRange(new Control[] { undo, open, _attention, close });
        FormClosing += OnClosing;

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
            var status = HistoryCodes.Status(item);
            var statusText = status == null ? item.Status : L.Status(status.Value);
            lines.Add(L.Format("History.ItemLine", item.Name, statusText, reason));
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
        RefreshAttentionCount();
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

    private async Task UndoSelectedAsync()
    {
        var entry = Selected();
        if (entry == null)
            return;
        if (!entry.CanUndo)
        {
            MessageBox.Show(this, L.Format("Undo.BlockedRun", entry.Time.ToString("yyyy-MM-dd HH:mm"), entry.UndoBlockReason), L.Get("Z87c12845b0"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var when = entry.Time.ToString("yyyy-MM-dd HH:mm");
        var count = _history.CountUndoCandidates(entry.FilePath);
        using (var confirm = new FrmConfirm(L.Get("History.UndoThis"), L.Format(count == 1 ? "Undo.ConfirmRunOne" : "Undo.ConfirmRun", when, count), L.Get("Z9fcefd8dc8"), L.Get("Z4d0b4688c7")))
        {
            if (confirm.ShowDialog(this) != DialogResult.OK)
                return;
        }

        if (!EnterExclusive())
            return;
        _countCancel.Cancel();
        SetLocked(true);
        using var cancel = new CancellationTokenSource();
        _undoCancel = cancel;
        UndoResult result;
        try
        {
            result = await UiUndo.RunAsync(this, _history, entry.FilePath, item =>
            {
                using var changed = new FrmConfirm(L.Get("History.ContentChangedTitle"), L.Format("History.ContentChanged", item.Name), L.Get("History.RestoreAnyway"), L.Get("History.Skip"));
                return changed.ShowDialog(this) == DialogResult.OK;
            }, cancel);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            result = new UndoResult { Message = ex.Message };
        }
        finally
        {
            _undoCancel = null;
            SetLocked(false);
            LeaveExclusive();
        }

        if (IsDisposed)
            return;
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

    private void ShowAttention()
    {
        using var dialog = new FrmAttention(_history, _host, _whitelist);
        dialog.ShowDialog(this);
        Reload();
    }

    private void RefreshAttentionCount()
    {
        _countCancel.Cancel();
        _countCancel.Dispose();
        _countCancel = new CancellationTokenSource();
        var token = _countCancel.Token;
        _attention.Text = L.Get("History.NeedsAttentionPending");
        _ = CountAttentionAsync(token);
    }

    private async Task CountAttentionAsync(CancellationToken token)
    {
        int count;
        try
        {
            count = await Task.Run(() => _history.CountNeedsAttention(_whitelist, token), token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
        {
            _ = ex.Message;
            return;
        }

        if (IsDisposed || token.IsCancellationRequested)
            return;
        _attention.Text = L.Format(count == 1 ? "History.NeedsAttentionOne" : "History.NeedsAttention", count);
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

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_undoing)
            return;
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }

        _undoCancel?.Cancel();
    }

    private void SetLocked(bool locked)
    {
        _undoing = locked;
        if (IsDisposed)
            return;
        foreach (var button in _lockButtons)
            button.Enabled = !locked;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _countCancel.Cancel();
        base.OnFormClosed(e);
    }

    private void LeaveExclusive()
    {
        _host.End();
        var stillOpen = !IsDisposed && Visible;
        try
        {
            _onSettled?.Invoke(stillOpen);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            _ = ex.Message;
        }
    }

#if DFO_TEST_DRIVER
    public async Task UndoForTestAsync(string batchFile)
    {
        if (!EnterExclusive())
            return;
        _countCancel.Cancel();
        SetLocked(true);
        using var cancel = new CancellationTokenSource();
        _undoCancel = cancel;
        try
        {
            await UiUndo.RunAsync(this, _history, batchFile, _ => true, cancel);
        }
        finally
        {
            _undoCancel = null;
            SetLocked(false);
            LeaveExclusive();
        }
    }
#endif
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
