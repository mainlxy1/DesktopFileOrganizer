using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmItemDetail : Form
{
    public FrmItemDetail(FileMoveItem item)
    {
        Text = L.Get("Phrase.ItemDetails");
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
            {L.Format("Phrase.Name", item.Name), L.Format("Phrase.Type", item.KindText), L.Format("Phrase.Category", item.CategoryName), L.Format("Phrase.Size", item.SizeText), L.Format("Phrase.Modified", item.ModifiedText), L.Format("Phrase.Status", item.StatusText), L.Format("Phrase.Details", item.Remark), L.Format("Phrase.CleanupCode", item.FailureCode), L.Format("Phrase.CleanupDetails", item.FailureDetail), L.Format("Phrase.Error", item.ErrorMessage), L.Format("Phrase.OriginalPath", item.SourcePath), L.Format("Phrase.PlannedDestination", item.PlannedTargetPath), L.Format("Phrase.ActualDestinationValue", item.TargetPath), L.Format("Phrase.MoveMethod", MoveText(item.MoveMethod)), L.Format("Phrase.Stage", StageText(item.Stage)), L.Format("Phrase.ContentChecksum", item.ContentHash), L.Format("Phrase.FileCount", item.FileCount), L.Format("Phrase.SourceDeleted", (item.SourceDeleted ? L.Get("Phrase.Yes") : L.Get("Phrase.No"))), L.Format("Phrase.SourceLeftUnchanged", (item.SourceIntact ? L.Get("Phrase.Yes") : L.Get("Phrase.No")))})
        };
        var host = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(12), BackColor = Color.White };
        host.Controls.Add(text);
        var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 0), BackColor = UiTheme.AppBack };
        frame.Controls.Add(host);
        var close = UiTheme.LightButton(L.Get("Common.Close"));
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
        MoveMethod.SameVolumeNative => L.Get("Phrase.SameVolumeMove"),
        MoveMethod.CrossVolumeVerifiedCopy => L.Get("Phrase.CrossVolumeCopyAndVerify"),
        _ => L.Get("Phrase.NotMovedYet")
    };

    private static string StageText(string? stage) => stage switch
    {
        "" or null => "",
        MoveStages.Planned => L.Get("Phrase.Planned"),
        MoveStages.Copying => L.Get("Stage.Copying"),
        MoveStages.Verified => L.Get("Phrase.Verified"),
        MoveStages.Committed => L.Get("Phrase.Committed"),
        MoveStages.SourceDeleting => L.Get("Stage.CleaningSource"),
        MoveStages.Completed => L.Get("Phrase.Completed"),
        MoveStages.Failed => L.Get("Batch.Failed"),
        MoveStages.Cancelled => L.Get("Batch.Cancelled"),
        MoveStages.Partial => L.Get("Label.PartiallyComplete"),
        MoveStages.Acknowledged => L.Get("Phrase.Dismissed"),
        _ => stage
    };
}
