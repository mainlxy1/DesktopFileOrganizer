#if DFO_TEST_DRIVER
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmVisualGallery : Form
{
    public FrmVisualGallery()
    {
        Text = L.Get("Phrase.RoundedControlCheck");
        Font = UiTheme.Ui;
        BackColor = UiTheme.AppBack;
        ClientSize = new Size(980, 720);
        StartPosition = FormStartPosition.CenterScreen;
        WindowChrome.Attach(this, 12);
        var root = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(16),
            BackColor = UiTheme.AppBack
        };
        root.Controls.Add(Row(UiTheme.AppBack, L.Get("Phrase.LightGrayBackground")));
        root.Controls.Add(Row(Color.White, L.Get("Phrase.WhiteBackground")));
        root.Controls.Add(Row(UiTheme.Selected, L.Get("Phrase.LightBlueBackground")));
        root.Controls.Add(Extras());
        Controls.Add(root);
        Load += (_, _) =>
        {
            foreach (Control child in root.Controls)
                child.Width = Math.Max(640, root.ClientSize.Width - 40);
        };
    }

    private static Control Row(Color back, string caption)
    {
        var panel = new Panel { Height = 168, BackColor = back, Margin = new Padding(0, 0, 0, 12), Padding = new Padding(12) };
        var title = new Label { Text = caption, AutoSize = true, ForeColor = UiTheme.Muted, Location = new Point(12, 8), BackColor = back };
        var normal = Button(L.Get("Phrase.Normal"), ButtonTone.Neutral, 12, 36);
        var primary = Button(L.Get("Phrase.ScanDesktop"), ButtonTone.Primary, 110, 36);
        var success = Button(L.Get("Phrase.OrganizeSelected"), ButtonTone.Success, 230, 36);
        var disabled = Button(L.Get("Phrase.Disabled"), ButtonTone.Neutral, 360, 36);
        disabled.Enabled = false;
        var hover = Button(L.Get("Phrase.Hover"), ButtonTone.Neutral, 460, 36);
        hover.ShowState(true, false);
        var pressed = Button(L.Get("Phrase.Pressed"), ButtonTone.Primary, 560, 36);
        pressed.ShowState(false, true);
        var focused = Button(L.Get("Phrase.Focus"), ButtonTone.Neutral, 680, 36);
        var card = new RoundedPanel { Location = new Point(12, 84), Size = new Size(160, 68), BackColor = Color.White };
        card.Controls.Add(new Label { Text = "26", Font = UiTheme.Stat, ForeColor = UiTheme.Primary, Location = new Point(12, 4), AutoSize = true, BackColor = Color.Transparent });
        card.Controls.Add(new Label { Text = L.Get("Phrase.Ready"), ForeColor = UiTheme.Muted, Location = new Point(12, 28), AutoSize = true, BackColor = Color.Transparent });
        var box = new TextBox { PlaceholderText = L.Get("Phrase.SearchByName"), BorderStyle = BorderStyle.None, BackColor = Color.White, Width = 140 };
        var host = new RoundedHost { Location = new Point(180, 88), Width = 180, ShowSearchIcon = true };
        host.Place(box);
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
        combo.Items.AddRange(new object[] { L.Get("Phrase.AllStatuses"), L.Get("Phrase.ReadyToMove"), L.Get("Phrase.Protected2") });
        combo.SelectedIndex = 0;
        var comboHost = new RoundedHost { Location = new Point(380, 88), Width = 140 };
        comboHost.Place(combo);
        var toggle = new ModernToggle { Text = L.Get("Phrase.EnableAutoClean"), Location = new Point(540, 92), Width = 180, BackColor = back };
        panel.Controls.AddRange(new Control[] { title, normal, primary, success, disabled, hover, pressed, focused, card, host, comboHost, toggle });
        panel.Controls.Add(focused);
        focused.TabIndex = 0;
        return panel;
    }

    private static RoundedButton Button(string text, ButtonTone tone, int x, int y)
    {
        return new RoundedButton { Text = text, Tone = tone, Location = new Point(x, y), Width = 96 };
    }

    private Control Extras()
    {
        var panel = new Panel { Height = 120, BackColor = UiTheme.AppBack };
        var pill = new StatusPill { Text = L.Get("Phrase.ReadyToMove"), Location = new Point(12, 16) };
        var progress = new ScanProgressBar { Location = new Point(120, 24), Width = 220, Indeterminate = false, Maximum = 100, Value = 40 };
        var check = new CheckBox { Text = L.Get("Phrase.SelectedOnly"), Location = new Point(360, 20), AutoSize = true, ForeColor = UiTheme.Text };
        var migration = UiTheme.LightButton(L.Get("Phrase.SettingsWindow"));
        migration.Location = new Point(500, 12);
        migration.Click += (_, _) => ShowMigration();
        var detail = UiTheme.LightButton(L.Get("Phrase.DetailWindow"));
        detail.Location = new Point(620, 12);
        detail.Click += (_, _) => ShowDetail();
        panel.Controls.AddRange(new Control[] { pill, progress, check, migration, detail });
        return panel;
    }

    private void ShowMigration()
    {
        using var dialog = new Form
        {
            Text = L.Get("Phrase.OlderSettingsWereFound"),
            ClientSize = new Size(720, 420),
            StartPosition = FormStartPosition.CenterParent,
            Font = UiTheme.Ui,
            BackColor = UiTheme.AppBack,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false
        };
        WindowChrome.Attach(dialog, 12);
        var message = new Label
        {
            Dock = DockStyle.Top,
            Height = 48,
            Text = L.Get("Phrase.TwoOldSettingsWereFoundCarrying"),
            Padding = new Padding(16, 12, 16, 0)
        };
        var list = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
        list.Items.Add(L.Get("Phrase.IsolatedSampleAAutoCleanIs"));
        list.Items.Add(L.Get("Phrase.IsolatedSampleBRunAtStartup"));
        var detailBox = new TextBox { Dock = DockStyle.Bottom, Height = 90, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Text = L.Get("Phrase.NothingIsSelectedTheProgramWill") };
        var skip = UiTheme.LightButton(L.Get("Phrase.NotNow"));
        var use = UiTheme.PrimaryButton(L.Get("Phrase.UseSelectedSettings"));
        skip.DialogResult = DialogResult.Cancel;
        use.DialogResult = DialogResult.OK;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 48, Padding = new Padding(12), BackColor = UiTheme.AppBack };
        buttons.Controls.Add(skip);
        buttons.Controls.Add(use);
        dialog.Controls.Add(list);
        dialog.Controls.Add(detailBox);
        dialog.Controls.Add(message);
        dialog.Controls.Add(buttons);
        dialog.AcceptButton = use;
        dialog.CancelButton = skip;
        dialog.ShowDialog(this);
    }

    private void ShowDetail()
    {
        using var dialog = new FrmItemDetail(new FileMoveItem
        {
            Name = "mix-00.pdf",
            Kind = ItemKind.File,
            Extension = ".pdf",
            CategoryName = "PDF",
            SourcePath = @"E:\_dfo_tests\sample\mix-00.pdf",
            PlannedTargetPath = @"E:\_dfo_tests\sample\archive\mix-00.pdf",
            TargetPath = @"E:\_dfo_tests\sample\archive\mix-00.pdf",
            Remark = L.Get("Phrase.IsolatedSample"),
            MoveMethod = MoveMethod.CrossVolumeVerifiedCopy
        });
        dialog.ShowDialog(this);
    }
}

#endif
