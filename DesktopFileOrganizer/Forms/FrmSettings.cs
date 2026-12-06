using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

public sealed class FrmSettings : Form
{
    private readonly SettingService _settings;
    private readonly AutoStartService _autoStart;
    private readonly string _sourceRoot;
    private readonly AppSetting _original;
    private readonly TextBox _archive = new();
    private readonly CheckBox _autoClean = new ModernToggle();
    private readonly NumericUpDown _interval = new();
    private readonly CheckBox _autoStartBox = new ModernToggle();
    private readonly Label _autoStartState = new();
    private readonly NumericUpDown _recent = new();
    private readonly CheckBox _autoFolders = new ModernToggle();
    private readonly CheckBox _minimizeToTray = new ModernToggle();
    private readonly CheckBox _closeToTray = new ModernToggle();
    private readonly CheckBox _startMinimized = new ModernToggle();
    private readonly ListBox _whiteList = new();
    private readonly TextBox _whiteName = new();
    private readonly Label _error = new();
    private readonly ComboBox _language = new() { Name = "language", DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly AutoStartState _initialAutoStart;
    private bool _autoStartTouched;

    public AppSetting? SavedSetting { get; private set; }

    public bool InteractiveErrors { get; set; } = true;

    public string ErrorText => _error.Text;

    public FrmSettings(AppSetting setting, SettingService settings, AutoStartService autoStart, string sourceRoot)
    {
        _settings = settings;
        _autoStart = autoStart;
        _sourceRoot = sourceRoot;
        _original = setting.Clone();
        _initialAutoStart = autoStart.GetStatus().State;
        Build();
        LoadValues(setting);
    }

    public void ScrollAutoFoldersIntoView()
    {
        foreach (Control control in Controls)
        {
            if (control is Panel panel && panel.AutoScroll)
                panel.ScrollControlIntoView(_autoFolders);
        }
    }

    private void Build()
    {
        Text = L.Get("Phrase.Settings");
        Font = UiTheme.Ui;
        BackColor = UiTheme.AppBack;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 680);
        MinimumSize = new Size(640, 520);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        WindowChrome.Attach(this, 12);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = UiTheme.AppBack, Padding = new Padding(16, 8, 16, 4) };
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = UiTheme.AppBack
        };
        scroll.Resize += (_, _) => Fit(scroll, stack);

        _archive.BorderStyle = BorderStyle.None;
        _archive.BackColor = Color.White;
        var archiveHost = new RoundedHost { Dock = DockStyle.Fill, Height = 36, Margin = new Padding(0) };
        archiveHost.Place(_archive);
        var browse = UiTheme.LightButton(L.Get("Phrase.ChooseFolder"));
        browse.Click += (_, _) => Browse();
        browse.Margin = new Padding(8, 0, 0, 0);
        var archiveRow = new TableLayoutPanel { AutoSize = false, Dock = DockStyle.Top, ColumnCount = 2, Height = 40, Margin = new Padding(0, 4, 0, 0), BackColor = Color.White };
        archiveRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        archiveRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        archiveRow.Controls.Add(archiveHost, 0, 0);
        archiveRow.Controls.Add(browse, 1, 0);
        var archiveCard = Section(L.Get("Phrase.OrganizeSettings"), new Label { Text = L.Get("Phrase.ArchiveFolder2"), AutoSize = true, ForeColor = UiTheme.Muted }, archiveRow);

        _autoClean.Text = L.Get("Phrase.EnableAutoClean");
        _interval.Minimum = 1;
        _interval.Maximum = 1440;
        _interval.Width = 72;
        var intervalHost = new RoundedHost { Width = 108, Height = 36, Margin = new Padding(0, 2, 0, 0) };
        intervalHost.Place(_interval);
        _autoFolders.Text = L.Get("Phrase.OrganizeOrdinaryFoldersAutomaticallyOffB");
        _autoFolders.Height = 52;
        var autoCard = Section(L.Get("Phrase.AutoClean2"), _autoClean, Row(L.Get("Phrase.IntervalMinutes"), intervalHost), _autoFolders);

        _autoStartBox.Text = L.Get("Phrase.RunAtStartup");
        _autoStartBox.CheckedChanged += (_, _) => _autoStartTouched = true;
        _autoStartState.AutoSize = true;
        _autoStartState.ForeColor = UiTheme.Warning;
        _minimizeToTray.Text = L.Get("Phrase.HideToTheTrayWhenMinimized");
        _closeToTray.Text = L.Get("Phrase.HideToTheTrayWhenThe");
        _startMinimized.Text = L.Get("Phrase.StartMinimizedDoesNotChangeRun");
        foreach (var toggle in new[] { _autoClean, _autoStartBox, _minimizeToTray, _closeToTray, _startMinimized })
        {
            toggle.Width = 560;
            toggle.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        }

        _autoFolders.Width = 560;
        var backgroundCard = Section(L.Get("Phrase.Background"), _autoStartBox, _autoStartState, _minimizeToTray, _closeToTray, _startMinimized);

        _recent.Minimum = 0;
        _recent.Maximum = 1440;
        _recent.Width = 72;
        var recentHost = new RoundedHost { Width = 108, Height = 36, Margin = new Padding(0, 2, 0, 0) };
        recentHost.Place(_recent);
        var safetyCard = Section(L.Get("Phrase.Safety"),
            Row(L.Get("Phrase.RecentChangeProtectionMinutes0Turns"), recentHost),
            new Label { Text = L.Get("Phrase.ProjectFoldersShortcutsProgramsAndThe"), AutoSize = true, ForeColor = UiTheme.Muted, MaximumSize = new Size(560, 0) });

        var whiteCard = new RoundedPanel { Height = 188, Width = 640, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(12, 8, 12, 8), BackColor = Color.White };
        _whiteList.Dock = DockStyle.Fill;
        _whiteList.BorderStyle = BorderStyle.None;
        _whiteList.BackColor = Color.White;
        _whiteName.PlaceholderText = L.Get("Phrase.EnterAFileOrFolderName");
        _whiteName.BorderStyle = BorderStyle.None;
        _whiteName.BackColor = Color.White;
        var nameHost = new RoundedHost { Width = 240, Height = 36, Margin = new Padding(0, 0, 8, 0) };
        nameHost.Place(_whiteName);
        var add = UiTheme.LightButton(L.Get("Phrase.Add"));
        var remove = UiTheme.LightButton(L.Get("Phrase.Remove"));
        add.Click += (_, _) => AddName();
        remove.Click += (_, _) =>
        {
            if (_whiteList.SelectedItem != null)
                _whiteList.Items.Remove(_whiteList.SelectedItem);
        };
        var whiteButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.LeftToRight, BackColor = Color.White };
        whiteButtons.Controls.Add(nameHost);
        whiteButtons.Controls.Add(add);
        whiteButtons.Controls.Add(remove);
        whiteCard.Controls.Add(_whiteList);
        whiteCard.Controls.Add(new Label { Text = L.Get("Phrase.WhitelistByNameCaseInsensitive"), Dock = DockStyle.Top, AutoSize = true, ForeColor = UiTheme.Muted, BackColor = Color.White });
        whiteCard.Controls.Add(whiteButtons);

        _error.AutoSize = true;
        _error.ForeColor = UiTheme.Danger;
        _error.Margin = new Padding(0, 4, 0, 8);
        var buttons = new Panel { Dock = DockStyle.Bottom, Height = 64, Padding = new Padding(16, 12, 16, 12), BackColor = UiTheme.AppBack };
        var buttonRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = UiTheme.AppBack };
        var save = UiTheme.PrimaryButton(L.Get("Phrase.SaveSettings"));
        save.Name = "saveSettings";
        var cancel = UiTheme.LightButton(L.Get("Phrase.Cancel"));
        cancel.Name = "cancelSettings";
        save.Click += (_, _) => SaveAndClose();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        buttonRow.Controls.Add(save);
        buttonRow.Controls.Add(cancel);
        buttons.Controls.Add(buttonRow);

        _language.Items.Add(new LanguageChoice(string.Empty));
        _language.Items.Add(new LanguageChoice("en"));
        _language.Items.Add(new LanguageChoice("zh-Hans"));
        _language.SelectedIndex = 0;
        var languageCard = Section(L.Get("Settings.LanguageTitle"), _language);
        stack.Controls.Add(new Label { Text = L.Format("Settings.SourceFixed", _sourceRoot), AutoSize = true, ForeColor = UiTheme.Muted, Margin = new Padding(0, 0, 0, 8) });
        stack.Controls.Add(languageCard);
        stack.Controls.Add(archiveCard);
        stack.Controls.Add(autoCard);
        stack.Controls.Add(backgroundCard);
        stack.Controls.Add(safetyCard);
        stack.Controls.Add(whiteCard);
        stack.Controls.Add(_error);
        scroll.Controls.Add(stack);
        Controls.Add(scroll);
        Controls.Add(buttons);
        Load += (_, _) => Fit(scroll, stack);
    }

    private static void Fit(Control scroll, FlowLayoutPanel stack)
    {
        var width = Math.Max(280, scroll.ClientSize.Width - scroll.Padding.Horizontal);
        stack.Width = width;
        foreach (Control child in stack.Controls)
        {
            var target = Math.Max(240, width - child.Margin.Horizontal);
            if (child is Label heading)
            {
                heading.MaximumSize = new Size(target, 0);
                heading.Width = target;
                continue;
            }

            child.Width = target;
            if (child is not RoundedPanel panel)
                continue;
            var flow = panel.Controls.OfType<FlowLayoutPanel>().FirstOrDefault(item => item.Name == "section");
            if (flow == null)
                continue;
            var inner = Math.Max(200, panel.ClientSize.Width - panel.Padding.Horizontal);
            flow.Width = inner;
            var height = panel.Padding.Vertical;
            foreach (Control row in flow.Controls)
            {
                var rowWidth = Math.Max(160, inner - row.Margin.Horizontal);
                row.MinimumSize = new Size(rowWidth, row.MinimumSize.Height);
                row.Width = rowWidth;
                if (row is Label label)
                    label.MaximumSize = new Size(rowWidth, 0);
                if (row is TableLayoutPanel table)
                    table.Height = 40;
                height += Math.Max(row.Height, row.PreferredSize.Height) + row.Margin.Vertical;
            }

            panel.Height = Math.Max(72, height + 8);
        }
    }

    private static Panel Section(string title, params Control[] rows)
    {
        var card = new RoundedPanel
        {
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0, 0, 0, 8),
            BackColor = Color.White,
            Height = 88
        };
        var flow = new FlowLayoutPanel
        {
            Name = "section",
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.White
        };
        flow.Controls.Add(new Label { Text = title, AutoSize = true, Font = UiTheme.UiBold, ForeColor = UiTheme.Text, Margin = new Padding(0, 0, 0, 6), BackColor = Color.White });
        foreach (var row in rows)
        {
            row.Margin = new Padding(0, 2, 0, 2);
            if (row is Label label)
                label.BackColor = Color.White;
            flow.Controls.Add(row);
        }

        card.Controls.Add(flow);
        return card;
    }

    private static FlowLayoutPanel Row(string label, Control input)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 8, 8, 0) });
        row.Controls.Add(input);
        return row;
    }

    private void LoadValues(AppSetting setting)
    {
        _archive.Text = setting.ArchiveRootPath;
        _autoClean.Checked = setting.EnableAutoClean;
        _interval.Value = Math.Clamp(setting.AutoCleanIntervalMinutes, 1, 1440);
        _recent.Value = Math.Clamp(setting.IgnoreRecentModifiedMinutes, 0, 1440);
        _autoFolders.Checked = setting.EnableAutoCleanFolders;
        _minimizeToTray.Checked = setting.MinimizeToTray;
        _closeToTray.Checked = setting.CloseToTray;
        _startMinimized.Checked = setting.StartMinimized;
        _whiteList.Items.Clear();
        foreach (var name in SettingService.NormalizeNames(setting.WhiteListNames))
            _whiteList.Items.Add(name);
        SelectLanguage(setting.UiLanguage);

        var status = _autoStart.GetStatus();
        _autoStartBox.ThreeState = status.State == AutoStartState.ReadFailed;
        _autoStartBox.CheckState = status.State switch
        {
            AutoStartState.Enabled => CheckState.Checked,
            AutoStartState.PathMismatch => CheckState.Checked,
            AutoStartState.ReadFailed => CheckState.Indeterminate,
            _ => CheckState.Unchecked
        };
        _autoStartState.Text = status.State switch
        {
            AutoStartState.PathMismatch => L.Get("Phrase.TheRegistryPathDoesNotMatch"),
            AutoStartState.ReadFailed =>L.Format("Phrase.CouldNotReadRunAtStartup2", status.Error),
            _ => string.Empty
        };
        _autoStartTouched = false;
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = L.Get("Phrase.ChooseArchiveFolder"), UseDescriptionForTitle = true };
        if (Directory.Exists(_archive.Text))
            dialog.SelectedPath = _archive.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _archive.Text = dialog.SelectedPath;
    }

    private void AddName()
    {
        var name = _whiteName.Text.Trim();
        if (name.Length == 0)
            return;
        if (_whiteList.Items.Cast<string>().Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
        {
            _error.Text = L.Get("Phrase.ThatNameIsAlreadyOnThe");
            return;
        }

        _whiteList.Items.Add(name);
        _whiteName.Clear();
        _error.Text = string.Empty;
    }

    private void SaveAndClose()
    {
        var next = _original.Clone();
        next.ArchiveRootPath = _archive.Text.Trim();
        next.EnableAutoClean = _autoClean.Checked;
        next.AutoCleanIntervalMinutes = (int)_interval.Value;
        next.IgnoreRecentModifiedMinutes = (int)_recent.Value;
        next.EnableAutoCleanFolders = _autoFolders.Checked;
        next.MinimizeToTray = _minimizeToTray.Checked;
        next.CloseToTray = _closeToTray.Checked;
        next.StartMinimized = _startMinimized.Checked;
        next.TrayHintShown = _original.TrayHintShown;
        next.PreviewGraceSeconds = _original.PreviewGraceSeconds <= 0 ? 120 : _original.PreviewGraceSeconds;
        next.WhiteListNames = _whiteList.Items.Cast<string>().ToList();
        next.UiLanguage = (_language.SelectedItem as LanguageChoice)?.Code ?? string.Empty;
        next.EnableAutoStart = _autoStartBox.CheckState == CheckState.Checked;

        var isolation = AppRuntime.DescribeIsolation(_sourceRoot, next.ArchiveRootPath);
        if (isolation != null)
        {
            _error.Text = isolation;
            ShowProblem(isolation, L.Get("Phrase.CouldNotSave"));
            return;
        }

        var validation = new PathValidationService().ValidateArchiveRoot(next.ArchiveRootPath, _sourceRoot);
        if (!string.IsNullOrWhiteSpace(next.ArchiveRootPath) && !validation.IsValid)
        {
            _error.Text = validation.Message;
            ShowProblem(validation.Message, L.Get("Phrase.CouldNotSave"));
            return;
        }

        if (next.EnableAutoClean && !validation.IsValid)
        {
            ShowProblem(L.Get("Phrase.AutoCleanNeedsASafeArchive"), L.Get("Phrase.CouldNotSave"));
            return;
        }

        if (next.EnableAutoClean && !_original.EnableAutoClean)
        {
            var confirm = MessageBox.Show(this, L.Get("Phrase.AfterYouTurnThisOnThe"), L.Get("Phrase.EnableAutoClean"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes)
                return;
        }

        try
        {
            _settings.Save(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _error.Text =L.Format("Phrase.CouldNotSaveSettings", ex.Message);
            ShowProblem(_error.Text, L.Get("Phrase.SaveFailed"));
            return;
        }

        if (_autoStartTouched || _initialAutoStart == AutoStartState.PathMismatch && next.EnableAutoStart)
        {
            try
            {
                _autoStart.SetAutoStart(next.EnableAutoStart);
            }
            catch (InvalidOperationException ex)
            {
                ShowProblem(L.Format("Phrase.SettingsWereSavedButRunAt", ex.Message), L.Get("Phrase.StartupFailed"));
            }
        }
        else if (_initialAutoStart == AutoStartState.ReadFailed)
        {
            ShowProblem(L.Get("Phrase.SettingsWereSavedRunAtStartup"), L.Get("Phrase.StartupWasNotChanged"));
        }

        var reloaded = _settings.Load();
        if (reloaded.IsCorrupt)
        {
            ShowProblem(L.Format("Phrase.CouldNotReadTheSettingsBack", reloaded.Error), L.Get("Phrase.SaveFailed"));
            return;
        }

        SavedSetting = reloaded.Setting;
        if (!string.Equals(next.UiLanguage ?? string.Empty, _original.UiLanguage ?? string.Empty, StringComparison.Ordinal))
            ShowProblem(L.Get("Settings.LanguageRestart"), L.Get("Settings.LanguageTitle"));
        DialogResult = DialogResult.OK;
        Close();
    }

    private void SelectLanguage(string? code)
    {
        foreach (var item in _language.Items)
        {
            if (item is LanguageChoice choice && string.Equals(choice.Code, code ?? string.Empty, StringComparison.Ordinal))
            {
                _language.SelectedItem = choice;
                return;
            }
        }
    }

    private sealed class LanguageChoice
    {
        public LanguageChoice(string code) => Code = code;

        public string Code { get; }

        public override string ToString() => Code switch
        {
            "en" => L.Get("Language.English"),
            "zh-Hans" => L.Get("Language.ZhHans"),
            _ => L.Get("Language.System")
        };
    }

    private void ShowProblem(string message, string title)
    {
        if (InteractiveErrors)
            MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    public void SaveForTest() => SaveAndClose();

    public void SetArchiveForTest(string path) => _archive.Text = path;

#if DFO_TEST_DRIVER
    public void PrepareExerciseValues(int intervalMinutes, string whitelistName)
    {
        _interval.Value = Math.Clamp(intervalMinutes, (int)_interval.Minimum, (int)_interval.Maximum);
        _whiteList.Items.Clear();
        if (!string.IsNullOrWhiteSpace(whitelistName))
            _whiteList.Items.Add(whitelistName.Trim());
        _autoClean.Checked = false;
    }
#endif
}
