using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

public partial class FrmMain : Form
{
    private readonly AppLaunchOptions _options;
    private readonly SettingService _settings;
    private readonly DesktopCleanService _clean;
    private readonly CleanHistoryService _history;
    private readonly AutoStartService _autoStart;
    private readonly AutoCleanScheduler _scheduler;
    private readonly CleanExecutionHost _host = new();
    private readonly string _sourceRoot;
    private readonly List<FileMoveItem> _items = new();
    private readonly BindingList<FileMoveItem> _view = new();
    private readonly BindingSource _binding = new();
    private readonly List<string> _logLines = new();

    private AppSetting _applied = new();
    private string _signature = string.Empty;
    private bool _previewValid;
    private string _invalidReason = string.Empty;
    private bool _manualPreviewActive;
    private bool _closeAfterCancel;
    private CancellationTokenSource? _runCts;
    private readonly ProgressMailbox<MoveProgressInfo> _moveMail = new(info => info.Stage ?? string.Empty);
    private readonly ProgressMailbox<ScanProgressInfo> _scanMail = new(info => (info.Phase ?? string.Empty) + "|" + (info.Stage ?? string.Empty));
    private readonly Queue<FileMoveItem> _finished = new();
    private readonly object _finishedGate = new();
    private System.Windows.Forms.Timer? _moveTimer;
    private System.Windows.Forms.Timer? _searchTimer;
    private int _moveEpoch;
    private int _scanEpoch;
    private int _plannedCount;
    private int _finishedCount;
    private long _speedBytes;
    private long _speedTick;
    private double _smoothSpeed;
    private bool _pinStatus;
    private int _chromeSuspend;
    private bool _preparing;
    private readonly HashSet<string> _visibleIds = new(StringComparer.Ordinal);

    private Label _lblVersion = null!;
    private Label _lblAuto = null!;
    private Label _lblTotal = null!;
    private Label _lblPending = null!;
    private Label _lblProtected = null!;
    private Label _lblConfirm = null!;
    private Label _lblScan = null!;
    private Label _lblSuccess = null!;
    private Label _lblPartial = null!;
    private Label _lblFailed = null!;
    private CheckBox _chkSelectedOnly = null!;
    private Panel _emptyPanel = null!;
    private Label _emptyText = null!;
    private Button _btnClearFilter = null!;
    private readonly List<StatCard> _statCards = new();
    private bool _filterMute;
    private bool _scanning;
    private int _scanRenderDepth;
    private bool _scanRenderPending;
    private bool _scanRenderBar;
    private ScanProgressInfo? _lastScan;
    private readonly Stopwatch _scanWatch = new();
    private System.Windows.Forms.Timer? _scanClock;
    private int _shownCompleted = -1;
    private string _shownScope = string.Empty;
    private long _lastScanUiTick;
#if DFO_TEST_DRIVER
    private bool _savedProgressShot;
#endif
    private Button _btnPreview = null!;
    private readonly ToolTip _tips = new();
    private Button _btnScan = null!;
    private Button _btnStart = null!;
    private Button _btnUndo = null!;
    private Button _btnArchive = null!;
    private Button _btnHistory = null!;
    private Button _btnSettings = null!;
    private Button _btnCancel = null!;
    private Panel _scanNotice = null!;
    private Label _scanNoticeText = null!;
    private TextBox _txtSearch = null!;
    private ComboBox _cboCategory = null!;
    private ComboBox _cboStatus = null!;
    private LinkLabel _lblSelected = null!;
    private DataGridView _grid = null!;
    private Label _lblStatus = null!;
    private Label _lblCurrent = null!;
    private LinkLabel _lblArchive = null!;
    private ScanProgressBar _progress = null!;
    private TextBox _txtLog = null!;
    private Panel _logHost = null!;
    private Button _btnLog = null!;
    private NotifyIcon? _tray;
    private EventWaitHandle? _showEvent;
    private System.Windows.Forms.Timer? _idleTimer;
    private bool _exitRequested;
    private bool _restoringFromTray;
    private Icon? _iconIdle;
    private Icon? _iconRun;
    private Icon? _iconPaused;
    private Icon? _iconError;

    public FrmMain() : this(AppLaunchOptions.Production)
    {
    }

    public FrmMain(AppLaunchOptions options)
    {
        _options = options;
        if (!options.Automation)
            _sourceRoot = PathHelper.DesktopDirectory;
        else if (string.IsNullOrWhiteSpace(options.SourceRoot))
            throw new InvalidOperationException(L.Get("Z1d7782c5b0"));
        else
            _sourceRoot = options.SourceRoot;
        _settings = new SettingService();
        _history = new CleanHistoryService();
        _clean = new DesktopCleanService(history: _history);
        _autoStart = new AutoStartService(Application.ExecutablePath, options.Automation ? @"Software\DesktopFileOrganizerTests\Isolated" : null);
        _scheduler = new AutoCleanScheduler(_settings, RunScheduledCleanAsync, SynchronizationContext.Current, Path.Combine(AppRuntime.StateDirectory, "scheduler-state.json"))
        {
            Suppress = options.Automation
        };
        _scheduler.OnPreviewExpired = () =>
        {
            if (!IsHandleCreated || IsDisposed)
                return;
            BeginInvoke(() =>
            {
                _manualPreviewActive = false;
                if (_scheduler.Activity == AppActivity.ViewingPreview)
                    _scheduler.SetActivity(AppActivity.Idle);
                RefreshChrome();
            });
        };
        _scheduler.StatusChanged += () =>
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(RefreshChrome);
        };

        InitializeComponent();
        BuildInterface();
        LoadAppliedSettings();
        if (!options.Automation)
            _scheduler.ApplySavedSettings();
        else
            _lblAuto.Text = L.Get("Zd9fbba3c05");

#if DFO_TEST_DRIVER
        Shown += async (_, _) =>
        {
            if (_options.StayMilliseconds > 0)
            {
                var stay = new System.Windows.Forms.Timer { Interval = _options.StayMilliseconds };
                stay.Tick += (_, _) =>
                {
                    stay.Stop();
                    stay.Dispose();
                    _exitRequested = true;
                    Close();
                };
                stay.Start();
            }

            if (!string.IsNullOrWhiteSpace(_options.AutoOnceFile))
            {
                try
                {
                    await PreviewAsync();
                    var before = _items.Count(SelectionPolicy.IsExecutableSelection);
                    await RunScheduledCleanAsync(_applied, CancellationToken.None);
                    File.WriteAllText(_options.AutoOnceFile, "beforeSelected=" + before + " previewValid=" + _previewValid + " afterSelected=" + _items.Count(SelectionPolicy.IsExecutableSelection));
                }
                catch (Exception ex)
                {
                    File.WriteAllText(_options.AutoOnceFile, ex.ToString());
                    Environment.ExitCode = 3;
                }
                _exitRequested = true;
                Close();
                return;
            }

            if (_options.ExitDuringClean)
            {
                try
                {
                    _exitRequested = true;
                    await PreviewAsync();
                    await StartAsync();
                }
                catch (Exception ex)
                {
                    var dir = AppRuntime.LogsDirectory;
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "exit-during-clean.txt"), ex.ToString());
                    Environment.ExitCode = 3;
                }
                if (!IsDisposed)
                {
                    _exitRequested = true;
                    Close();
                }
                return;
            }

            if (_options.ExerciseUi)
            {
                try
                {
                    await ExerciseUiAsync(_options.ExerciseDirectory!);
                }
                catch (Exception ex)
                {
                    Directory.CreateDirectory(_options.ExerciseDirectory!);
                    File.WriteAllText(Path.Combine(_options.ExerciseDirectory!, "exercise-error.txt"), ex.ToString());
                    Environment.ExitCode = 3;
                }
                _exitRequested = true;
                Close();
                return;
            }

            if (!_options.DumpUi)
                return;
            try
            {
                await PreviewAsync();
                SaveUiEvidence(_options.DumpUiDirectory!);
            }
            catch (Exception ex)
            {
                Directory.CreateDirectory(_options.DumpUiDirectory!);
                File.WriteAllText(Path.Combine(_options.DumpUiDirectory!, "dump-error.txt"), ex.ToString());
                Environment.ExitCode = 3;
            }
            Close();
        };
#endif
    }

    private void BuildInterface()
    {
        Text = L.Get("Z57f21c381d");
        Font = UiTheme.Ui;
        BackColor = UiTheme.AppBack;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1200, 800);
        MinimumSize = new Size(980, 680);
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        WindowChrome.Attach(this, 12);
#if DFO_TEST_DRIVER
        UiLatencyProbe.Attach(this);
#endif

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(12),
            BackColor = UiTheme.AppBack
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 4; i++)
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildStats(), 0, 1);
        root.Controls.Add(BuildToolbar(), 0, 2);
        root.Controls.Add(BuildFilter(), 0, 3);
        root.Controls.Add(BuildGrid(), 0, 4);
        root.Controls.Add(BuildBottom(), 0, 5);
        Controls.Add(root);
        FormClosing += OnFormClosing;
        Resize += (_, _) =>
        {
            if (!_restoringFromTray && WindowState == FormWindowState.Minimized && _applied.MinimizeToTray && !_exitRequested)
                HideToTray(showHint: false);
        };
        CreateTray();
        ListenForActivation();
        _idleTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _idleTimer.Tick += (_, _) => ExpirePreviewIfIdle();
        _idleTimer.Start();
        RestoreWindowBounds();
    }

    private Control BuildHeader()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 8) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = new Label { Text = L.Get("Z57f21c381d"), Font = UiTheme.Title, ForeColor = UiTheme.Text, AutoSize = true };
        var version = AssemblyVersionText();
        var sourceText = _options.Automation
            ? L.Get("Z393e769d23") + version + L.Get("Z53c5939b6a") + _sourceRoot
            : L.Get("Z393e769d23") + version + L.Get("Z6c742d5353");
        _lblVersion = new Label { Text = sourceText, ForeColor = UiTheme.Muted, AutoSize = true };
        var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        left.Controls.Add(title);
        left.Controls.Add(_lblVersion);
        _lblAuto = new StatusPill { Text = L.Get("Z14ba4e460e"), AutoSize = true, Margin = new Padding(12, 8, 0, 0) };
        panel.Controls.Add(left, 0, 0);
        panel.Controls.Add(_lblAuto, 1, 0);
        return panel;
    }

    private Control BuildStats()
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 8, Margin = new Padding(0, 0, 0, 8), Height = 72, BackColor = UiTheme.AppBack };
        for (var i = 0; i < 8; i++)
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12.5f));
        _lblTotal = AddStat(table, 0, L.Get("Stat.Desktop"), null, UiTheme.Text);
        _lblPending = AddStat(table, 1, L.Get("Stat.Pending"), ItemStatus.PendingMove, UiTheme.Primary);
        _lblProtected = AddStat(table, 2, L.Status(ItemStatus.Protected), ItemStatus.Protected, UiTheme.Protect);
        _lblConfirm = AddStat(table, 3, L.Status(ItemStatus.PendingConfirm), ItemStatus.PendingConfirm, UiTheme.Warning);
        _lblScan = AddStat(table, 4, L.Status(ItemStatus.NeedsFullScan), ItemStatus.NeedsFullScan, UiTheme.Scan);
        _lblSuccess = AddStat(table, 5, L.Status(ItemStatus.Success), ItemStatus.Success, UiTheme.Success);
        _lblPartial = AddStat(table, 6, L.Status(ItemStatus.PartialComplete), ItemStatus.PartialComplete, UiTheme.Partial);
        _lblFailed = AddStat(table, 7, L.Status(ItemStatus.Failed), ItemStatus.Failed, UiTheme.Danger);
        return table;
    }

    private Label AddStat(TableLayoutPanel table, int column, string caption, ItemStatus? status, Color color)
    {
        var card = UiTheme.CardPanel();
        card.Name = "stat:" + (status?.ToString() ?? "All");
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(0, 0, 8, 0);
        card.Cursor = Cursors.Hand;
        card.TabStop = true;
        var value = new Label { Name = "statValue:" + (status?.ToString() ?? "All"), Text = "0", Font = UiTheme.Stat, ForeColor = color, AutoSize = true, Dock = DockStyle.Top, Cursor = Cursors.Hand, BackColor = Color.Transparent };
        var label = new Label { Name = "statCaption", Text = caption, ForeColor = UiTheme.Muted, AutoSize = true, Dock = DockStyle.Top, Cursor = Cursors.Hand, BackColor = Color.Transparent };
        card.Controls.Add(label);
        card.Controls.Add(value);
        var stat = new StatCard(card, value, label, status, color);
        _statCards.Add(stat);
        void Choose(object? sender, EventArgs e) => ApplyStatFilter(status);
        card.Click += Choose;
        value.Click += Choose;
        label.Click += Choose;
        card.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Space))
                return;
            ApplyStatFilter(status);
            e.Handled = true;
        };
        card.MouseEnter += (_, _) => { stat.Hover = true; PaintStat(stat); };
        card.MouseLeave += (_, _) =>
        {
            var point = card.PointToClient(Cursor.Position);
            if (card.ClientRectangle.Contains(point))
                return;
            stat.Hover = false;
            PaintStat(stat);
        };
        table.Controls.Add(card, column, 0);
        return value;
    }

    private Control BuildToolbar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 8), BackColor = UiTheme.AppBack };
        _btnScan = UiTheme.LightButton(L.Get("Main.CheckNow"));
        _btnScan.Name = "fullScan";
        _btnPreview = UiTheme.PrimaryButton(L.Get("Zed8d91c17e"));
        _btnPreview.Name = "preview";
        _tips.SetToolTip(_btnPreview, L.Get("Main.ScanTip"));
        _btnStart = UiTheme.SuccessButton(L.Get("Z8c9f57885d"));
        _btnStart.Name = "start";
        _btnUndo = UiTheme.LightButton(L.Get("Main.UndoLast"));
        _btnUndo.Name = "undo";
        _btnArchive = UiTheme.LightButton(L.Get("Z4da16e490a"));
        _btnArchive.Name = "archive";
        _btnHistory = UiTheme.LightButton(L.Get("Zdf16debae8"));
        _btnHistory.Name = "history";
        _btnSettings = UiTheme.LightButton(L.Get("Z7debf9cb03"));
        _btnSettings.Name = "settings";
        _btnCancel = UiTheme.LightButton(L.Get("Za0e98fb6bb"));
        _btnCancel.Name = "cancelScan";
        _btnCancel.Visible = false;
        _btnPreview.Click += async (_, _) => await PreviewAsync();
        _btnScan.Click += async (_, _) => await FullScanAsync();
        _btnStart.Click += async (_, _) =>
        {
            try
            {
                await StartAsync();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                _ = ex.Message;
            }
        };
        _btnUndo.Click += async (_, _) => await UndoLastAsync();
        _btnArchive.Click += (_, _) => OpenArchive();
        _btnHistory.Click += (_, _) => ShowHistory();
        _btnSettings.Click += (_, _) => EditSettings();
        _btnCancel.Click += (_, _) =>
        {
            if (!_scanning)
            {
                StopMoveUi();
                SetStatus(L.Get("Z7e4561064b"));
            }
            try
            {
                _runCts?.Cancel();
                _scheduler.CancelCurrent();
            }
            catch (ObjectDisposedException)
            {
                _ = string.Empty;
            }
        };
        bar.Controls.AddRange(new Control[] { _btnPreview, _btnStart, _btnUndo, _btnArchive, _btnHistory, _btnSettings, _btnCancel });
        _scanNoticeText = new Label { AutoSize = true, ForeColor = UiTheme.Text, Margin = new Padding(0, 8, 12, 0), Text = L.Count(0, "Main.ScanNoticeOne", "Main.ScanNotice") };
        var notice = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Visible = false, Margin = new Padding(0, 0, 0, 4), BackColor = UiTheme.AppBack };
        notice.Controls.Add(_scanNoticeText);
        notice.Controls.Add(_btnScan);
        _scanNotice = notice;
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, 0, 8), BackColor = UiTheme.AppBack };
        stack.Controls.Add(notice, 0, 0);
        stack.Controls.Add(bar, 0, 1);
        return stack;
    }

    private Control BuildFilter()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 8), BackColor = UiTheme.AppBack };
        _txtSearch = new TextBox { Name = "search", PlaceholderText = L.Get("Z4b37c321a2"), Width = 200 };
        _txtSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape || _txtSearch.TextLength == 0)
                return;
            _txtSearch.Clear();
            e.Handled = true;
            e.SuppressKeyPress = true;
        };
        var searchHost = new RoundedHost { Width = 236, ShowSearchIcon = true };
        searchHost.Place(_txtSearch);
        _cboCategory = new ComboBox { Name = "categoryFilter", DropDownStyle = ComboBoxStyle.DropDownList, Width = 112 };
        _cboStatus = new ComboBox { Name = "statusFilter", DropDownStyle = ComboBoxStyle.DropDownList, Width = 112 };
        _cboCategory.Items.Add(new CategoryFilter(null));
        _cboStatus.Items.Add(new StatusFilter(null));
        foreach (var status in Enum.GetValues<ItemStatus>())
            _cboStatus.Items.Add(new StatusFilter(status));
        _cboCategory.SelectedIndex = 0;
        _cboStatus.SelectedIndex = 0;
        var all = UiTheme.LightButton(L.Get("Z3e44b2a933"));
        all.Name = "selectAll";
        var none = UiTheme.LightButton(L.Get("Z78fe5b036c"));
        none.Name = "selectNone";
        _chkSelectedOnly = new CheckBox { Name = "selectedOnly", Text = L.Get("Z3740bd9f73"), AutoSize = true, Margin = new Padding(0, 8, 8, 0), ForeColor = UiTheme.Text };
        _lblSelected = new LinkLabel { Name = "selectedLink", Text = L.Get("Zb809f25096"), AutoSize = true, Margin = new Padding(8, 10, 0, 0), LinkColor = UiTheme.Primary, ActiveLinkColor = UiTheme.Primary };
        _searchTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            if (_filterMute)
                return;
            ApplyFilter();
        };
        _txtSearch.TextChanged += (_, _) =>
        {
            if (_filterMute)
                return;
            _scheduler.NoteInteraction();
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        _cboCategory.SelectedIndexChanged += (_, _) =>
        {
            if (_filterMute)
                return;
            _scheduler.NoteInteraction();
            ApplyFilter();
        };
        _cboStatus.SelectedIndexChanged += (_, _) =>
        {
            if (_filterMute)
                return;
            _scheduler.NoteInteraction();
            ApplyFilter();
        };
        _chkSelectedOnly.CheckedChanged += (_, _) =>
        {
            if (_filterMute)
                return;
            _scheduler.NoteInteraction();
            if (_chkSelectedOnly.Checked)
                ClearConflictingFilters();
            ApplyFilter();
        };
        _lblSelected.LinkClicked += (_, _) =>
        {
            _scheduler.NoteInteraction();
            if (_chkSelectedOnly.Checked)
                ApplyFilter();
            else
                _chkSelectedOnly.Checked = true;
        };
        all.Click += (_, _) => BatchSelection(items => SelectionPolicy.SelectAllEligible(items));
        none.Click += (_, _) => BatchSelection(items => SelectionPolicy.ClearSelection(items));
        var categoryHost = new RoundedHost { Width = 128 };
        categoryHost.Place(_cboCategory);
        var statusHost = new RoundedHost { Width = 128 };
        statusHost.Place(_cboStatus);
        bar.Controls.AddRange(new Control[] { searchHost, categoryHost, statusHost, _chkSelectedOnly, all, none, _lblSelected });
        return bar;
    }

    private Control BuildGrid()
    {
        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = UiTheme.Card,
            BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoGenerateColumns = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            AllowUserToOrderColumns = false,
            ReadOnly = false,
            EditMode = DataGridViewEditMode.EditOnEnter,
            ShowCellToolTips = true,
            ScrollBars = ScrollBars.Vertical
        };
        _grid.ColumnHeadersDefaultCellStyle.Font = UiTheme.UiBold;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = ColorTranslator.FromHtml("#F8FAFC");
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = UiTheme.Text;
        _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = ColorTranslator.FromHtml("#F8FAFC");
        _grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = UiTheme.Text;
        _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        _grid.ColumnHeadersHeight = 34;
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _grid.GridColor = Color.FromArgb(241, 245, 249);
        _grid.AdvancedCellBorderStyle.Left = DataGridViewAdvancedCellBorderStyle.None;
        _grid.AdvancedCellBorderStyle.Right = DataGridViewAdvancedCellBorderStyle.None;
        _grid.AdvancedCellBorderStyle.Top = DataGridViewAdvancedCellBorderStyle.None;
        _grid.AdvancedCellBorderStyle.Bottom = DataGridViewAdvancedCellBorderStyle.Single;
        _grid.RowHeadersVisible = false;
        _grid.EnableHeadersVisualStyles = false;
        _grid.RowTemplate.Height = 32;
        _grid.DefaultCellStyle.Font = UiTheme.Ui;
        _grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _grid.DefaultCellStyle.SelectionBackColor = UiTheme.Selected;
        _grid.DefaultCellStyle.SelectionForeColor = UiTheme.Text;
        _grid.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
        typeof(DataGridView).InvokeMember("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.SetProperty, null, _grid, new object[] { true });
        _grid.AlternatingRowsDefaultCellStyle.BackColor = ColorTranslator.FromHtml("#F8FAFC");
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "colSelect", DataPropertyName = "IsSelected", HeaderText = L.Get("Z70b208202c"), FillWeight = 6, MinimumWidth = 48 });
        AddTextColumn("colName", "Name", L.Get("Z1be7ae4fc2"), 42, 220);
        AddTextColumn("colCategory", "CategoryName", L.Get("Z435c5259e4"), 8, 64);
        AddTextColumn("colSize", "SizeText", L.Get("Zfd20702c73"), 8, 56);
        AddTextColumn("colTime", "ModifiedText", L.Get("Zaf71bc5cc4"), 12, 96);
        AddTextColumn("colStatus", "StatusText", L.Get("Z62e951a692"), 12, 88);
        AddTextColumn("colRemark", "Remark", L.Get("Z26670dda42"), 20, 140);
        _binding.DataSource = _view;
        _grid.DataSource = _binding;
        _grid.CellBeginEdit += (_, e) =>
        {
            if (_host.IsRunning || _preparing)
            {
                e.Cancel = true;
                return;
            }

            if (_grid.Columns[e.ColumnIndex].Name != "colSelect" || _grid.Rows[e.RowIndex].DataBoundItem is not FileMoveItem item || !SelectionPolicy.CanToggle(item))
                e.Cancel = true;
        };
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellContentClick += GridCellContentClick;
        _grid.CellFormatting += GridCellFormatting;
        _grid.CellPainting += GridCellPainting;
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].DataBoundItem is not FileMoveItem item || item.StatusCode != ItemStatus.PartialComplete)
                return;
            ShowHistory();
        };
        _grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].DataBoundItem is not FileMoveItem item)
                return;
            e.ToolTipText = item.Name + Environment.NewLine + item.Remark + Environment.NewLine + L.Get("Zdc7bc38bae") + item.SourcePath + Environment.NewLine + L.Get("Z6470544c58") + item.TargetPath;
        };
        _grid.DataError += (_, e) => e.ThrowException = false;
        _grid.DataBindingComplete += (_, _) => LockProtectedCheckboxes();
        _emptyText = new Label
        {
            Name = "emptyText",
            Dock = DockStyle.Top,
            Height = 72,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = UiTheme.Text,
            Font = UiTheme.Ui
        };
        _btnClearFilter = UiTheme.LightButton(L.Get("Z4bbc4e5fd9"));
        _btnClearFilter.Name = "clearFilter";
        _btnClearFilter.Anchor = AnchorStyles.None;
        _btnClearFilter.Click += (_, _) =>
        {
            _scheduler.NoteInteraction();
            ResetFilters();
        };
        var emptyButtons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        emptyButtons.Controls.Add(_btnClearFilter);
        _emptyPanel = new Panel { Name = "emptyPanel", Dock = DockStyle.Fill, Visible = false, BackColor = UiTheme.Card };
        _emptyPanel.Controls.Add(emptyButtons);
        _emptyPanel.Controls.Add(_emptyText);
        var menu = new ContextMenuStrip();
        menu.Items.Add(L.Get("Z15010e7ba7"), null, (_, _) => OpenSource());
        menu.Items.Add(L.Get("Za30eb38891"), null, (_, _) => OpenTarget());
        menu.Items.Add(L.Get("Ze0c29eaeb3"), null, (_, _) => CopyPath());
        menu.Items.Add(L.Get("Z10181905a0"), null, (_, _) => AddWhitelist());
        menu.Items.Add(L.Get("Zfaea8c1db9"), null, (_, _) => ShowDetail());
        menu.Items.Add(new ToolStripSeparator());
        var clearList = menu.Items.Add(L.Get("Main.ClearList"), null, (_, _) =>
        {
            if (_host.IsRunning || _scanning || _preparing)
                return;
            ClearPreview();
        });
        clearList.Name = "clearList";
        _grid.ContextMenuStrip = menu;
        var host = new RoundedPanel { Dock = DockStyle.Fill, BackColor = UiTheme.Card, Padding = new Padding(6), CornerRadius = 12 };
        host.Controls.Add(_grid);
        host.Controls.Add(_emptyPanel);
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                _scheduler.NoteInteraction();
                ShowDetail();
            }
        };
        return host;
    }

    private void AddTextColumn(string name, string property, string header, float weight, int min)
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name,
            DataPropertyName = property,
            HeaderText = header,
            ReadOnly = true,
            FillWeight = weight,
            MinimumWidth = min,
            DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.False }
        });
    }

    private Control BuildBottom()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 8, 0, 0) };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _lblStatus = new Label { Name = "status", Text = L.Get("Za4fc791d2f"), AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = UiTheme.UiBold, ForeColor = UiTheme.Text, BackColor = Color.Transparent };
        _lblCurrent = new Label { Name = "current", AutoSize = false, Height = 36, Dock = DockStyle.Top, Visible = false, ForeColor = UiTheme.Muted, BackColor = Color.Transparent };
        _progress = new ScanProgressBar { Name = "progress", Dock = DockStyle.Top, Height = 8, Margin = new Padding(0, 4, 0, 0), Visible = false };
        _lblArchive = new LinkLabel { AutoSize = false, AutoEllipsis = true, Size = new Size(360, 28), TextAlign = ContentAlignment.MiddleLeft, LinkColor = UiTheme.Primary, ActiveLinkColor = UiTheme.Primary, BackColor = Color.Transparent };
        _lblArchive.LinkClicked += (_, _) => OpenArchive();
        _btnLog = UiTheme.LightButton(L.Get("Za8ce402665"));
        _btnLog.Click += (_, _) =>
        {
            _logHost.Visible = !_logHost.Visible;
            _logHost.Height = _logHost.Visible ? 120 : 0;
            _btnLog.Text = _logHost.Visible ? L.Get("Zf5b388df29") : L.Get("Za8ce402665");
        };
        var statusCard = new RoundedPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 4, 8, 4), CornerRadius = 12, Margin = new Padding(0, 8, 0, 0) };
        var statusRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        statusRow.Controls.Add(_lblStatus, 0, 0);
        statusRow.Controls.Add(_lblArchive, 1, 0);
        statusRow.Controls.Add(_btnLog, 2, 0);
        statusCard.Controls.Add(statusRow);
        _logHost = new Panel { Visible = false, Height = 0, Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 0) };
        _txtLog = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = UiTheme.Card, Font = new Font("Consolas", 9f) };
        _logHost.Controls.Add(_txtLog);
        panel.RowCount = 5;
        while (panel.RowStyles.Count < 5)
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(statusCard, 0, 0);
        panel.Controls.Add(_lblCurrent, 0, 1);
        panel.Controls.Add(_progress, 0, 2);
        panel.Controls.Add(_logHost, 0, 3);
        return panel;
    }

    private void LoadAppliedSettings()
    {
        if (!_options.Automation && !AppRuntime.Isolated && !File.Exists(_settings.ConfigFilePath))
            OfferMigration();

        var loaded = _settings.Load();
        _applied = loaded.Setting;
        if (loaded.IsCorrupt)
        {
            _previewValid = false;
            _invalidReason = L.Get("Z344598c919") + loaded.Error;
            Log(_invalidReason);
            if (!_options.Automation)
                MessageBox.Show(this, _invalidReason, L.Get("Z2883b2113d"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        var openStages = _history.ListOpenStages();
        if (openStages.Count > 0)
        {
            Log(L.Format(openStages.Count == 1 ? "Startup.OpenMigrationsOne" : "Startup.OpenMigrations", openStages.Count));
            var sourceRemains = openStages.Any(line =>
                line.Stage is MoveStages.Committed or MoveStages.Partial
                && !string.IsNullOrWhiteSpace(line.Source)
                && (File.Exists(line.Source) || Directory.Exists(line.Source)));
            if (!_options.Automation && sourceRemains)
                MessageBox.Show(this, L.Get("Startup.SourceRemains"), L.Get("Startup.UnfinishedTitle"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        if (!_options.Automation && _applied.StartMinimized)
            WindowState = FormWindowState.Minimized;
        if (_applied.PreviewGraceSeconds > 0)
            _scheduler.PreviewGrace = TimeSpan.FromSeconds(Math.Clamp(_applied.PreviewGraceSeconds, 15, 3600));
        RefreshChrome();
    }

    public async Task PreviewAsync()
    {
        if (_host.IsRunning)
        {
            Log(L.Get("Z94fc5d9621"));
            return;
        }

        if (!_host.TryBegin(CleanTrigger.Manual))
        {
            Log(L.Get("Z94fc5d9621"));
            return;
        }

        ResetFilters();
        _previewValid = false;
        _invalidReason = L.Get("Z4b8a5534ce");
        _manualPreviewActive = false;
        _scheduler.SetActivity(AppActivity.Scanning);
        _runCts = new CancellationTokenSource();
        BeginScanChrome(L.Get("Z4eb8818410"));
        var finalStatus = L.Get("Z978790d9a1");
        PreviewResult? result = null;
        Exception? error = null;
        try
        {
            var setting = _applied.Clone();
            result = await Task.Run(() => _clean.Preview(setting, _sourceRoot, CleanMode.Manual, _runCts.Token, _scanMail)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error = ex;
        }

        RunOnUi(() =>
        {
            try
            {
                if (error is OperationCanceledException)
                {
                    _previewValid = false;
                    _invalidReason = L.Get("Z4d097cd15c");
                    finalStatus = _invalidReason;
                    Log(finalStatus);
                }
                else if (error != null)
                {
                    _previewValid = false;
                    _invalidReason = L.Get("Zb5b3043dff") + error.Message;
                    finalStatus = _invalidReason;
                    Log(finalStatus);
                }
                else if (result == null || !result.Success)
                {
                    var message = result?.Error ?? L.Get("Z978790d9a1");
                    var cancelled = result?.Cancelled == true;
                    _previewValid = false;
                    _invalidReason = cancelled ? L.Get("Z4d097cd15c") : message;
                    finalStatus = cancelled ? _invalidReason : L.Get("Zb5b3043dff") + message;
                    Log(finalStatus);
                    if (!cancelled && !_options.Automation)
                        MessageBox.Show(this, message, L.Get("Z978790d9a1"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                else
                {
                    ResetFilters();
                    ReplaceItems(result.Items);
                    _signature = result.Signature;
                    _previewValid = true;
                    _invalidReason = string.Empty;
                    var pending = result.Items.Count(SelectionPolicy.IsExecutableSelection);
                    var protectedCount = result.Items.Count(x => x.StatusCode == ItemStatus.Protected);
                    var confirmCount = result.Items.Count(x => x.StatusCode == ItemStatus.PendingConfirm);
                    var scanCount = result.Items.Count(x => x.StatusCode == ItemStatus.NeedsFullScan);
                    var previewKey = result.Items.Count == 1 ? "Scan.PreviewDoneOne" : "Scan.PreviewDone";
                    finalStatus = L.Format(previewKey, result.Items.Count, pending, protectedCount, confirmCount, scanCount, _scanWatch.Elapsed.TotalSeconds.ToString("0.0"));
                    Log(finalStatus.Replace(L.Get("Zf64438187a"), " | ", StringComparison.Ordinal));
                }
            }
            finally
            {
                if (_previewValid)
                {
                    _scheduler.NoteInteraction();
                    _scheduler.SetActivity(AppActivity.ViewingPreview);
                    _manualPreviewActive = true;
                }
                else
                {
                    _scheduler.SetActivity(AppActivity.Idle);
                    _manualPreviewActive = false;
                }

                EndScanChrome();
                _runCts?.Dispose();
                _runCts = null;
                _host.End();
                RefreshChrome();
                _lblStatus.Text = finalStatus;
            }
        });
    }

    private void PostScan(ScanProgressInfo info)
    {
        if (IsDisposed)
            return;
        _scanMail.Publish(info);
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed)
            return;
        if (InvokeRequired)
            Invoke(action);
        else
            action();
    }

    private async Task StartAsync()
    {
        if (_host.IsRunning || _preparing)
            return;
        if (!_previewValid)
        {
            MessageBox.Show(this, string.IsNullOrWhiteSpace(_invalidReason) ? L.Get("Zeaf547d443") : _invalidReason, L.Get("Z2a1de7bbcb"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _grid.EndEdit();
        if (!_host.TryBegin(CleanTrigger.Manual))
        {
            Log(L.Get("Z94fc5d9621"));
            return;
        }

        _preparing = true;
        _runCts = new CancellationTokenSource();
        _scheduler.SetActivity(AppActivity.ManualClean);
        ShowPreparing();
#if DFO_TEST_DRIVER
        if (_options.ExerciseUi && !string.IsNullOrWhiteSpace(_options.ExerciseDirectory))
            SaveFormImage(this, Path.Combine(_options.ExerciseDirectory, "preparing.png"));
#endif
        var snapshot = _items.Select(x => x.Clone()).ToList();
        var visible = new HashSet<string>(_view.Select(x => x.Id), StringComparer.Ordinal);
        var token = _runCts.Token;
        try
        {
            await Task.Yield();
            if (token.IsCancellationRequested)
                throw new OperationCanceledException(token);
            var prepared = await Task.Run(() => BuildPrepare(snapshot, visible, _applied.ArchiveRootPath, _sourceRoot, token), token).ConfigureAwait(true);
            if (token.IsCancellationRequested)
                throw new OperationCanceledException(token);
            if (!string.IsNullOrWhiteSpace(prepared.Error))
            {
                SetStatus(prepared.Error);
                Log(prepared.Error);
                Notice(prepared.Error, L.Get("Z373c54c119"));
                return;
            }

            if (!string.IsNullOrWhiteSpace(prepared.Legacy))
            {
                Notice(prepared.Legacy, L.Get("Zf4252a83aa"));
                SetStatus(prepared.Legacy);
                return;
            }

            ApplyBlocked(prepared);
            if (prepared.BlockedIds.Count > 0)
                Notice(L.Get("Z3ad5e153f7") + prepared.BlockedIds.Count + L.Get("Z9c3aa0fea9"), L.Get("Ze86aaefdad"));
            if (prepared.SelectedCount == 0)
            {
                SetStatus(prepared.BlockedIds.Count > 0 ? L.Get("Z2b002e2a2c") : L.Get("Z7edeed2d3e"));
                return;
            }

            var message = L.Get("Z545de16817") + prepared.SelectedCount + L.Get("Z0c98f709f7") + prepared.Folders + L.Get("Z3471069aa4")
                          + Environment.NewLine + L.Get("Z6470544c58") + _applied.ArchiveRootPath
                          + Environment.NewLine + L.Get("Z4ac0e7f221");
            if (prepared.SameVolume != true)
                message += Environment.NewLine + L.Get("Z5e3b677049");
            if (prepared.Hidden > 0)
                message += Environment.NewLine + L.Get("Z2c717878dc") + prepared.Hidden + L.Get("Zbefd15e710");
#if DFO_TEST_DRIVER
            if (_options.ExerciseUi)
                File.AppendAllText(Path.Combine(_options.ExerciseDirectory ?? Path.GetTempPath(), "exercise-log.txt"), message + Environment.NewLine);
#endif
            SetStatus(L.Get("Z0d42701cce"));
            _scheduler.SetActivity(AppActivity.UserPrompt);
            var accepted =
#if DFO_TEST_DRIVER
                _options.ExitDuringClean ||
#endif
                (!_options.DeclineConfirm && Confirm(L.Get("Z8c9f57885d"), message, L.Get("Z8c9f57885d"), L.Get("Z4d0b4688c7"), "confirm-clean.png"));
            _scheduler.SetActivity(AppActivity.ManualClean);
            if (!accepted || token.IsCancellationRequested)
            {
                SetStatus(L.Get("Z60d5af6a24"));
                Log(L.Get("Z60d5af6a24"));
                return;
            }

            _preparing = false;
            BeginMoveUi(prepared.SelectedCount);
            var request = new ExecuteRequest
            {
                Items = prepared.Snapshot,
                Setting = _applied.Clone(),
                SourceRoot = _sourceRoot,
                PreviewSignature = _signature,
                PreviewValid = _previewValid,
                Mode = CleanMode.Manual,
                OnItemFinished = item =>
                {
                    lock (_finishedGate)
                        _finished.Enqueue(item.Clone());
                }
            };
            var result = await Task.Run(() => _clean.Execute(request, _moveMail, token)).ConfigureAwait(true);
            DrainFinished();
            if (!result.Started)
            {
                _pinStatus = false;
                _previewValid = false;
                _invalidReason = result.BlockReason;
                SetStatus(string.IsNullOrWhiteSpace(result.BlockReason) ? L.Get("Z373c54c119") : result.BlockReason);
                Log(_lblStatus.Text);
                MessageBox.Show(this, _lblStatus.Text, L.Get("Z373c54c119"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Merge(result.Items);
            _manualPreviewActive = false;
            Summarize(result.Items, L.Get("Zde47f5b21a"));
            if (!string.IsNullOrWhiteSpace(result.SummaryLogPath))
                Log(L.Get("Ze84cee604e") + result.SummaryLogPath);
#if DFO_TEST_DRIVER
            if (_options.ExerciseUi && !string.IsNullOrWhiteSpace(_options.ExerciseDirectory))
            {
                SelectStatus(null);
                ApplyFilter();
                SaveFormImage(this, Path.Combine(_options.ExerciseDirectory, "clean-done.png"));
                if (result.Items.Any(x => x.StatusCode == ItemStatus.PartialComplete))
                {
                    SelectStatus(ItemStatus.PartialComplete);
                    ApplyFilter();
                    SaveFormImage(this, Path.Combine(_options.ExerciseDirectory, "partial.png"));
                    SelectStatus(null);
                    ApplyFilter();
                }
            }
#endif
        }
        catch (OperationCanceledException)
        {
            SetStatus(L.Get("Z60d5af6a24"));
            Log(L.Get("Z60d5af6a24"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus(L.Get("Ze4aae2e043"));
            Log(L.Get("Z8606560129") + ex.Message);
            MessageBox.Show(this, ex.Message, L.Get("Ze4aae2e043"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _preparing = false;
            StopMoveUi();
            _scheduler.SetActivity(AppActivity.Idle);
            _host.End();
            if (!IsDisposed && IsHandleCreated)
                SetBusy(false);
            _runCts?.Dispose();
            _runCts = null;
            RefreshChrome();
            if (_closeAfterCancel && !IsDisposed)
                Close();
        }
    }

    private PrepareWork BuildPrepare(List<FileMoveItem> snapshot, HashSet<string> visible, string archive, string source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _moveMail.Publish(new MoveProgressInfo { Stage = L.Get("Z61adf4706a"), ItemIndex = 0, ItemCount = snapshot.Count });
        var legacy = LegacyProcessGuard.DescribeOther(_sourceRoot);
        token.ThrowIfCancellationRequested();
        _history.InvalidateIndex();
        var index = _history.EnsureIndex();
        if (index.Unreadable)
            return PrepareWork.Fail(L.Get("Zd9de7e5e15") + index.UnreadableDetail);

        var blocked = new List<string>();
        foreach (var item in snapshot)
        {
            token.ThrowIfCancellationRequested();
            if (!SelectionPolicy.IsExecutableSelection(item))
                continue;
            var hit = index.Find(item.SourcePath);
            if (hit.Unreadable)
                return PrepareWork.Fail(L.Get("Zd9de7e5e15") + hit.Detail);
            if (!hit.IsOpen)
                continue;
            item.IsSelected = false;
            item.StatusCode = ItemStatus.Protected;
            var shown = string.IsNullOrWhiteSpace(hit.Target) ? L.Get("Z10cf5477a8") : hit.Target;
            item.Remark = string.IsNullOrWhiteSpace(hit.Staging)
                ? L.Format("Organize.StillOpenTarget", shown)
                : L.Format("Organize.StillOpenCopy", hit.Staging);
            blocked.Add(item.Id);
        }

        var selected = snapshot.Where(SelectionPolicy.IsExecutableSelection).ToList();
        return new PrepareWork
        {
            Legacy = legacy,
            Snapshot = snapshot,
            BlockedIds = blocked,
            SelectedCount = selected.Count,
            Folders = selected.Count(x => x.Kind == ItemKind.Directory),
            Hidden = selected.Count(x => !visible.Contains(x.Id)),
            SameVolume = new PathValidationService().IsSameVolume(source, archive)
        };
    }

    private void ApplyBlocked(PrepareWork prepared)
    {
        if (prepared.BlockedIds.Count == 0)
            return;
        var map = prepared.Snapshot.ToDictionary(x => x.Id, StringComparer.Ordinal);
        _chromeSuspend++;
        try
        {
            foreach (var id in prepared.BlockedIds)
            {
                var live = _items.FirstOrDefault(x => x.Id == id);
                if (live == null || !map.TryGetValue(id, out var copy))
                    continue;
                live.IsSelected = false;
                live.StatusCode = copy.StatusCode;
                live.Remark = copy.Remark;
            }
        }
        finally
        {
            _chromeSuspend--;
            RefreshChrome();
        }
    }

    private void ShowPreparing()
    {
        _pinStatus = true;
        _progress.Visible = true;
        _progress.Indeterminate = true;
        _progress.Value = 0;
        _btnCancel.Text = L.Get("Common.Cancel");
        ShowWorking(true);
        _btnPreview.Enabled = false;
        _btnScan.Enabled = false;
        _btnStart.Enabled = false;
        _btnSettings.Enabled = false;
        _btnUndo.Enabled = false;
        _btnHistory.Enabled = false;
        SetStatus(L.Get("Z64c54bf68d"));
        SetCurrent(string.Empty);
        _moveMail.Reset();
        _moveEpoch = _moveMail.Epoch;
        _moveTimer ??= new System.Windows.Forms.Timer { Interval = 120 };
        _moveTimer.Tick -= OnMoveClock;
        _moveTimer.Tick += OnMoveClock;
        _moveTimer.Start();
    }

    private async Task<AutoRunResult> RunScheduledCleanAsync(AppSetting saved, CancellationToken cancellationToken)
    {
        if (!saved.EnableAutoClean)
            return AutoRunResult.Skip(L.Get("Z14ba4e460e"));
        if (_scheduler.IsPaused)
            return AutoRunResult.Skip(string.IsNullOrWhiteSpace(_scheduler.Status) ? L.Get("Zda8084248c") : _scheduler.Status);
        var legacy = LegacyProcessGuard.DescribeOther(_sourceRoot);
        if (legacy != null)
            return AutoRunResult.Fail(legacy);
        if (_host.IsRunning)
            return AutoRunResult.Busy(L.Get("Z51c9571305"));

        var outcome = AutoRunResult.Fail(L.Get("Zc9614c4937"));
        await UiAsync(async () =>
        {
            if (!_host.TryBegin(CleanTrigger.Auto))
            {
                outcome = AutoRunResult.Busy(L.Get("Auto.Busy"));
                Log(L.Get("Auto.NotRunBusy"));
                return;
            }

            _manualPreviewActive = false;
            _previewValid = false;
            _invalidReason = L.Get("Auto.PreviewInvalidated");

            _scheduler.SetActivity(AppActivity.AutoClean);
            SetBusy(true);
            ShowPreparing();
            BeginMoveUi(0);
            try
            {
                if (!saved.EnableAutoClean || _scheduler.IsPaused)
                {
                    outcome = AutoRunResult.Skip(!saved.EnableAutoClean ? L.Get("Z14ba4e460e") : _scheduler.Status);
                    return;
                }

                var preview = await Task.Run(() => _clean.Preview(saved, _sourceRoot, CleanMode.Auto, cancellationToken, _scanMail)).ConfigureAwait(true);
                if (!preview.Success)
                    throw new InvalidOperationException(preview.Error);

                var request = new ExecuteRequest
                {
                    Items = preview.Items,
                    Setting = saved.Clone(),
                    SourceRoot = _sourceRoot,
                    PreviewSignature = preview.Signature,
                    PreviewValid = true,
                    Mode = CleanMode.Auto,
                    OnItemFinished = item =>
                    {
                        lock (_finishedGate)
                            _finished.Enqueue(item.Clone());
                    }
                };
                BeginMoveUi(request.Items.Count(SelectionPolicy.IsExecutableSelection));
                var result = await Task.Run(() => _clean.Execute(request, _moveMail, cancellationToken)).ConfigureAwait(true);
                DrainFinished();
                foreach (var item in result.Items)
                    item.IsSelected = false;
                ReplaceItems(result.Items);
                _previewValid = false;
                outcome = ClassifyAuto(result);
                Log(outcome.Detail);
                Summarize(result.Items, outcome.Kind == AutoRunKind.Success ? L.Get("Zbc53a5ec84") : outcome.Detail);
            }
            catch (OperationCanceledException)
            {
                outcome = AutoRunResult.Cancel(L.Get("Z8f36091aa4"));
            }
            finally
            {
                StopMoveUi();
                _scheduler.SetActivity(AppActivity.Idle);
                _host.End();
                SetBusy(false);
                RefreshChrome();
            }
        });
        return outcome;
    }

    private static AutoRunResult ClassifyAuto(ExecuteResult result)
    {
        if (!result.Started)
            return AutoRunResult.Skip(string.IsNullOrWhiteSpace(result.BlockReason) ? L.Get("Z373c54c119") : result.BlockReason);
        var success = result.Items.Count(x => x.StatusCode == ItemStatus.Success);
        var failed = result.Items.Count(x => x.StatusCode == ItemStatus.Failed);
        var partial = result.Items.Count(x => x.StatusCode == ItemStatus.PartialComplete);
        var cancelled = result.Items.Count(x => x.StatusCode == ItemStatus.Cancelled);
        var detail = L.Format("Auto.Counts", success, failed, partial, cancelled);
        if (partial > 0 || (failed > 0 && success > 0))
            return AutoRunResult.Part(detail);
        if (cancelled > 0 && success > 0)
            return AutoRunResult.Cancel(L.Get("Z58d188b54b") + detail);
        if (cancelled > 0 && failed == 0)
            return AutoRunResult.Cancel(detail);
        if (failed > 0)
            return AutoRunResult.Fail(detail);
        if (success > 0)
            return AutoRunResult.Ok(detail);
        return AutoRunResult.None(detail);
    }

    private void EditSettings()
    {
        if (_host.IsRunning)
            return;
        _scheduler.SetActivity(AppActivity.EditingSettings);
        try
        {
            using var dialog = new FrmSettings(_applied, _settings, _autoStart, _sourceRoot);
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SavedSetting != null)
            {
                _applied = dialog.SavedSetting;
                InvalidatePreview(L.Get("Z8ead3e1be1"));
                if (!_options.Automation)
                    _scheduler.ApplySavedSettings();
                Log(L.Get("Zcb84a961b0"));
                _lblStatus.Text = L.Get("Zcb84a961b0");
            }
        }
        finally
        {
            _scheduler.SetActivity(_previewValid ? AppActivity.ViewingPreview : AppActivity.Idle);
            _manualPreviewActive = _previewValid;
            RefreshChrome();
        }
    }

    private async Task UndoLastAsync()
    {
        if (_host.IsRunning)
            return;
        var latest = _history.List().FirstOrDefault();
        if (latest == null)
        {
            Notice(L.Get("Z1e5ef42c40"), L.Get("Z87c12845b0"));
            return;
        }

        var when = latest.Time.ToString("yyyy-MM-dd HH:mm");
        if (!latest.CanUndo)
        {
            Notice(L.Format("Undo.BlockedRun", when, latest.UndoBlockReason), L.Get("Z87c12845b0"));
            return;
        }

        var count = _history.CountUndoCandidates(latest.FilePath);
        if (!Confirm(L.Get("Main.UndoLast"), L.Format(count == 1 ? "Undo.ConfirmRunOne" : "Undo.ConfirmRun", when, count), L.Get("Z9fcefd8dc8"), L.Get("Z4d0b4688c7"), "confirm-undo.png"))
            return;

        if (!_host.TryBegin(CleanTrigger.Manual))
        {
            Notice(L.Get("Zb921e3730b"), L.Get("Z87c12845b0"));
            return;
        }

        _scheduler.SetActivity(AppActivity.RecoveryOrUndo);
        _runCts = new CancellationTokenSource();
        ShowWorking(false);
        RefreshChrome();
        UndoResult result;
        try
        {
            result = await UiUndo.RunAsync(this, _history, latest.FilePath, item =>
                Confirm(L.Get("Z8e91bc17a7"), L.Format("Undo.ChangedBody", item.Name), L.Get("Z0cae898be1"), L.Get("Z31a98593f1"), "confirm-undo-changed.png"), _runCts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            result = new UndoResult { Message = ex.Message };
        }
        finally
        {
            ShowWorking(false);
            _runCts.Dispose();
            _runCts = null;
            _host.End();
            _scheduler.SetActivity(_previewValid ? AppActivity.ViewingPreview : AppActivity.Idle);
            RefreshChrome();
        }

        if (_closeAfterCancel && !IsDisposed)
        {
            Close();
            return;
        }

        if (IsDisposed)
            return;
        Log(result.Message);
        Notice(result.Message, L.Get("Z74cf502d6b"));
    }

    private void Notice(string message, string title)
    {
#if DFO_TEST_DRIVER
        if (_options.ExerciseUi)
        {
            var directory = _options.ExerciseDirectory ?? Path.GetTempPath();
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "exercise-log.txt"), title + "=" + message + Environment.NewLine);
            return;
        }
#endif

        MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ShowHistory()
    {
        var previous = _scheduler.Activity;
        _scheduler.SetActivity(AppActivity.UserPrompt);
        try
        {
            using var dialog = new FrmHistory(_history, _host, _scheduler, _applied.WhiteListNames, stillOpen =>
            {
                if (stillOpen)
                    _scheduler.SetActivity(AppActivity.UserPrompt);
                else if (_scheduler.Activity is AppActivity.RecoveryOrUndo or AppActivity.UserPrompt)
                    _scheduler.SetActivity(previous == AppActivity.UserPrompt ? AppActivity.Idle : previous);
                if (!IsDisposed)
                    RefreshChrome();
            });
            dialog.ShowDialog(this);
        }
        finally
        {
            if (_scheduler.Activity is AppActivity.UserPrompt or AppActivity.RecoveryOrUndo)
                _scheduler.SetActivity(previous == AppActivity.UserPrompt ? AppActivity.Idle : previous);
            if (!IsDisposed)
                RefreshChrome();
        }
    }

    private async Task FullScanAsync()
    {
        if (_host.IsRunning)
            return;
        var targets = _items.Where(x => x.StatusCode == ItemStatus.NeedsFullScan).ToList();
        if (targets.Count == 0)
        {
            _lblStatus.Text = L.Get("Zb280d4bdb7");
            return;
        }

        if (!_host.TryBegin(CleanTrigger.Manual))
            return;
        _scheduler.SetActivity(AppActivity.Scanning);
        _runCts = new CancellationTokenSource();
        var scanToken = _runCts.Token;
        BeginScanChrome(L.Get("Z2323778aae"));
        var finalStatus = L.Get("Zf747f6bd94");
        var reporter = new ScanReporter(_scanMail);
        Exception? error = null;
        try
        {
            foreach (var item in targets)
            {
                scanToken.ThrowIfCancellationRequested();
                ProtectionDecision? decision = null;
                await Task.Run(() => decision = _clean.EvaluateFullScan(item, _applied, scanToken, null, reporter)).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    if (decision != null)
                        _clean.ApplyFullScanDecision(item, decision);
                    Log(item.Name + L.Get("Z570462fe35") + item.StatusText + " " + item.Remark);
                    ApplyFilter();
                });
            }

            finalStatus = L.Format("Scan.FullDone", _scanWatch.Elapsed.TotalSeconds.ToString("0.0"));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error = ex;
        }

        RunOnUi(() =>
        {
            if (error is OperationCanceledException)
            {
                finalStatus = L.Get("Z0248515213");
                Log(finalStatus);
            }
            else if (error != null)
            {
                finalStatus = L.Get("Zb5b3043dff") + error.Message;
                Log(finalStatus);
            }

            EndScanChrome();
            _runCts?.Dispose();
            _runCts = null;
            _host.End();
            _scheduler.SetActivity(_previewValid ? AppActivity.ViewingPreview : AppActivity.Idle);
            RefreshChrome();
            _lblStatus.Text = finalStatus;
        });
    }

    private bool Confirm(string title, string message, string accept, string cancel, string? screenshotName)
    {
        using var dialog = new FrmConfirm(title, message, accept, cancel);
#if DFO_TEST_DRIVER
        if (_options.ExerciseUi && !string.IsNullOrWhiteSpace(screenshotName) && !string.IsNullOrWhiteSpace(_options.ExerciseDirectory))
        {
            var image = Path.Combine(_options.ExerciseDirectory, screenshotName);
            dialog.Shown += (_, _) =>
            {
                SaveFormImage(dialog, image);
                dialog.DialogResult = DialogResult.OK;
                dialog.Close();
            };
        }
#else
        _ = screenshotName;
#endif

        var previous = _scheduler.Activity;
        _scheduler.SetActivity(AppActivity.UserPrompt);
        try
        {
            return dialog.ShowDialog(this) == DialogResult.OK;
        }
        finally
        {
            _scheduler.SetActivity(previous == AppActivity.UserPrompt ? AppActivity.Idle : previous);
        }
    }

    private void OpenArchive()
    {
        var path = _applied.ArchiveRootPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            MessageBox.Show(this, L.Get("Zde3ff19271"), L.Get("Zab3656a956"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void GridCellContentClick(object? sender, DataGridViewCellEventArgs e)
    {
        _scheduler.NoteInteraction();
        if (_host.IsRunning || _preparing)
            return;
        if (e.RowIndex < 0 || _grid.Columns[e.ColumnIndex].Name != "colSelect")
            return;
        if (_grid.Rows[e.RowIndex].DataBoundItem is not FileMoveItem item)
            return;
        if (!SelectionPolicy.CanToggle(item))
        {
            item.IsSelected = false;
            return;
        }

        if (item.StatusCode == ItemStatus.PendingConfirm && item.IsSelected && !item.UserConfirmed)
        {
            var answer = MessageBox.Show(this, L.Get("Z0110f1ec43") + Environment.NewLine + item.Remark, L.Get("Z9deb52e20d"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
            {
                item.IsSelected = false;
                return;
            }

            item.UserConfirmed = true;
        }

        RefreshChrome();
    }

    private void GridCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.CellStyle == null || _grid.Rows[e.RowIndex].DataBoundItem is not FileMoveItem item)
            return;
        var column = _grid.Columns[e.ColumnIndex].Name;
        if (column == "colStatus")
        {
            e.CellStyle.ForeColor = item.StatusCode switch
            {
                ItemStatus.Protected => UiTheme.Protect,
                ItemStatus.PendingConfirm => UiTheme.Warning,
                ItemStatus.PendingMove => UiTheme.Primary,
                ItemStatus.NeedsFullScan => UiTheme.Scan,
                ItemStatus.Skipped => UiTheme.Muted,
                ItemStatus.Success => UiTheme.Success,
                ItemStatus.Failed => UiTheme.Danger,
                ItemStatus.PartialComplete => UiTheme.Partial,
                _ => UiTheme.Text
            };
        }
        else if (column == "colRemark" && item.StatusCode is ItemStatus.Failed or ItemStatus.PartialComplete)
            e.CellStyle.ForeColor = item.StatusCode == ItemStatus.Failed ? UiTheme.Danger : UiTheme.Partial;
        else
            e.CellStyle.ForeColor = UiTheme.Text;
        if (_grid.Columns[e.ColumnIndex].Name == "colSelect")
        {
            var canToggle = SelectionPolicy.CanToggle(item);
            _grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ReadOnly = !canToggle;
            if (!canToggle)
                e.CellStyle.BackColor = ColorTranslator.FromHtml("#E5E7EB");
        }
    }

    private void LockProtectedCheckboxes()
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.DataBoundItem is FileMoveItem item && row.Cells["colSelect"] is DataGridViewCell cell)
                cell.ReadOnly = !SelectionPolicy.CanToggle(item);
        }
    }

    private void ApplyFilter()
    {
        var text = _txtSearch.Text.Trim();
        var category = _cboCategory.SelectedItem as CategoryFilter;
        var status = _cboStatus.SelectedItem as StatusFilter;
        var selectedOnly = _chkSelectedOnly.Checked;
        var filtered = _items.Where(item =>
            (!selectedOnly || item.IsSelected)
            && (text.Length == 0 || item.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || item.Remark.Contains(text, StringComparison.OrdinalIgnoreCase))
            && (category == null || category.Key == null || item.CategoryKey == category.Key)
            && (status == null || status.Status == null || item.StatusCode == status.Status)).ToList();
        _view.RaiseListChangedEvents = false;
        _view.Clear();
        foreach (var item in filtered)
            _view.Add(item);
        _view.RaiseListChangedEvents = true;
        _view.ResetBindings();
        ShowEmptyState(status, category, text, selectedOnly);
        PaintStats(status, selectedOnly);
        RefreshChrome();
    }

    private void ShowEmptyState(StatusFilter? status, CategoryFilter? category, string text, bool selectedOnly)
    {
        if (_view.Count > 0 || _emptyPanel == null)
        {
            if (_emptyPanel != null)
            {
                _emptyPanel.Visible = false;
                _grid.BringToFront();
            }
            return;
        }

        string message;
        if (_items.Count == 0)
            message = L.Get("Z5aa6560489");
        else if (selectedOnly)
            message = L.Get("Z009a0a0102");
        else if (status?.Status != null)
            message = L.Format("Filter.NoneOfStatus", status.ToString());
        else if (text.Length > 0 || category?.Key != null)
            message = L.Get("Zf34a88cd2b");
        else
            message = L.Get("Zf34a88cd2b");
        _emptyText.Text = message;
        _emptyPanel.Visible = true;
        _emptyPanel.BringToFront();
    }

    private void ResetFilters()
    {
        _filterMute = true;
        _txtSearch.Text = string.Empty;
        if (_cboCategory.Items.Count > 0)
            _cboCategory.SelectedIndex = 0;
        if (_cboStatus.Items.Count > 0)
            _cboStatus.SelectedIndex = 0;
        _chkSelectedOnly.Checked = false;
        _filterMute = false;
        ApplyFilter();
    }

    private void ClearConflictingFilters()
    {
        _filterMute = true;
        _txtSearch.Text = string.Empty;
        if (_cboCategory.Items.Count > 0)
            _cboCategory.SelectedIndex = 0;
        if (_cboStatus.Items.Count > 0)
            _cboStatus.SelectedIndex = 0;
        _filterMute = false;
    }

    private void ApplyStatFilter(ItemStatus? status)
    {
        if (_scanning)
            return;
        _scheduler.NoteInteraction();
        _filterMute = true;
        _chkSelectedOnly.Checked = false;
        _txtSearch.Text = string.Empty;
        if (_cboCategory.Items.Count > 0)
            _cboCategory.SelectedIndex = 0;
        SelectStatus(status);
        _filterMute = false;
        ApplyFilter();
    }

    private void SelectStatus(ItemStatus? status)
    {
        foreach (var item in _cboStatus.Items)
        {
            if (item is StatusFilter filter && filter.Status == status)
            {
                _cboStatus.SelectedItem = filter;
                return;
            }
        }
    }

    private void ReplaceItems(List<FileMoveItem> items)
    {
        foreach (var old in _items)
            old.PropertyChanged -= ItemChanged;
        _items.Clear();
        _items.AddRange(items);
        foreach (var item in _items)
            item.PropertyChanged += ItemChanged;
        var selectedCategory = (_cboCategory.SelectedItem as CategoryFilter)?.Key;
        _cboCategory.Items.Clear();
        _cboCategory.Items.Add(new CategoryFilter(null));
        foreach (var key in _items.Select(x => x.CategoryKey).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x, StringComparer.Ordinal))
            _cboCategory.Items.Add(new CategoryFilter(key));
        CategoryFilter? match = null;
        foreach (var item in _cboCategory.Items)
        {
            if (item is CategoryFilter filter && filter.Key == selectedCategory)
                match = filter;
        }
        _cboCategory.SelectedItem = match ?? _cboCategory.Items[0];
        ApplyFilter();
    }

    private void Merge(IReadOnlyList<FileMoveItem> results)
    {
        var map = new Dictionary<string, FileMoveItem>(_items.Count, StringComparer.Ordinal);
        foreach (var item in _items)
            map[item.Id] = item;
        var first = _grid.FirstDisplayedScrollingRowIndex;
        var current = (_grid.CurrentRow?.DataBoundItem as FileMoveItem)?.Id;
        _chromeSuspend++;
        _grid.SuspendLayout();
        try
        {
            foreach (var result in results)
            {
                if (!map.TryGetValue(result.Id, out var existing))
                    continue;
                existing.StatusCode = result.StatusCode;
                existing.Remark = result.Remark;
                existing.ErrorMessage = result.ErrorMessage;
                existing.TargetPath = result.TargetPath;
                existing.PlannedTargetPath = result.PlannedTargetPath;
                existing.IsSelected = result.IsSelected;
                existing.UserConfirmed = result.UserConfirmed;
                existing.MoveMethod = result.MoveMethod;
                existing.Stage = result.Stage;
                existing.ContentHash = result.ContentHash;
                existing.SourceDeleted = result.SourceDeleted;
                existing.SourceIntact = result.SourceIntact;
                existing.Disposition = result.Disposition;
                existing.SizeBytes = result.SizeBytes;
                existing.FileCount = result.FileCount;
            }
        }
        finally
        {
            _chromeSuspend--;
            _grid.ResumeLayout();
        }

        ApplyFilter();
        if (first >= 0 && first < _grid.RowCount)
            _grid.FirstDisplayedScrollingRowIndex = first;
        if (!string.IsNullOrWhiteSpace(current))
        {
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.DataBoundItem is FileMoveItem item && item.Id == current)
                {
                    _grid.CurrentCell = row.Cells[Math.Min(1, row.Cells.Count - 1)];
                    break;
                }
            }
        }
    }

    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => ItemChanged(sender, e));
            return;
        }

        if (_chromeSuspend > 0)
            return;
        if (e.PropertyName is nameof(FileMoveItem.IsSelected) or nameof(FileMoveItem.StatusCode))
            RefreshChrome();
    }

    private void BatchSelection(Action<IEnumerable<FileMoveItem>> action)
    {
        if (_host.IsRunning || _preparing)
            return;
        _scheduler.NoteInteraction();
        _chromeSuspend++;
        try
        {
            action(VisibleItems());
        }
        finally
        {
            _chromeSuspend--;
            RefreshChrome();
            _grid.Invalidate();
        }
    }

    private List<FileMoveItem> VisibleItems() => _view.ToList();

    private void InvalidatePreview(string reason)
    {
        _previewValid = false;
        _invalidReason = reason;
        _pinStatus = false;
        Log(reason);
    }

    private void RefreshChrome()
    {
        _visibleIds.Clear();
        foreach (var shown in _view)
            _visibleIds.Add(shown.Id);
        var total = 0;
        var pending = 0;
        var protect = 0;
        var confirm = 0;
        var scan = 0;
        var success = 0;
        var partial = 0;
        var failed = 0;
        var executable = 0;
        var hidden = 0;
        foreach (var item in _items)
        {
            total++;
            switch (item.StatusCode)
            {
                case ItemStatus.PendingMove:
                    pending++;
                    break;
                case ItemStatus.Protected:
                    protect++;
                    break;
                case ItemStatus.PendingConfirm:
                    confirm++;
                    break;
                case ItemStatus.NeedsFullScan:
                    scan++;
                    break;
                case ItemStatus.Success:
                    success++;
                    break;
                case ItemStatus.PartialComplete:
                    partial++;
                    break;
                case ItemStatus.Failed:
                    failed++;
                    break;
            }

            if (!SelectionPolicy.IsExecutableSelection(item))
                continue;
            executable++;
            if (!_visibleIds.Contains(item.Id))
                hidden++;
        }

        SetLabel(_lblTotal, total.ToString());
        SetLabel(_lblPending, pending.ToString());
        SetLabel(_lblProtected, protect.ToString());
        SetLabel(_lblConfirm, confirm.ToString());
        SetLabel(_lblScan, scan.ToString());
        SetLabel(_lblSuccess, success.ToString());
        SetLabel(_lblPartial, partial.ToString());
        SetLabel(_lblFailed, failed.ToString());
        var selectedText = SelectedSummary(executable, hidden);
        if (_lblSelected.Text != selectedText)
        {
            _lblSelected.Text = selectedText;
            _lblSelected.Parent?.PerformLayout();
        }
        var startText = executable > 0 ? L.Format("Main.OrganizeCount", executable) : L.Get("Z8c9f57885d");
        if (_btnStart.Text != startText)
            _btnStart.Text = startText;
        var canStart = !_host.IsRunning && !_preparing && _previewValid && executable > 0;
        if (_btnStart.Enabled != canStart)
            _btnStart.Enabled = canStart;
        if (_btnStart is RoundedButton startButton)
            startButton.Tone = canStart ? ButtonTone.Success : ButtonTone.Neutral;
        _btnPreview.Enabled = !_host.IsRunning;
        var needsScan = _items.Count(x => x.StatusCode == ItemStatus.NeedsFullScan);
        var showScan = needsScan > 0 && !_host.IsRunning && !_scanning && !_preparing;
        _scanNotice.Visible = showScan;
        _scanNoticeText.Text = L.Count(needsScan, "Main.ScanNoticeOne", "Main.ScanNotice");
        _btnScan.Enabled = showScan;
        _btnSettings.Enabled = !_host.IsRunning;
        _btnUndo.Enabled = !_host.IsRunning;
        _btnHistory.Enabled = !_host.IsRunning;
        _lblArchive.Text = L.Get("Z2c7ed20246") + (string.IsNullOrWhiteSpace(_applied.ArchiveRootPath) ? L.Get("Z55a04b58cd") : _applied.ArchiveRootPath);
        if (!_host.IsRunning)
        {
            string reason;
            if (!_applied.EnableAutoClean)
                reason = L.Get("Z14ba4e460e");
            else if (_scheduler.IsPaused)
                reason = string.IsNullOrWhiteSpace(_scheduler.Status) ? L.Get("Zda8084248c") : _scheduler.Status;
            else if (_scheduler.Activity is AppActivity.ViewingPreview or AppActivity.UserPrompt)
                reason = _scheduler.HoldText();
            else
                reason = _scheduler.Status;
            _lblAuto.Text = reason;
        }
        UpdateTray();
        if (!_pinStatus && !_previewValid && _items.Count > 0 && !_host.IsRunning && !_preparing && !_scanning)
            SetStatus(string.IsNullOrWhiteSpace(_invalidReason) ? L.Get("Z6247055458") : _invalidReason);
    }

    private static string SelectedSummary(int executable, int hidden)
    {
        if (hidden <= 0)
            return L.Format(executable == 1 ? "Main.SelectedOne" : "Main.Selected", executable);
        var key = (executable == 1, hidden == 1) switch
        {
            (true, true) => "Main.SelectedHiddenOneOne",
            (true, false) => "Main.SelectedHiddenOne",
            (false, true) => "Main.SelectedHiddenManyOne",
            _ => "Main.SelectedHidden"
        };
        return L.Format(key, executable, hidden);
    }

    private static void SetLabel(Label label, string text)
    {
        if (label.Text != text)
            label.Text = text;
    }

    private void SetStatus(string text)
    {
        if (IsDisposed || !IsHandleCreated)
            return;
        try
        {
            _pinStatus = true;
            if (_lblStatus.Text != text)
                _lblStatus.Text = text;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _ = ex.Message;
        }
    }

    private void SetCurrent(string text)
    {
        if (_lblCurrent.Text != text)
            _lblCurrent.Text = text;
        var show = !string.IsNullOrWhiteSpace(text);
        if (_lblCurrent.Visible != show)
            _lblCurrent.Visible = show;
    }

    private void ShowWorking(bool working)
    {
        _btnPreview.Visible = !working;
        _btnStart.Visible = !working;
        _btnUndo.Visible = !working;
        _btnArchive.Visible = !working;
        _btnHistory.Visible = !working;
        _btnSettings.Visible = !working;
        _btnCancel.Visible = working;
        if (working && _scanNotice != null)
            _scanNotice.Visible = false;
    }

    private void SetBusy(bool busy)
    {
        _progress.Visible = busy;
        if (!busy)
            SetCurrent(string.Empty);
        _btnCancel.Text = L.Get("Common.Cancel");
        ShowWorking(busy);
        _btnPreview.Enabled = !busy;
        _btnScan.Enabled = !busy && _items.Any(x => x.StatusCode == ItemStatus.NeedsFullScan);
        _btnStart.Enabled = !busy && _previewValid;
        _btnSettings.Enabled = !busy;
        _btnUndo.Enabled = !busy;
        _btnHistory.Enabled = !busy;
    }

    private void BeginMoveUi(int planned)
    {
        _plannedCount = planned;
        _finishedCount = 0;
        _speedBytes = 0;
        _speedTick = Environment.TickCount64;
        _smoothSpeed = 0;
        lock (_finishedGate)
            _finished.Clear();
        _moveMail.Reset();
        _moveEpoch = _moveMail.Epoch;
        _moveTimer ??= new System.Windows.Forms.Timer { Interval = 120 };
        _moveTimer.Tick -= OnMoveClock;
        _moveTimer.Tick += OnMoveClock;
        _moveTimer.Start();
        _progress.Visible = true;
        _progress.Indeterminate = true;
        _btnCancel.Visible = true;
        _btnCancel.Text = L.Get("Z4d0b4688c7");
    }

    private void StopMoveUi()
    {
        _moveTimer?.Stop();
        _moveEpoch = -1;
    }

    private void OnMoveClock(object? sender, EventArgs e)
    {
        if (_moveEpoch < 0)
            return;
        DrainFinished();
        var shown = 0;
        while (shown < 4 && _moveMail.TryTake(_moveEpoch, out var info) && info != null)
        {
            ApplyMove(info);
            shown++;
        }
    }

    private void DrainFinished()
    {
        var batch = new List<FileMoveItem>();
        lock (_finishedGate)
        {
            while (_finished.Count > 0)
                batch.Add(_finished.Dequeue());
        }

        if (batch.Count == 0)
            return;
        _finishedCount += batch.Count;
        Merge(batch);
    }

    private void ApplyMove(MoveProgressInfo info)
    {
        var stageCode = info.StageCode;
        var stage = L.Stage(stageCode);
        var copying = stageCode == MoveStage.Copying;
        var bytesKnown = copying && info.BytesTotal > 0;
        _progress.Visible = true;
        if (!bytesKnown)
        {
            if (!_progress.Indeterminate)
                _progress.Indeterminate = true;
        }
        else
        {
            var total = info.BytesTotal;
            var done = Math.Min(Math.Max(info.BytesDone, 0), total);
            if (_progress.Indeterminate)
                _progress.Indeterminate = false;
            if (total > int.MaxValue)
            {
                if (_progress.Maximum != 1000)
                    _progress.Maximum = 1000;
                var value = (int)Math.Min(1000, done * 1000 / total);
                if (_progress.Value != value)
                    _progress.Value = value;
            }
            else
            {
                var maximum = Math.Max((int)total, 1);
                var value = (int)done;
                if (_progress.Maximum != maximum)
                    _progress.Maximum = maximum;
                if (_progress.Value != value)
                    _progress.Value = value;
            }

            var now = Environment.TickCount64;
            var elapsed = now - _speedTick;
            if (elapsed >= 400 && done >= _speedBytes)
            {
                var instant = (done - _speedBytes) * 1000d / elapsed;
                _smoothSpeed = _smoothSpeed <= 0 ? instant : _smoothSpeed * 0.6 + instant * 0.4;
                _speedBytes = done;
                _speedTick = now;
            }
        }

        var planned = Math.Max(info.ItemCount, _plannedCount);
        var doneItems = Math.Max(0, info.ItemIndex);
        if (stageCode is MoveStage.Done or MoveStage.SavingRecord)
            doneItems = planned;
        SetStatus(stage + L.Get("Z53677aa52e") + doneItems + "/" + Math.Max(planned, 1));
        var speed = bytesKnown && _smoothSpeed > 1 ? L.Get("Zf64438187a") + ByteSize.Format((long)_smoothSpeed) + L.Get("Za3ab7f188d") : string.Empty;
        var bytes = bytesKnown ? ByteSize.Format(info.BytesDone) + "/" + ByteSize.Format(info.BytesTotal) : L.Get("Z67dae160c2");
        var current = string.IsNullOrWhiteSpace(info.ItemName) ? stage : info.ItemName;
        var file = string.IsNullOrWhiteSpace(info.CurrentFile) ? string.Empty : Path.GetFileName(info.CurrentFile);
        SetCurrent(L.Get("Z23ef9f06ba") + current + (planned > 0 ? L.Get("Z5170672444") + (Math.Min(info.ItemIndex + 1, Math.Max(planned, 1))) + "/" + Math.Max(planned, 1) + L.Get("Zfa354ca634") : string.Empty)
            + L.Get("Zf64438187a") + bytes + speed);
        if (!string.IsNullOrWhiteSpace(file))
            SetCurrent(_lblCurrent.Text + L.Get("Zf64438187a") + file);
#if DFO_TEST_DRIVER
        if (_options.ExitDuringClean && !_closeAfterCancel && stageCode == MoveStage.Copying)
        {
            _exitRequested = true;
            BeginInvoke(new Action(Close));
        }
#endif

#if DFO_TEST_DRIVER
        if (_options.ExerciseUi && !_savedProgressShot && !string.IsNullOrWhiteSpace(_options.ExerciseDirectory) && stageCode is not MoveStage.Rechecking and not MoveStage.Preparing)
        {
            _savedProgressShot = true;
            SaveFormImage(this, Path.Combine(_options.ExerciseDirectory, stageCode == MoveStage.Copying ? "cross-volume.png" : "progress.png"));
        }
#endif
    }

    private void Summarize(IReadOnlyList<FileMoveItem> items, string title)
    {
        var success = items.Count(x => x.StatusCode == ItemStatus.Success);
        var failed = items.Count(x => x.StatusCode == ItemStatus.Failed);
        var skipped = items.Count(x => x.StatusCode == ItemStatus.Skipped);
        var cancelled = items.Count(x => x.StatusCode == ItemStatus.Cancelled);
        var partial = items.Count(x => x.StatusCode == ItemStatus.PartialComplete);
        SetStatus(title + L.Get("Z4b46c91c9e") + success + L.Get("Z47cf01ad91") + failed + L.Get("Z36564e70b0") + skipped + L.Get("Zfea6a6eadc") + cancelled + L.Get("Z67c021fe9a") + partial);
        Log(title + L.Get("Z79baf08acc") + success + L.Get("Z08367243a8") + failed + L.Get("Z69ce397b52") + skipped + L.Get("Z5ab96041f7") + cancelled + L.Get("Zae3939ef5c") + partial);
        if (failed > 0)
        {
            SelectStatus(ItemStatus.Failed);
            ApplyFilter();
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_exitRequested && _applied.CloseToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray(showHint: true);
            return;
        }

        if (!_host.IsRunning)
        {
            SaveWindowBounds();
            _idleTimer?.Stop();
            _idleTimer?.Dispose();
            _moveTimer?.Stop();
            _moveTimer?.Dispose();
            _searchTimer?.Stop();
            _searchTimer?.Dispose();
            _moveTimer?.Stop();
            _moveTimer?.Dispose();
            _searchTimer?.Stop();
            _searchTimer?.Dispose();
            _tips.Dispose();
            _scheduler.Dispose();
            DisposeTray();
            return;
        }

        e.Cancel = true;
        if (_closeAfterCancel)
            return;
        var answer = _options.Automation
            ? DialogResult.Yes
            : MessageBox.Show(this, L.Get("Z701dccbdbb"), L.Get("Z4ebef2a94c"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes)
            return;
        _closeAfterCancel = true;
        _runCts?.Cancel();
        _lblStatus.Text = L.Get("Ze6f9c7a3c9");
    }

    private void Log(string message)
    {
        var line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message;
        _logLines.Add(line);
        while (_logLines.Count > 400)
            _logLines.RemoveAt(0);
        if (_txtLog == null || _logHost == null || !_logHost.Visible)
            return;
        _txtLog.Text = string.Join(Environment.NewLine, _logLines);
        _txtLog.SelectionStart = _txtLog.TextLength;
        _txtLog.ScrollToCaret();
    }

    private FileMoveItem? CurrentItem() => _grid.CurrentRow?.DataBoundItem as FileMoveItem;

    private void OpenSource()
    {
        var item = CurrentItem();
        if (item == null)
            return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + item.SourcePath + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        {
            MessageBox.Show(this, ex.Message, L.Get("Zc804173e3b"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenTarget()
    {
        var item = CurrentItem();
        var path = item?.TargetPath;
        if (string.IsNullOrWhiteSpace(path))
            return;
        var folder = File.Exists(path) ? Path.GetDirectoryName(path) : path;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            MessageBox.Show(this, L.Get("Z1c1898e891"), L.Get("Zab3656a956"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", File.Exists(path) ? "/select,\"" + path + "\"" : "\"" + folder + "\"") { UseShellExecute = true });
    }

    private void CopyPath()
    {
        var item = CurrentItem();
        if (item == null)
            return;
        Clipboard.SetText(item.SourcePath + Environment.NewLine + item.TargetPath);
        Log(L.Get("Z25c52bc9fe") + item.Name);
    }

    private void AddWhitelist()
    {
        var item = CurrentItem();
        if (item == null || _host.IsRunning)
            return;
        if (_applied.WhiteListNames.Any(x => string.Equals(x, item.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Log(L.Get("Z3b6cc718c4") + item.Name);
            return;
        }

        _applied.WhiteListNames.Add(item.Name);
        try
        {
            _settings.Save(_applied);
            _applied = _settings.Load().Setting;
            InvalidatePreview(L.Get("Z9d9850ffae"));
            RefreshChrome();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, L.Get("Ze4e653d1b3") + ex.Message, L.Get("Z40525a7328"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowDetail()
    {
        var item = CurrentItem();
        if (item != null)
            new FrmItemDetail(item).ShowDialog(this);
    }

    public IReadOnlyList<string> CollectLayoutIssues()
    {
        var issues = new List<string>();
        var client = ClientRectangle;
        void Check(Control control, string name)
        {
            if (!control.Visible)
            {
                issues.Add(name + L.Get("Z65dfad3387"));
                return;
            }

            var bounds = RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
            if (bounds.Width < 8 || bounds.Height < 8)
                issues.Add(name + L.Get("Z7006ec18e2") + bounds.Width + "x" + bounds.Height);
            if (bounds.Left < -2 || bounds.Top < -2 || bounds.Right > client.Width + 4 || bounds.Bottom > client.Height + 4)
                issues.Add(name + L.Get("Z8dc3e8e0a1") + bounds);
        }

        Check(_btnPreview, L.Get("Zde61aa8e1c"));
        Check(_btnStart, L.Get("Z79cc871ca9"));
        Check(_btnSettings, L.Get("Z7debf9cb03"));
        Check(_grid, L.Get("Z150074c2e8"));
        Check(_lblStatus, L.Get("Z62e951a692"));
        if (_grid.Width < client.Width * 0.75)
            issues.Add(L.Get("Z955b71a6aa") + _grid.Width + "/" + client.Width);
        if (RectangleToClient(_grid.RectangleToScreen(_grid.ClientRectangle)).Left > 80)
            issues.Add(L.Get("Zca5b78c46f"));
        var nameColumn = _grid.Columns["colName"];
        var statusColumn = _grid.Columns["colStatus"];
        var remarkColumn = _grid.Columns["colRemark"];
        if (nameColumn != null && nameColumn.Width < 80)
            issues.Add(L.Get("Z617b6aa638"));
        if (statusColumn != null && statusColumn.Width < 48)
            issues.Add(L.Get("Zf41a32c482"));
        if (remarkColumn != null && remarkColumn.Width < 80)
            issues.Add(L.Get("Z212b61d718"));
        return issues;
    }

#if DFO_TEST_DRIVER
    public void SaveUiEvidence(string directory)
    {
        Directory.CreateDirectory(directory);
        var sizes = new[] { new Size(1200, 800), new Size(1600, 900), new Size(1024, 720) };
        var report = new List<string> { "DPI=" + DeviceDpi, L.Get("Zbee0e0472f") + _sourceRoot };
        foreach (var size in sizes)
        {
            ClientSize = size;
            PerformLayout();
            Update();
            Application.DoEvents();
            var issues = CollectLayoutIssues();
            report.Add("SIZE " + size.Width + "x" + size.Height + (issues.Count == 0 ? " OK" : " ISSUES"));
            report.AddRange(issues.Select(x => "  " + x));
            using var bitmap = new Bitmap(Math.Max(ClientSize.Width, 1), Math.Max(ClientSize.Height, 1));
            DrawToBitmap(bitmap, new Rectangle(Point.Empty, ClientSize));
            bitmap.Save(Path.Combine(directory, "main-" + size.Width + "x" + size.Height + ".png"));
        }

        using (var settings = new FrmSettings(_applied, _settings, _autoStart, _sourceRoot))
        {
            settings.Show(this);
            settings.Refresh();
            Application.DoEvents();
            using var bitmap = new Bitmap(Math.Max(settings.ClientSize.Width, 1), Math.Max(settings.ClientSize.Height, 1));
            settings.DrawToBitmap(bitmap, new Rectangle(Point.Empty, settings.ClientSize));
            bitmap.Save(Path.Combine(directory, "settings.png"));
            settings.Close();
        }

        report.Add(L.Get("Zf0f56086f4") + _previewValid);
        report.Add(L.Get("Z4b10d05cb8") + Directory.Exists(_applied.ArchiveRootPath));
        foreach (var item in _items)
            report.Add(item.Name + " | " + item.StatusText + L.Get("Zd8f8a5ec96") + item.IsSelected + " | " + item.Remark);
        File.WriteAllLines(Path.Combine(directory, "layout-report.txt"), report);
        if (report.Any(x => x.Contains("ISSUES", StringComparison.Ordinal) || x.StartsWith("  ", StringComparison.Ordinal)))
            Environment.ExitCode = 3;
    }
#endif

    private Task UiAsync(Func<Task> action)
    {
        var source = new TaskCompletionSource();
        if (IsDisposed)
        {
            source.SetResult();
            return source.Task;
        }

        BeginInvoke(async () =>
        {
            try
            {
                await action();
                source.SetResult();
            }
            catch (Exception ex)
            {
                source.SetException(ex);
            }
        });
        return source.Task;
    }

    private static string AssemblyVersionText()
    {
        var version = typeof(Program).Assembly.GetName().Version;
        return version == null ? "1.1.2" : version.Major + "." + version.Minor + "." + version.Build;
    }

    private void ClearPreview()
    {
        _items.Clear();
        _view.Clear();
        _binding.ResetBindings(false);
        _previewValid = false;
        _invalidReason = L.Get("Z048c09c570");
        _manualPreviewActive = false;
        _scheduler.SetActivity(AppActivity.Idle);
        _lblStatus.Text = L.Get("Z048c09c570");
        Log(L.Get("Za188731709"));
        RefreshChrome();
    }

    private void ExpirePreviewIfIdle()
    {
        if (_applied.EnableAutoClean == false)
            return;
        if (_scheduler.Activity != AppActivity.ViewingPreview)
            return;
        if (_scheduler.PreviewGraceActive())
            return;
        _scheduler.SetActivity(AppActivity.Idle);
        _manualPreviewActive = false;
        RefreshChrome();
    }

    private void OfferMigration()
    {
        var plan = ConfigMigrationService.Inspect(_settings.ConfigFilePath, ConfigMigrationService.DiscoverNearExecutable(AppContext.BaseDirectory));
        if (plan.Candidates.Count == 0)
            return;

        using var dialog = new Form
        {
            Text = L.Get("Zec0dea6d44"),
            ClientSize = new Size(760, 460),
            StartPosition = FormStartPosition.CenterParent,
            Font = UiTheme.Ui,
            BackColor = UiTheme.AppBack,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false
        };
        WindowChrome.Attach(dialog, 12);
        var list = new ListBox { Dock = DockStyle.Fill };
        list.Items.AddRange(plan.Candidates.Cast<object>().ToArray());
        list.DisplayMember = nameof(ConfigCandidate.Summary);
        list.SelectedIndex = -1;
        var detail = new TextBox { Dock = DockStyle.Bottom, Multiline = true, ReadOnly = true, Height = 110 };
        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedItem is not ConfigCandidate selected)
            {
                detail.Text = L.Get("Zda7da97395");
                return;
            }

            var other = plan.Candidates.FirstOrDefault(x => !ReferenceEquals(x, selected));
            detail.Text = selected.Summary + (other == null ? string.Empty : Environment.NewLine + L.Get("Z48fe4bd801") + Environment.NewLine + ConfigMigrationService.Compare(selected, other));
        };
        detail.Text = L.Get("Zda7da97395");
        var skip = UiTheme.LightButton(L.Get("Z1b4cc4896e"));
        var use = UiTheme.PrimaryButton(L.Get("Z01d7b56b93"));
        skip.DialogResult = DialogResult.Cancel;
        use.DialogResult = DialogResult.OK;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44 };
        buttons.Controls.Add(skip);
        buttons.Controls.Add(use);
        dialog.Controls.Add(detail);
        dialog.Controls.Add(list);
        dialog.Controls.Add(new Label { Dock = DockStyle.Top, Height = 48, Text = plan.Message + L.Get("Z20ae8227fc") });
        dialog.Controls.Add(buttons);
        dialog.CancelButton = skip;
        if (dialog.ShowDialog(this) != DialogResult.OK || list.SelectedItem is not ConfigCandidate chosen)
            return;

        var configDirectory = Path.GetDirectoryName(chosen.Path);
        var legacyRoot = string.IsNullOrWhiteSpace(configDirectory) ? null : Directory.GetParent(configDirectory)?.FullName;
        var legacyLogs = string.IsNullOrWhiteSpace(legacyRoot) ? null : Path.Combine(legacyRoot, "Logs");
        var result = ConfigMigrationService.Apply(PathHelper.ConfigFilePath, chosen, AppRuntime.BackupDirectory, legacyLogs, AppRuntime.LogsDirectory, confirmAutoClean: false);
        MessageBox.Show(this, result, L.Get("Z2f0c73afe1"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void CreateTray()
    {
        _iconIdle = AppIcon.CreateTrayIcon(TrayGlyph.Idle);
        _iconRun = AppIcon.CreateTrayIcon(TrayGlyph.Running);
        _iconPaused = AppIcon.CreateTrayIcon(TrayGlyph.Paused);
        _iconError = AppIcon.CreateTrayIcon(TrayGlyph.Error);
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem(L.Get("Z1519cc3e90")) { Name = "trayOpen" });
        menu.Items[0].Click += (_, _) => RestoreFromTray();
        var trayPreview = new ToolStripMenuItem(L.Get("Zed8d91c17e")) { Name = "trayPreview" };
        trayPreview.Click += async (_, _) =>
        {
            RestoreFromTray();
            await PreviewAsync();
        };
        menu.Items.Add(trayPreview);
        var trayPause = new ToolStripMenuItem(L.Get("Z7f0a3c0a4d")) { Name = "trayPause" };
        trayPause.Click += (_, _) =>
        {
            _scheduler.PauseByUser(L.Get("Z90307f2610"));
            RefreshChrome();
        };
        menu.Items.Add(trayPause);
        var trayResume = new ToolStripMenuItem(L.Get("Z5bd4024e68")) { Name = "trayResume" };
        trayResume.Click += (_, _) =>
        {
            _scheduler.Resume();
            RefreshChrome();
        };
        menu.Items.Add(trayResume);
        var trayArchive = new ToolStripMenuItem(L.Get("Z09eea1f1d6")) { Name = "trayArchive" };
        trayArchive.Click += (_, _) => OpenArchive();
        menu.Items.Add(trayArchive);
        var trayExit = new ToolStripMenuItem(L.Get("Zc7df833091")) { Name = "trayExit" };
        trayExit.Click += (_, _) =>
        {
            _exitRequested = true;
            Close();
        };
        menu.Items.Add(trayExit);
        _tray = new NotifyIcon
        {
            Icon = _iconIdle,
            Visible = true,
            Text = L.Get("Z57f21c381d"),
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void UpdateTray()
    {
        if (_tray == null)
            return;
        var failed = _items.Any(x => x.StatusCode == ItemStatus.Failed);
        var running = _host.IsRunning || _scheduler.Activity is AppActivity.ManualClean or AppActivity.AutoClean or AppActivity.Scanning or AppActivity.RecoveryOrUndo;
        var paused = _scheduler.IsPaused || _scheduler.Activity == AppActivity.AutoPaused;
        var icon = failed ? _iconError : running ? _iconRun : paused ? _iconPaused : _iconIdle;
        if (icon != null && !ReferenceEquals(_tray.Icon, icon))
            _tray.Icon = icon;
        var text = failed ? L.Get("Z7eabd14c82") : running ? L.Get("Z4ebef2a94c") : paused ? L.Get("Zda8084248c") : _applied.EnableAutoClean ? L.Get("Zb94e008857") : L.Get("Z14ba4e460e");
        if (text.Length > 63)
            text = text[..63];
        if (_tray.Text != text)
            _tray.Text = text;
    }

    private void RestoreFromTray()
    {
        _restoringFromTray = true;
        try
        {
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            ShowInTaskbar = true;
            Show();
            Activate();
        }
        finally
        {
            _restoringFromTray = false;
        }
    }

    private void HideToTray(bool showHint)
    {
        Hide();
        ShowInTaskbar = false;
        if (!showHint || _applied.TrayHintShown || _tray == null)
            return;
        _tray.BalloonTipTitle = L.Get("Z57f21c381d");
        _tray.BalloonTipText = L.Get("Z94c3b2d770");
        _tray.ShowBalloonTip(4000);
        _applied.TrayHintShown = true;
        try
        {
            _settings.Save(_applied);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex.Message;
        }
    }

    private void ListenForActivation()
    {
        _showEvent = InstanceSignal.Create(_options.MutexName);
        var thread = new Thread(() =>
        {
            try
            {
                while (_showEvent != null && _showEvent.WaitOne())
                {
                    if (IsDisposed)
                        break;
                    BeginInvoke(() =>
                    {
                        RestoreFromTray();
#if DFO_TEST_DRIVER
                        if (!string.IsNullOrWhiteSpace(_options.ListenAckFile))
                        {
                            var parent = Path.GetDirectoryName(_options.ListenAckFile);
                            if (!string.IsNullOrWhiteSpace(parent))
                                Directory.CreateDirectory(parent);
                            File.WriteAllText(_options.ListenAckFile, "activated " + DateTime.Now.ToString("O"));
                        }
#endif
                    });
                }
            }
            catch (ObjectDisposedException)
            {
            }
        })
        { IsBackground = true, Name = "dfo-activate" };
        thread.Start();
    }

    private void RestoreWindowBounds()
    {
        if (_options.Automation)
            return;
        var path = Path.Combine(AppRuntime.StateDirectory, "ui-state.json");
        if (!File.Exists(path))
            return;
        try
        {
            var state = JsonHelper.Deserialize<UiWindowState>(File.ReadAllText(path));
            if (state == null || state.Width < 200 || state.Height < 200)
                return;
            var bounds = new Rectangle(state.X, state.Y, state.Width, state.Height);
            var visible = Screen.AllScreens.Any(screen => screen.WorkingArea.IntersectsWith(bounds));
            if (!visible)
                return;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            if (state.Maximized)
                WindowState = FormWindowState.Maximized;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _ = ex.Message;
        }
    }

    private void SaveWindowBounds()
    {
        if (_options.Automation)
            return;
        try
        {
            var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var state = new UiWindowState
            {
                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = WindowState == FormWindowState.Maximized
            };
            AtomicFile.WriteAllText(Path.Combine(AppRuntime.StateDirectory, "ui-state.json"), JsonHelper.Serialize(state));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex.Message;
        }
    }

    private void DisposeTray()
    {
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }

        _iconIdle?.Dispose();
        _iconRun?.Dispose();
        _iconPaused?.Dispose();
        _iconError?.Dispose();
        _iconIdle = null;
        _iconRun = null;
        _iconPaused = null;
        _iconError = null;
        _showEvent?.Dispose();
        _showEvent = null;
    }

#if DFO_TEST_DRIVER
    private async Task ExerciseUiAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var log = Path.Combine(directory, "exercise-log.txt");
        var dpi = CreateGraphics();
        File.WriteAllText(log, "DPI=" + dpi.DpiX + "x" + dpi.DpiY + Environment.NewLine + "DeviceDpi=" + DeviceDpi + Environment.NewLine);
        dpi.Dispose();
        var sizes = new[] { new Size(1024, 720), new Size(1366, 768), new Size(1920, 1080) };
        foreach (var size in sizes)
        {
            WindowState = FormWindowState.Normal;
            ClientSize = size;
            PerformLayout();
            await PreviewAsync();
            _txtSearch.Text = "a";
            _txtSearch.Text = string.Empty;
            SelectStatus(ItemStatus.Protected);
            SelectStatus(null);
            ClickButton("selectAll");
            ClickButton("invertSelection");
            ClickButton("selectNone");
            ClickButton("selectAll");
            File.AppendAllText(log, size.Width + "x" + size.Height + L.Get("Z10c5885f70") + _view.Count + L.Get("Z7578aeeb71") + _items.Count + L.Get("Za30da01a91") + _items.Count(SelectionPolicy.IsExecutableSelection) + L.Get("Zfff089a9cc") + _lblSelected.Text + Environment.NewLine);
            SaveFormImage(this, Path.Combine(directory, "main-" + size.Width + "x" + size.Height + ".png"));
            if (_items.Any(x => x.StatusCode == ItemStatus.NeedsFullScan))
            {
                SelectStatus(ItemStatus.NeedsFullScan);
                SaveFormImage(this, Path.Combine(directory, "full-scan.png"));
                SelectStatus(null);
            }
        }

        WindowState = FormWindowState.Maximized;
        PerformLayout();
        SaveFormImage(this, Path.Combine(directory, "main-maximized.png"));
        WindowState = FormWindowState.Normal;

        OpenChild(new FrmSettings(_applied, _settings, _autoStart, _sourceRoot), Path.Combine(directory, "settings.png"), clickText: "cancelSettings");
        using (var folders = new FrmSettings(_applied, _settings, _autoStart, _sourceRoot))
        {
            folders.StartPosition = FormStartPosition.CenterParent;
            folders.Shown += (_, _) =>
            {
                folders.ScrollAutoFoldersIntoView();
                Application.DoEvents();
                SaveFormImage(folders, Path.Combine(directory, "settings-folders.png"));
                FindButton(folders, "cancelSettings")?.PerformClick();
            };
            folders.ShowDialog(this);
        }
        OpenChild(new FrmConfirm(L.Get("Zba02ad8685"), L.Get("Zbe9e12dfbf"), L.Get("Z8c9f57885d"), L.Get("Z11d0241540")), Path.Combine(directory, "confirm.png"), clickText: "confirmCancel");
        if (_items.Count > 0)
            OpenChild(new FrmItemDetail(_items[0]), Path.Combine(directory, "detail.png"), clickText: null);
        if (_tray?.ContextMenuStrip != null)
        {
            var menu = _tray.ContextMenuStrip;
            try
            {
                menu.Show(this, new Point(16, Math.Max(16, ClientSize.Height - menu.Height - 16)));
                Application.DoEvents();
                using var menuImage = new Bitmap(Math.Max(menu.Width, 1), Math.Max(menu.Height, 1));
                menu.DrawToBitmap(menuImage, new Rectangle(Point.Empty, menuImage.Size));
                menuImage.Save(Path.Combine(directory, "tray-menu.png"));
                menu.Close();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                File.WriteAllText(Path.Combine(directory, "tray-menu-error.txt"), ex.Message);
            }
            foreach (ToolStripItem item in _tray.ContextMenuStrip.Items)
            {
                if (item.Name == "trayPause")
                    item.PerformClick();
            }
            File.AppendAllText(log, L.Get("Zce806bd6ce") + _scheduler.Status + Environment.NewLine);
            foreach (ToolStripItem item in _tray.ContextMenuStrip.Items)
            {
                if (item.Name == "trayResume")
                    item.PerformClick();
            }
            File.AppendAllText(log, L.Get("Z800b7e4320") + _scheduler.Status + Environment.NewLine);
        }

        if (_items.Any(SelectionPolicy.IsExecutableSelection))
        {
            SelectStatus(ItemStatus.Protected);
            await StartAsync();
            SelectStatus(null);
            File.AppendAllText(log, L.Get("Zd70a2fe879") + _items.Count(x => x.StatusCode == ItemStatus.Success) + L.Get("Z2eb84543e5") + _items.Count(x => x.StatusCode == ItemStatus.Failed) + Environment.NewLine);
            SaveFormImage(this, Path.Combine(directory, "after-clean.png"));
            OpenChild(new FrmHistory(_history, _host, _scheduler, _applied.WhiteListNames), Path.Combine(directory, "history.png"), clickText: null);
            OpenChild(new FrmAttention(_history, _host, _applied.WhiteListNames), Path.Combine(directory, "attention.png"), clickText: "close");
        }

        if (_options.ExerciseSave)
        {
            using var settings = new FrmSettings(_applied, _settings, _autoStart, _sourceRoot);
            settings.PrepareExerciseValues(45, "exercise-whitelist");
            settings.Show(this);
            Application.DoEvents();
            SaveFormImage(settings, Path.Combine(directory, "settings-before-save.png"));
            FindButton(settings, "saveSettings")?.PerformClick();
            File.AppendAllText(log, L.Get("Z188cff413f") + (settings.SavedSetting == null ? L.Get("Z3e3c8068bb") : L.Get("Z51991a5d11"))
                + L.Get("Zd4419348f0") + settings.SavedSetting?.AutoCleanIntervalMinutes
                + L.Get("Zf11e5ea1c4") + string.Join(",", settings.SavedSetting?.WhiteListNames ?? new List<string>())
                + L.Get("Zb4bb40bf7d") + settings.SavedSetting?.EnableAutoClean + Environment.NewLine);
            _btnUndo.PerformClick();
            File.AppendAllText(log, L.Get("Za2003e690f") + File.Exists(Path.Combine(_sourceRoot, "note.txt")) + Environment.NewLine);
        }

        File.AppendAllText(log, L.Get("Ze67683069a") + Environment.NewLine);
    }
#endif

#if DFO_TEST_DRIVER
    private void ClickButton(string text)
    {
        var button = FindButton(this, text);
        button?.PerformClick();
    }
#endif

#if DFO_TEST_DRIVER
    private static Button? FindButton(Control parent, string text)
    {
        foreach (Control control in parent.Controls)
        {
            if (control is Button button && string.Equals(button.Name, text, StringComparison.Ordinal))
                return button;
            var nested = FindButton(control, text);
            if (nested != null)
                return nested;
        }

        return null;
    }
#endif

#if DFO_TEST_DRIVER
    private void OpenChild(Form child, string imagePath, string? clickText)
    {
        child.StartPosition = FormStartPosition.CenterParent;
        child.Shown += (_, _) =>
        {
            SaveFormImage(child, imagePath);
            if (!string.IsNullOrWhiteSpace(clickText))
            {
                var button = FindButton(child, clickText);
                if (button == null)
                    child.Close();
                else
                    button.PerformClick();
            }
            else
                child.Close();
        };
        child.ShowDialog(this);
        child.Dispose();
    }
#endif

    private void BeginScanChrome(string status)
    {
        _scanning = true;
        _pinStatus = true;
        _scanMail.Reset();
        _scanEpoch = _scanMail.Epoch;
        _lastScan = null;
        _shownCompleted = -1;
        _shownScope = string.Empty;
        _lastScanUiTick = 0;
        _scanWatch.Restart();
        _btnPreview.Text = L.Get("Z422ab5f85e");
        _btnPreview.Enabled = false;
        _btnScan.Enabled = false;
        _btnStart.Enabled = false;
        _btnCancel.Text = L.Get("Common.Cancel");
        ShowWorking(true);
        _progress.Visible = true;
        _progress.Indeterminate = true;
        _progress.Value = 0;
        _lblStatus.Text = status;
        _lblCurrent.Text = L.Get("Za9c26f66ab");
        _scanClock ??= new System.Windows.Forms.Timer { Interval = 120 };
        _scanClock.Tick -= OnScanClock;
        _scanClock.Tick += OnScanClock;
        _scanClock.Start();
    }

    private void EndScanChrome()
    {
        _scanning = false;
        _scanWatch.Stop();
        _scanClock?.Stop();
        _progress.Visible = false;
        _progress.Indeterminate = false;
        _progress.Value = 0;
        _btnCancel.Text = L.Get("Common.Cancel");
        ShowWorking(false);
        _btnPreview.Text = L.Get("Zed8d91c17e");
        _lblCurrent.Text = string.Empty;
    }

    private void OnScanClock(object? sender, EventArgs e)
    {
        if (!_scanning)
            return;
        while (_scanMail.TryTake(_scanEpoch, out var info) && info != null)
            OnScanProgress(info);
        if (_lastScan == null)
            SetCurrent(L.Format("Scan.Elapsed", _scanWatch.Elapsed.TotalSeconds.ToString("0.0")));
        else
            RenderScan(_lastScan, updateBar: false);
    }

    private void OnScanProgress(ScanProgressInfo info)
    {
        if (!_scanning)
            return;
        _lastScan = info;
        var now = Environment.TickCount64;
        var boundary = info.Completed != _shownCompleted || !string.Equals(info.ScopeName, _shownScope, StringComparison.Ordinal) || !info.TotalKnown;
        if (!boundary && now - _lastScanUiTick < 100)
            return;
        _lastScanUiTick = now;
        _shownCompleted = info.Completed;
        _shownScope = info.ScopeName ?? string.Empty;
        RenderScan(info, updateBar: true);
    }

    private void RenderScan(ScanProgressInfo info, bool updateBar)
    {
        if (_scanRenderDepth > 0)
        {
            _scanRenderPending = true;
            _scanRenderBar |= updateBar;
            return;
        }

        _scanRenderDepth++;
        try
        {
            RenderScanCore(info, updateBar);
            while (_scanRenderPending && _lastScan != null)
            {
                _scanRenderPending = false;
                var bar = _scanRenderBar;
                _scanRenderBar = false;
                RenderScanCore(_lastScan, bar);
            }
        }
        finally
        {
            _scanRenderDepth--;
        }
    }

    private void RenderScanCore(ScanProgressInfo info, bool updateBar)
    {
        if (updateBar)
        {
            _progress.Visible = true;
            if (!info.TotalKnown || info.Total <= 0)
            {
                if (!_progress.Indeterminate)
                    _progress.Indeterminate = true;
            }
            else
            {
                var maximum = Math.Max(info.Total, 1);
                var value = Math.Clamp(info.Completed, 0, maximum);
                if (_progress.Maximum != maximum)
                    _progress.Maximum = maximum;
                if (_progress.Value != value)
                    _progress.Value = value;
                if (_progress.Indeterminate)
                    _progress.Indeterminate = false;
            }
        }

        if (info.PhaseCode == ScanPhase.FullScan)
        {
            _lblStatus.Text = L.Format("Scan.FullProgress", info.ScopeName);
            var path = string.IsNullOrWhiteSpace(info.CurrentPath) ? info.ScopeName : info.CurrentPath;
            _lblCurrent.Text = L.Format("Scan.FullDetail", info.FileCount, info.DirectoryCount, path, _scanWatch.Elapsed.TotalSeconds.ToString("0.0"));
            return;
        }

        if (!info.TotalKnown || info.Total <= 0)
        {
            _lblStatus.Text = string.IsNullOrWhiteSpace(info.Phase) ? L.Get("Z4eb8818410") : info.Phase;
        }
        else
        {
            var percent = (int)Math.Round(info.Completed * 100.0 / info.Total);
            _lblStatus.Text = L.Format("Scan.PhaseCount", info.Phase, info.Completed, info.Total, percent);
        }

        var shown = string.IsNullOrWhiteSpace(info.CurrentPath) ? info.ScopeName : info.CurrentPath;
        if (!string.IsNullOrWhiteSpace(info.ScopeName) && !string.IsNullOrWhiteSpace(shown) && !shown.StartsWith(info.ScopeName, StringComparison.OrdinalIgnoreCase))
            shown = info.ScopeName + "\\" + shown;
        var stage = string.IsNullOrWhiteSpace(info.Stage) ? L.Get("Z8872ba182f") : info.Stage;
        _lblCurrent.Text = L.Format("Scan.StageLine", stage, shown, _scanWatch.Elapsed.TotalSeconds.ToString("0.0"));
    }

    private void PaintStats(StatusFilter? status, bool selectedOnly)
    {
        foreach (var card in _statCards)
        {
            card.Active = !selectedOnly && card.Status == status?.Status;
            PaintStat(card);
        }
    }

    private static void PaintStat(StatCard card)
    {
        card.Value.BackColor = Color.Transparent;
        card.Caption.BackColor = Color.Transparent;
        if (card.Panel is RoundedPanel roundedHover)
            roundedHover.Hovered = card.Hover;
        if (card.Panel is RoundedPanel rounded)
        {
            rounded.Selected = card.Active;
            rounded.Accent = card.Accent;
        }

        card.Panel.Invalidate();
    }

#if DFO_TEST_DRIVER
    private static void SaveFormImage(Form form, string path)
    {
        var width = Math.Max(form.ClientSize.Width, 1);
        var height = Math.Max(form.ClientSize.Height, 1);
        using var bitmap = new Bitmap(width, height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, new Size(width, height)));
        bitmap.Save(path);
    }
#endif

    private sealed class UiWindowState
    {
        public int X { get; set; }

        public int Y { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }

        public bool Maximized { get; set; }
    }

    private void GridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.Graphics == null || _grid.Rows[e.RowIndex].DataBoundItem is not FileMoveItem item)
            return;
        var column = _grid.Columns[e.ColumnIndex].Name;
        if (column == "colStatus")
        {
            e.PaintBackground(e.ClipBounds, true);
            DrawStatusPill(e.Graphics, e.CellBounds, item.StatusText, PillColors(item.StatusCode));
            e.Handled = true;
            return;
        }

        if (column == "colName")
        {
            e.PaintBackground(e.ClipBounds, true);
            var icon = FileGlyphs.For(item);
            var y = e.CellBounds.Y + Math.Max(0, (e.CellBounds.Height - icon.Height) / 2);
            e.Graphics.DrawImage(icon, e.CellBounds.X + 8, y);
            var text = new Rectangle(e.CellBounds.X + 32, e.CellBounds.Y, Math.Max(0, e.CellBounds.Width - 36), e.CellBounds.Height);
            var color = _grid.Rows[e.RowIndex].Selected ? UiTheme.Text : UiTheme.Text;
            TextRenderer.DrawText(e.Graphics, item.Name, e.CellStyle?.Font ?? Font, text, color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.Handled = true;
            return;
        }

        if (column == "colSelect")
        {
            e.PaintBackground(e.ClipBounds, true);
            var enabled = SelectionPolicy.CanToggle(item);
            var box = new Rectangle(e.CellBounds.X + (e.CellBounds.Width - 16) / 2, e.CellBounds.Y + (e.CellBounds.Height - 16) / 2, 16, 16);
            var selected = enabled && item.IsSelected;
            var fill = !enabled ? Color.FromArgb(226, 232, 240) : selected ? UiTheme.Primary : Color.White;
            var border = !enabled ? Color.FromArgb(203, 213, 225) : selected ? UiTheme.Primary : UiTheme.Line;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var backdrop = new SolidBrush(e.CellStyle?.BackColor ?? Color.White))
                e.Graphics.FillRectangle(backdrop, box);
            using var path = RoundedButton.Round(box, 4);
            using var brush = new SolidBrush(fill);
            using var pen = new Pen(border);
            e.Graphics.FillPath(brush, path);
            e.Graphics.DrawPath(pen, path);
            if (selected)
            {
                using var check = new Pen(Color.White, 1.8f);
                e.Graphics.DrawLines(check, new[]
                {
                    new Point(box.X + 3, box.Y + 8),
                    new Point(box.X + 6, box.Y + 11),
                    new Point(box.X + 12, box.Y + 4)
                });
            }

            e.Handled = true;
        }
    }

    private static (Color Back, Color Fore) PillColors(ItemStatus status) => status switch
    {
        ItemStatus.Protected => (Color.FromArgb(241, 245, 249), UiTheme.Protect),
        ItemStatus.PendingMove => (Color.FromArgb(239, 246, 255), UiTheme.Primary),
        ItemStatus.PendingConfirm => (Color.FromArgb(255, 247, 237), UiTheme.Warning),
        ItemStatus.NeedsFullScan => (Color.FromArgb(245, 243, 255), UiTheme.Scan),
        ItemStatus.Success => (Color.FromArgb(240, 253, 244), UiTheme.Success),
        ItemStatus.PartialComplete => (Color.FromArgb(255, 247, 237), UiTheme.Partial),
        ItemStatus.Failed => (Color.FromArgb(254, 242, 242), UiTheme.Danger),
        _ => (Color.FromArgb(248, 250, 252), UiTheme.Muted)
    };

    private static void DrawStatusPill(Graphics graphics, Rectangle cell, string text, (Color Back, Color Fore) colors)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var size = TextRenderer.MeasureText(text, UiTheme.Ui);
        var width = Math.Min(cell.Width - 8, Math.Max(48, size.Width + 12));
        var height = Math.Min(cell.Height - 8, 22);
        var rect = new Rectangle(cell.X + 6, cell.Y + (cell.Height - height) / 2, width, height);
        using var path = RoundedButton.Round(rect, height / 2);
        using var brush = new SolidBrush(colors.Back);
        graphics.FillPath(brush, path);
        TextRenderer.DrawText(graphics, text, UiTheme.Ui, rect, colors.Fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private sealed class PrepareWork
    {
        public string? Legacy { get; init; }

        public string? Error { get; init; }

        public List<FileMoveItem> Snapshot { get; init; } = new();

        public List<string> BlockedIds { get; init; } = new();

        public int SelectedCount { get; init; }

        public int Folders { get; init; }

        public int Hidden { get; init; }

        public bool? SameVolume { get; init; }

        public static PrepareWork Fail(string error) => new() { Error = error };
    }

    private sealed class StatusFilter
    {
        public StatusFilter(ItemStatus? status) => Status = status;

        public ItemStatus? Status { get; }

        public override string ToString() => Status == null ? L.Get("Filter.AllStatuses") : L.Status(Status.Value);
    }

    private sealed class CategoryFilter
    {
        public CategoryFilter(string? key) => Key = key;

        public string? Key { get; }

        public override string ToString() => string.IsNullOrEmpty(Key) ? L.Get("Filter.AllCategories") : L.Category(Key!);
    }

    private sealed class StatCard
    {
        public StatCard(Panel panel, Label value, Label caption, ItemStatus? status, Color accent)
        {
            Panel = panel;
            Value = value;
            Caption = caption;
            Status = status;
            Accent = accent;
        }

        public Panel Panel { get; }

        public Label Value { get; }

        public Label Caption { get; }

        public ItemStatus? Status { get; }

        public Color Accent { get; }

        public bool Active { get; set; }

        public bool Hover { get; set; }
    }
}
