using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmAttention : Form
{
    private readonly CleanHistoryService _history;
    private readonly IReadOnlyList<string> _whitelist;
    private readonly ListView _list = new();
    private readonly Label _hint = new();
    private List<AttentionRow> _rows = new();

    public FrmAttention(CleanHistoryService history, IEnumerable<string>? whitelist)
    {
        _history = history;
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
        var host = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Color.White };
        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = Color.White;
        _list.MultiSelect = false;
        _list.Columns.Add(L.Get("Attention.Item"), 180);
        _list.Columns.Add(L.Get("Attention.What"), 560);
        host.Controls.Add(_list);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = true, BackColor = UiTheme.AppBack, Padding = new Padding(0, 8, 0, 0) };
        var close = UiTheme.LightButton(L.Get("Common.Close"));
        close.Name = "close";
        close.DialogResult = DialogResult.Cancel;
        var dismiss = UiTheme.LightButton(L.Get("Attention.Dismiss"));
        dismiss.Name = "dismiss";
        var temporary = UiTheme.LightButton(L.Get("Attention.OpenTemporary"));
        temporary.Name = "openTemporary";
        var archive = UiTheme.LightButton(L.Get("Attention.OpenArchive"));
        archive.Name = "openArchive";
        var original = UiTheme.LightButton(L.Get("Attention.OpenOriginal"));
        original.Name = "openOriginal";
        dismiss.Click += (_, _) => DismissSelected();
        temporary.Click += (_, _) => OpenSelected(row => row.TemporaryCopy);
        archive.Click += (_, _) => OpenSelected(row => row.ArchiveFolder);
        original.Click += (_, _) => OpenSelected(row => row.OriginalFolder);
        buttons.Controls.Add(close);
        buttons.Controls.Add(dismiss);
        buttons.Controls.Add(temporary);
        buttons.Controls.Add(archive);
        buttons.Controls.Add(original);
        root.Controls.Add(_hint, 0, 0);
        root.Controls.Add(host, 0, 1);
        root.Controls.Add(buttons, 0, 2);
        Controls.Add(root);
        CancelButton = close;
        Load += async (_, _) => await ReloadAsync();
    }

    public static int Count(CleanHistoryService history, IEnumerable<string>? whitelist)
        => LoadRows(history, whitelist).Count;

    private async Task ReloadAsync()
    {
        _hint.Text = L.Get("Attention.Loading");
        List<AttentionRow> rows;
        try
        {
            rows = await Task.Run(() => LoadRows(_history, _whitelist));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (IsDisposed)
                return;
            _hint.Text = ex.Message;
            return;
        }

        if (IsDisposed)
            return;
        _rows = rows;
        _list.Items.Clear();
        foreach (var row in rows)
        {
            var item = new ListViewItem(row.Name) { Tag = row };
            item.SubItems.Add(row.Explanation);
            _list.Items.Add(item);
        }

        _hint.Text = rows.Count == 0 ? L.Get("Attention.Empty") : L.Format("Attention.Count", rows.Count);
    }

    private static List<AttentionRow> LoadRows(CleanHistoryService history, IEnumerable<string>? whitelist)
    {
        var rows = new List<AttentionRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var finding in history.InspectRecovery())
        {
            var key = finding.BatchId + "|" + finding.ItemId;
            if (!seen.Add(key))
                continue;
            rows.Add(new AttentionRow
            {
                Name = DisplayName(finding.Source, finding.Target, finding.ItemId),
                Explanation = finding.Message,
                OriginalFolder = Folder(finding.Source),
                ArchiveFolder = Folder(finding.Target),
                TemporaryCopy = finding.Staging ?? string.Empty,
                BatchFile = BatchFile(history, finding.BatchId),
                ItemId = finding.ItemId
            });
        }

        foreach (var finding in history.InspectResidualDirectories(whitelist))
        {
            var key = finding.BatchId + "|" + finding.ItemId;
            if (!seen.Add(key))
                continue;
            rows.Add(new AttentionRow
            {
                Name = string.IsNullOrWhiteSpace(finding.Name) ? L.Get("Attention.Unnamed") : finding.Name,
                Explanation = finding.Reason,
                OriginalFolder = Folder(finding.Source),
                ArchiveFolder = Folder(finding.Target),
                TemporaryCopy = string.Empty,
                BatchFile = finding.BatchFile,
                ItemId = finding.ItemId
            });
        }

        return rows;
    }

    private void DismissSelected()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not AttentionRow row)
        {
            MessageBox.Show(this, L.Get("Attention.PickOne"), L.Get("Attention.Title"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var answer = MessageBox.Show(this, L.Format("Attention.DismissExplain", row.Name), L.Get("Attention.Dismiss"), MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (answer != DialogResult.Yes)
            return;
        if (string.IsNullOrWhiteSpace(row.BatchFile) || string.IsNullOrWhiteSpace(row.ItemId))
        {
            MessageBox.Show(this, L.Get("Attention.DismissMissed"), L.Get("Attention.Dismiss"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            if (_history.AcknowledgeItem(row.BatchFile, row.ItemId) == 0)
            {
                MessageBox.Show(this, L.Get("Attention.DismissMissed"), L.Get("Attention.Dismiss"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, L.Get("Attention.Dismiss"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        _ = ReloadAsync();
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

    private static string BatchFile(CleanHistoryService history, string batchId)
    {
        if (string.IsNullOrWhiteSpace(batchId))
            return string.Empty;
        foreach (var entry in history.List())
        {
            if (string.Equals(entry.Id, batchId, StringComparison.Ordinal))
                return entry.FilePath;
        }

        return string.Empty;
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
