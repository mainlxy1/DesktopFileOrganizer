using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmItemDetail : Form
{
    public FrmItemDetail(FileMoveItem item)
    {
        Text = "项目详情";
        Font = UiTheme.Ui;
        BackColor = UiTheme.AppBack;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 520);
        MinimumSize = new Size(640, 420);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        WindowChrome.Attach(this, 12);

        var text = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            Font = UiTheme.Ui,
            BorderStyle = BorderStyle.None,
            BackColor = Color.White,
            HideSelection = true,
            TabStop = false,
            Text = string.Join(Environment.NewLine, new[]
            {
                "名称：" + item.Name,
                "类型：" + item.KindText,
                "分类：" + item.CategoryName,
                "大小：" + item.SizeText,
                "修改时间：" + item.ModifiedText,
                "状态：" + item.StatusText,
                "说明：" + item.Remark,
                "清理代码：" + item.FailureCode,
                "清理详情：" + item.FailureDetail,
                "错误：" + item.ErrorMessage,
                "原路径：" + item.SourcePath,
                "计划目标：" + item.PlannedTargetPath,
                "实际目标：" + item.TargetPath,
                "移动方式：" + MoveText(item.MoveMethod),
                "阶段：" + StageText(item.Stage),
                "内容校验：" + item.ContentHash,
                "文件数：" + item.FileCount,
                "源已删除：" + (item.SourceDeleted ? "是" : "否"),
                "源文件保持原样：" + (item.SourceIntact ? "是" : "否")
            })
        };
        var host = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(12), BackColor = Color.White };
        host.Controls.Add(text);
        var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 0), BackColor = UiTheme.AppBack };
        frame.Controls.Add(host);
        var close = UiTheme.LightButton("关闭");
        close.DialogResult = DialogResult.Cancel;
        close.Click += (_, _) => Close();
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 56,
            Padding = new Padding(12, 8, 12, 12),
            BackColor = UiTheme.AppBack
        };
        buttons.Controls.Add(close);
        CancelButton = close;
        Shown += (_, _) => text.SelectionLength = 0;
        Controls.Add(frame);
        Controls.Add(buttons);
    }

    private static string MoveText(MoveMethod method) => method switch
    {
        MoveMethod.SameVolumeNative => "同卷移动",
        MoveMethod.CrossVolumeVerifiedCopy => "跨卷复制并校验",
        _ => "尚未移动"
    };

    private static string StageText(string? stage) => stage switch
    {
        "" or null => "",
        MoveStages.Planned => "已计划",
        MoveStages.Copying => "正在复制",
        MoveStages.Verified => "已校验",
        MoveStages.Committed => "已提交",
        MoveStages.SourceDeleting => "正在清理源文件",
        MoveStages.Completed => "已完成",
        MoveStages.Failed => "失败",
        MoveStages.Cancelled => "已取消",
        MoveStages.Partial => "部分完成",
        MoveStages.Acknowledged => "已人工处理",
        _ => stage
    };
}
