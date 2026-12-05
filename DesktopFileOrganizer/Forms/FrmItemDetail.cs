using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmItemDetail : Form
{
    public FrmItemDetail(FileMoveItem item)
    {
        Text = L.Get("Zbe80e2b3c0");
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
                L.Get("Z2c2f77cdc8") + item.Name,
                L.Get("Z8f3e9e1fe7") + item.KindText,
                L.Get("Z292397c802") + item.CategoryName,
                L.Get("Zd443ac64d7") + item.SizeText,
                L.Get("Zccafb5783f") + item.ModifiedText,
                L.Get("Zbf0ac89783") + item.StatusText,
                L.Get("Za2c8f89312") + item.Remark,
                L.Get("Z54d8f903db") + item.FailureCode,
                L.Get("Zf18325f885") + item.FailureDetail,
                L.Get("Z43a2e1aba0") + item.ErrorMessage,
                L.Get("Zdc7bc38bae") + item.SourcePath,
                L.Get("Z8f3cd6bf42") + item.PlannedTargetPath,
                L.Get("Z73e031450d") + item.TargetPath,
                L.Get("Z3113ff2980") + MoveText(item.MoveMethod),
                L.Get("Zc3bb2b7166") + StageText(item.Stage),
                L.Get("Zd4b0a8e174") + item.ContentHash,
                L.Get("Z7c3fb14231") + item.FileCount,
                L.Get("Z1664c7303f") + (item.SourceDeleted ? L.Get("Z30160a21b9") : L.Get("Z8bf5c10ad9")),
                L.Get("Z9fed32c522") + (item.SourceIntact ? L.Get("Z30160a21b9") : L.Get("Z8bf5c10ad9"))
            })
        };
        var host = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(12), BackColor = Color.White };
        host.Controls.Add(text);
        var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 0), BackColor = UiTheme.AppBack };
        frame.Controls.Add(host);
        var close = UiTheme.LightButton(L.Get("Z6c14bd7f6f"));
        close.Name = "close";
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
        MoveMethod.SameVolumeNative => L.Get("Zb2a4082da5"),
        MoveMethod.CrossVolumeVerifiedCopy => L.Get("Z91bf641e7b"),
        _ => L.Get("Z1b77bbc8ea")
    };

    private static string StageText(string? stage) => stage switch
    {
        "" or null => "",
        MoveStages.Planned => L.Get("Z629b530776"),
        MoveStages.Copying => L.Get("Zb81a073a8a"),
        MoveStages.Verified => L.Get("Z0db1008864"),
        MoveStages.Committed => L.Get("Z612157899b"),
        MoveStages.SourceDeleting => L.Get("Z86556fe7c2"),
        MoveStages.Completed => L.Get("Ze99b48a29b"),
        MoveStages.Failed => L.Get("Z3e3c8068bb"),
        MoveStages.Cancelled => L.Get("Za5ffdc95ee"),
        MoveStages.Partial => L.Get("Z5395180221"),
        MoveStages.Acknowledged => L.Get("Z9644304368"),
        _ => stage
    };
}
