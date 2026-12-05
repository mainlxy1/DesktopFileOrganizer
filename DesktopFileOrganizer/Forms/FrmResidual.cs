using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmResidual : Form
{
    private readonly CleanHistoryService _history;
    private readonly IReadOnlyList<string> _whitelist;
    private readonly ListView _list = new();
    private readonly Label _hint = new();
    private readonly Button _openSource;
    private readonly Button _openTarget;

    public FrmResidual(CleanHistoryService history, IEnumerable<string>? whitelist)
    {
        _history = history;
        _whitelist = whitelist?.ToList() ?? new List<string>();
        Text = "残留目录";
        Font = UiTheme.Ui;
        BackColor = UiTheme.AppBack;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(820, 480);
        MinimumSize = new Size(680, 420);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        WindowChrome.Attach(this, 12);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3, BackColor = UiTheme.AppBack };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        _hint.Dock = DockStyle.Fill;
        _hint.ForeColor = UiTheme.Muted;
        _hint.Text = "这里只核对历史中的残留目录，不自动删除。请打开原目录和归档目录后人工处理。";
        var host = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Color.White };
        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.CheckBoxes = false;
        _list.FullRowSelect = true;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = Color.White;
        _list.GridLines = false;
        _list.MultiSelect = false;
        _list.Columns.Add("名称", 160);
        _list.Columns.Add("说明", 560);
        host.Controls.Add(_list);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = UiTheme.AppBack,
            Padding = new Padding(0, 8, 0, 0)
        };
        var close = UiTheme.LightButton("关闭");
        _openTarget = UiTheme.LightButton("打开归档目录");
        _openSource = UiTheme.LightButton("打开原目录");
        close.DialogResult = DialogResult.Cancel;
        _openSource.Click += (_, _) => OpenSelected(source: true);
        _openTarget.Click += (_, _) => OpenSelected(source: false);
        buttons.Controls.Add(close);
        buttons.Controls.Add(_openTarget);
        buttons.Controls.Add(_openSource);
        root.Controls.Add(_hint, 0, 0);
        root.Controls.Add(host, 0, 1);
        root.Controls.Add(buttons, 0, 2);
        Controls.Add(root);
        CancelButton = close;
        Load += async (_, _) => await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        _hint.Text = "正在核对历史记录…";
        _openSource.Enabled = false;
        _openTarget.Enabled = false;
        IReadOnlyList<ResidualDirectoryFinding> findings;
        try
        {
            findings = await Task.Run(() => _history.InspectResidualDirectories(_whitelist));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (IsDisposed)
                return;
            _hint.Text = "无法读取历史记录。";
            return;
        }

        if (IsDisposed)
            return;
        _list.Items.Clear();
        foreach (var finding in findings)
        {
            var item = new ListViewItem(string.IsNullOrWhiteSpace(finding.Name) ? "未命名目录" : finding.Name) { Tag = finding, ForeColor = UiTheme.Text };
            item.SubItems.Add(finding.Reason + " 原目录：" + finding.Source + " 归档：" + finding.Target);
            _list.Items.Add(item);
        }

        _openSource.Enabled = true;
        _openTarget.Enabled = true;
        if (_list.Items.Count == 0)
            _hint.Text = "没有找到部分完成的文件夹记录。";
        else
            _hint.Text = "程序不自动删除这些目录。请打开原目录和归档目录，确认后再人工处理。";
    }

    private void OpenSelected(bool source)
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not ResidualDirectoryFinding finding)
        {
            MessageBox.Show(this, "请先选择一条记录。", "残留目录", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var path = source ? finding.Source : finding.Target;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            MessageBox.Show(this, "目录不存在，没有打开。", "残留目录", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
    }
}
