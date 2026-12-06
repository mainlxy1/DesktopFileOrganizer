using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmAttention : Form
{
    private readonly CleanHistoryService _history;
    private readonly CleanExecutionHost _host;
    private readonly IReadOnlyList<string> _whitelist;
    private readonly ListView _list = new();
    private readonly Label _hint = new();
    private readonly CheckBox _showDismissed = new();
    private readonly Button _dismiss;
    private readonly Button _openOriginal;
    private List<AttentionRow> _rows = new();
    private CancellationTokenSource _loadCancel = new();

    internal static bool AutomateDialogs { get; set; }

    internal static DialogResult AutomatedAnswer { get; set; } = DialogResult.Yes;

    internal static List<string> Dialogs { get; } = new();

    public FrmAttention(CleanHistoryService history, CleanExecutionHost host, IEnumerable<string>? whitelist)
    {
        _history = history;
        _host = host;
        _whitelist = whitelist?.ToList() ?? new List<string>();
        Text = L.Get("Attention.Title");
        Font = UiTheme.Ui;
        BackColor = UiTheme.AppBack;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(860, 520);
        MinimumSize = new Size(720, 420);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        WindowChrome.Attach(this, 12);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3, BackColor = UiTheme.AppBack };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        _hint.Dock = DockStyle.Fill;
        _hint.ForeColor = UiTheme.Muted;
        _hint.Text = L.Get("Attention.Loading");
        var listHost = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Color.White };
        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = Color.White;
        _list.MultiSelect = false;
        _list.Columns.Add(L.Get("Attention.Item"), 180);
        _list.Columns.Add(L.Get("Attention.What"), 560);
        listHost.Controls.Add(_list);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = true, BackColor = UiTheme.AppBack, Padding = new Padding(0, 8, 0, 0) };
        var close = UiTheme.LightButton(L.Get("Common.Close"));
        close.Name = "close";
        close.DialogResult = DialogResult.Cancel;
        _dismiss = UiTheme.LightButton(L.Get("Attention.Dismiss"));
        _dismiss.Name = "dismiss";
        var temporary = UiTheme.LightButton(L.Get("Attention.OpenTemporary"));
        temporary.Name = "openTemporary";
        var archive = UiTheme.LightButton(L.Get("History.OpenArchive"));
        archive.Name = "openArchive";
        _openOriginal = UiTheme.LightButton(L.Get("Attention.OpenOriginal"));
        _openOriginal.Name = "openOriginal";
        _dismiss.Click += (_, _) => DismissSelected();
        temporary.Click += (_, _) => OpenSelected(row => row.TemporaryCopy);
        archive.Click += (_, _) => OpenSelected(row => row.ArchiveFolder);
        _openOriginal.Click += (_, _) => OpenSelected(row => row.OriginalFolder);
        _list.SelectedIndexChanged += (_, _) => UpdateActions();
        _showDismissed.Name = "showDismissed";
        _showDismissed.Text = L.Get("Attention.ShowDismissed");
        _showDismissed.AutoSize = true;
        _showDismissed.Margin = new Padding(0, 8, 16, 0);
        _showDismissed.CheckedChanged += async (_, _) => await ReloadAsync();
        buttons.Controls.Add(close);
        buttons.Controls.Add(_dismiss);
        buttons.Controls.Add(temporary);
        buttons.Controls.Add(archive);
        buttons.Controls.Add(_openOriginal);
        buttons.Controls.Add(_showDismissed);
        root.Controls.Add(_hint, 0, 0);
        root.Controls.Add(listHost, 0, 1);
        root.Controls.Add(buttons, 0, 2);
        Controls.Add(root);
        CancelButton = close;
        Load += async (_, _) => await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        _loadCancel.Cancel();
        _loadCancel.Dispose();
        _loadCancel = new CancellationTokenSource();
        var token = _loadCancel.Token;
        _hint.Text = L.Get("Attention.Loading");
        var includeDismissed = _showDismissed.Checked;
        List<AttentionRow> rows;
        try
        {
            rows = await Task.Run(() => LoadRows(_history, _whitelist, token, includeDismissed), token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            _ = ex.Message;
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (IsDisposed)
                return;
            _hint.Text = ex.Message;
            return;
        }

        if (IsDisposed || token.IsCancellationRequested)
            return;
        _rows = rows;
        _list.Items.Clear();
        foreach (var row in rows)
        {
            var item = new ListViewItem(row.Name) { Tag = row };
            item.SubItems.Add(row.Explanation);
            _list.Items.Add(item);
        }

        _hint.Text = rows.Count == 0 ? L.Get("Attention.Empty") : L.Count(rows.Count, "Attention.CountOne", "Attention.Count");
        UpdateActions();
    }

    private void UpdateActions()
    {
        var unreadable = SelectedRow()?.ItemId == CleanHistoryService.UnreadableItemId;
        _dismiss.Enabled = !unreadable;
        _openOriginal.Text = unreadable ? L.Get("Attention.OpenHistory") : L.Get("Attention.OpenOriginal");
    }

    private AttentionRow? SelectedRow()
        => _list.SelectedItems.Count == 0 ? null : _list.SelectedItems[0].Tag as AttentionRow;

    private static List<AttentionRow> LoadRows(CleanHistoryService history, IEnumerable<string>? whitelist, CancellationToken cancellationToken, bool includeDismissed)
    {
        var rows = new List<AttentionRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var finding in history.InspectRecovery(cancellationToken, includeDismissed))
        {
            var key = finding.BatchId + "|" + finding.ItemId;
            if (!seen.Add(key))
                continue;
            var undo = finding.ItemId.EndsWith("#undo", StringComparison.Ordinal);
            var desktop = undo ? finding.Target : finding.Source;
            var archivePath = undo ? finding.Source : finding.Target;
            rows.Add(new AttentionRow
            {
                Name = string.IsNullOrWhiteSpace(finding.Title) ? DisplayName(desktop, archivePath, finding.ItemId) : finding.Title,
                Explanation = Note(finding.Dismissed, finding.Message),
                OriginalFolder = Folder(desktop),
                ArchiveFolder = Folder(archivePath),
                TemporaryCopy = finding.Staging ?? string.Empty,
                BatchFile = BatchFile(finding.JournalPath),
                ItemId = finding.ItemId
            });
        }

        foreach (var finding in history.InspectResidualDirectories(whitelist, cancellationToken, includeDismissed))
        {
            var key = finding.BatchId + "|" + finding.ItemId;
            if (!seen.Add(key))
                continue;
            rows.Add(new AttentionRow
            {
                Name = string.IsNullOrWhiteSpace(finding.Name) ? L.Get("Attention.Unnamed") : finding.Name,
                Explanation = Note(finding.Dismissed, finding.Reason),
                OriginalFolder = Folder(finding.Source),
                ArchiveFolder = Folder(finding.Target),
                TemporaryCopy = string.Empty,
                BatchFile = finding.BatchFile,
                ItemId = finding.ItemId
            });
        }

        return rows;
    }

    private static string Note(bool dismissed, string text)
        => dismissed ? L.Format("Attention.DismissedNote", text) : text;

    private static bool HasKeptCopy(AttentionRow row)
        => !string.IsNullOrWhiteSpace(row.OriginalFolder) || !string.IsNullOrWhiteSpace(row.ArchiveFolder);

    private static string Place(string path)
        => string.IsNullOrWhiteSpace(path) ? L.Get("Attention.NoneHere") : path;

    private void DismissSelected()
    {
        if (SelectedRow() is not AttentionRow row)
        {
            Ask(L.Get("Attention.PickOne"), L.Get("Attention.Title"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (row.ItemId == CleanHistoryService.UnreadableItemId)
            return;

        var explain = string.IsNullOrWhiteSpace(row.TemporaryCopy)
            ? HasKeptCopy(row)
                ? L.Format("Attention.DismissExplainKept", row.Name, Place(row.OriginalFolder), Place(row.ArchiveFolder))
                : L.Format("Attention.DismissExplain", row.Name)
            : L.Format("Attention.DismissExplainCopy", row.Name, row.TemporaryCopy);
        if (Ask(explain, L.Get("Attention.Dismiss"), MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
            return;
        if (string.IsNullOrWhiteSpace(row.BatchFile) || string.IsNullOrWhiteSpace(row.ItemId) || row.ItemId == CleanHistoryService.UnreadableItemId)
        {
            Ask(L.Get("Attention.DismissMissed"), L.Get("Attention.Dismiss"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (!_host.TryBegin(CleanTrigger.Manual))
        {
            Ask(L.Get("Phrase.OrganizeTaskAlreadyRunning"), L.Get("Attention.Dismiss"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            var result = _history.DismissItem(row.BatchFile, row.ItemId);
            if (result == 0)
                Ask(L.Get("Attention.DismissMissed"), L.Get("Attention.Dismiss"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (result < 0)
                Ask(L.Get("Attention.AlreadyDismissed"), L.Get("Attention.Dismiss"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ask(ex.Message, L.Get("Attention.Dismiss"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        finally
        {
            _host.End();
        }

        _ = ReloadAsync();
    }

    private DialogResult Ask(string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        if (AutomateDialogs)
        {
            Dialogs.Add(text);
            return buttons == MessageBoxButtons.YesNo ? AutomatedAnswer : DialogResult.OK;
        }

        return MessageBox.Show(this, text, title, buttons, icon);
    }

    private void OpenSelected(Func<AttentionRow, string> pathOf)
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not AttentionRow row)
        {
            MessageBox.Show(this, L.Get("Attention.PickOne"), L.Get("Attention.Title"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var path = pathOf(row);
        if (string.IsNullOrWhiteSpace(path) || (!Directory.Exists(path) && !File.Exists(path)))
        {
            MessageBox.Show(this, L.Get("Attention.FolderMissing"), L.Get("Attention.Title"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private static string DisplayName(string source, string target, string itemId)
    {
        var path = string.IsNullOrWhiteSpace(source) ? target : source;
        var name = string.IsNullOrWhiteSpace(path) ? itemId : Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? L.Get("Attention.Unnamed") : name;
    }

    private static string Folder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;
        if (Directory.Exists(path))
            return path;
        return Path.GetDirectoryName(path) ?? path;
    }

    private static string BatchFile(string journalPath)
    {
        const string suffix = ".journal.jsonl";
        if (string.IsNullOrWhiteSpace(journalPath) || !journalPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return string.Concat(journalPath.AsSpan(0, journalPath.Length - suffix.Length), ".json");
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _loadCancel.Cancel();
        base.OnFormClosed(e);
    }

    private sealed class AttentionRow
    {
        public string Name { get; init; } = string.Empty;

        public string Explanation { get; init; } = string.Empty;

        public string OriginalFolder { get; init; } = string.Empty;

        public string ArchiveFolder { get; init; } = string.Empty;

        public string TemporaryCopy { get; init; } = string.Empty;

        public string BatchFile { get; init; } = string.Empty;

        public string ItemId { get; init; } = string.Empty;
    }
}
