namespace DesktopFileOrganizer.Forms;

public sealed class FrmConfirm : Form
{
    public FrmConfirm(string title, string message, string acceptText, string cancelText)
    {
        Text = title;
        Font = UiTheme.Ui;
        BackColor = UiTheme.AppBack;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 136);
        MinimumSize = new Size(480, 136);
        WindowChrome.Attach(this, 10);

        var text = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            MaximumSize = new Size(500, 0),
            BackColor = Color.White,
            ForeColor = UiTheme.Text,
            Text = message,
            Font = UiTheme.Ui
        };
        var accept = UiTheme.PrimaryButton(acceptText);
        accept.Name = "confirmAccept";
        var cancel = UiTheme.LightButton(cancelText);
        cancel.Name = "confirmCancel";
        accept.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(12, 8, 12, 12),
            BackColor = UiTheme.AppBack
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(accept);
        var host = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 8, 16, 0), BackColor = Color.White, Margin = new Padding(12, 4, 12, 0) };
        host.Controls.Add(text);
        Controls.Add(host);
        Controls.Add(buttons);
        AcceptButton = accept;
        CancelButton = cancel;
    }
}
