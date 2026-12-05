using System.Runtime.InteropServices;

namespace DesktopFileOrganizer.Forms;

public static class WindowChrome
{
    private const int CornerPreference = 33;
    private const int DoNotRound = 1;
    private const int Round = 2;
    private const int WmNcCalcSize = 0x0083;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcActivate = 0x0086;
    private const int WmNcPaint = 0x0085;
    private const int WmGetMinMaxInfo = 0x0024;
    private const int HtClient = 1;
    private const int HtCaption = 2;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    private static readonly Dictionary<Form, ChromeState> States = new();
    private static bool _osKnown;
    private static bool _windows11;
    private static Icon? _sharedIcon;
    private static MemoryStream? _iconBytes;

    public static int LastCornerResult { get; private set; }

    public static bool UsesNativeCorners => IsWindows11();

    public static void Attach(Form form, int logicalRadius = 12)
    {
        if (States.ContainsKey(form))
            return;

        var state = new ChromeState(form, logicalRadius);
        States[form] = state;
        UseIcon(form);
        form.BackColor = UiTheme.Line;
        state.Wire();
        if (form.IsHandleCreated)
            state.Hook.Assign(form.Handle);
        form.Disposed += (_, _) =>
        {
            state.DisposeIcon();
            States.Remove(form);
        };
    }

    public static void UseIcon(Form form)
    {
        var icon = SharedIcon();
        if (icon == null)
            return;
        var clone = (Icon)icon.Clone();
        if (States.TryGetValue(form, out var state))
            state.OwnIcon(clone);
        else
            form.Icon = clone;
    }

    private static void ApplyFrame(Form form)
    {
        if (form.IsDisposed || !form.IsHandleCreated || !States.TryGetValue(form, out var state) || state.Closing)
            return;
        SetWindowPos(form.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0020 | 0x0002 | 0x0001 | 0x0004 | 0x0010);
        Apply(form);
    }

    public static void Apply(Form form)
    {
        if (!States.TryGetValue(form, out var state) || form.IsDisposed || !form.IsHandleCreated || state.Closing)
            return;
        if (form.WindowState == FormWindowState.Minimized || state.Applying)
            return;

        state.Applying = true;
        try
        {
            state.ApplyCore();
        }
        finally
        {
            state.Applying = false;
        }
    }

    public static bool NonClientFrameRemoved(Form form)
    {
        if (form.IsDisposed || !form.IsHandleCreated)
            return false;
        if (!GetWindowRect(form.Handle, out var window) || !GetClientRect(form.Handle, out var client))
            return false;
        var width = window.Right - window.Left;
        var height = window.Bottom - window.Top;
        return Math.Abs(width - client.Right) <= 2 && Math.Abs(height - client.Bottom) <= 2;
    }

    private static Icon? SharedIcon()
    {
        if (_sharedIcon != null)
            return _sharedIcon;
        var resource = typeof(WindowChrome).Assembly.GetManifestResourceStream("DesktopFileOrganizer.app.ico");
        if (resource == null)
            return null;
        _iconBytes = new MemoryStream();
        resource.CopyTo(_iconBytes);
        resource.Dispose();
        _iconBytes.Position = 0;
        _sharedIcon = new Icon(_iconBytes);
        return _sharedIcon;
    }

    private static bool IsWindows11()
    {
        if (_osKnown)
            return _windows11;
        var info = new OsVersion { dwOSVersionInfoSize = Marshal.SizeOf<OsVersion>() };
        RtlGetVersion(ref info);
        _windows11 = info.dwBuildNumber >= 22000;
        _osKnown = true;
        return _windows11;
    }

    private static int Px(Form form, int logical) => Math.Max(1, logical * Math.Max(form.DeviceDpi, 96) / 96);

    private sealed class ChromeState
    {
        private readonly Form _form;
        private readonly CaptionBar _caption;
        private (IntPtr Handle, FormWindowState State, int Width, int Height, int Dpi, bool Native) _applied;
        private Size _content;
        private Icon? _ownedIcon;
        private bool _expanded;
        private bool _closing;

        public ChromeState(Form form, int radius)
        {
            _form = form;
            _content = form.ClientSize;
            Radius = radius;
            Hook = new FrameHook(this);
            _caption = new CaptionBar(form);
        }

        public FrameHook Hook { get; }

        public int Radius { get; }

        public bool Applying { get; set; }

        public bool Closing => _closing;

        public void MarkClosing() => _closing = true;

        public void ClearClosingIfAlive()
        {
            if (!_form.IsDisposed)
                _closing = false;
        }

        public void Wire()
        {
            _form.ClientSizeChanged += (_, _) =>
            {
                if (!_form.IsHandleCreated)
                    _content = _form.ClientSize;
            };
            _form.Controls.Add(_caption);
            _caption.BringToFront();
            _form.ControlAdded += (_, _) => _caption.BringToFront();
            _form.HandleCreated += (_, _) =>
            {
                Hook.Assign(_form.Handle);
                _applied = default;
                RefreshIcon();
                if (_form.IsHandleCreated && !_form.IsDisposed)
                    _form.BeginInvoke(new Action(() => ApplyFrame(_form)));
            };
            _form.Shown += (_, _) =>
            {
                if (_form.IsHandleCreated && !_form.IsDisposed)
                    _form.BeginInvoke(new Action(() => ApplyFrame(_form)));
            };
            _form.HandleDestroyed += (_, _) => _applied = default;
            _form.FormClosing += (_, _) => _closing = true;
            _form.SizeChanged += (_, _) =>
            {
                if (!_closing)
                    Apply(_form);
            };
            _form.DpiChanged += (_, _) =>
            {
                _applied = default;
                Apply(_form);
            };
            _form.TextChanged += (_, _) => _caption.Invalidate();
            _form.StyleChanged += (_, _) => _caption.SyncButtons();
            _form.FormClosed += (_, _) => ReleaseOwnedIcon();
            _form.Load += (_, _) => _caption.BringToFront();
            RefreshIcon();
            _caption.SyncButtons();
        }

        public void RefreshIcon()
        {
            _caption.SetIcon(_form.Icon);
        }

        public void DisposeIcon() => ReleaseOwnedIcon();

        public void OwnIcon(Icon icon)
        {
            var previous = _ownedIcon;
            _ownedIcon = icon;
            _form.Icon = icon;
            _caption.SetIcon(icon);
            if (previous != null && !ReferenceEquals(previous, icon))
                previous.Dispose();
        }

        public void ReleaseOwnedIcon()
        {
            _caption.SetIcon(null);
            var owned = _ownedIcon;
            _ownedIcon = null;
            owned?.Dispose();
        }

        public void ApplyCore()
        {
            var caption = Px(_form, 38);
            if (_caption.Height != caption)
                _caption.Height = caption;
            var edge = _form.WindowState == FormWindowState.Maximized ? 0 : Px(_form, 1);
            var padding = new Padding(edge, caption, edge, edge);
            _caption.Bounds = new Rectangle(0, 0, Math.Max(1, _form.ClientSize.Width), caption);
            if (_form.Padding != padding)
                _form.Padding = padding;
            if (!_expanded && _form.WindowState == FormWindowState.Normal)
            {
                _expanded = true;
                if (_form.StartPosition != FormStartPosition.Manual)
                {
                    var outer = new Size(_content.Width + edge * 2, _content.Height + caption + edge);
                    if (_form.MinimumSize.Width > outer.Width)
                        outer.Width = _form.MinimumSize.Width;
                    if (_form.MinimumSize.Height > outer.Height)
                        outer.Height = _form.MinimumSize.Height;
                    if (_form.Size != outer)
                        _form.Size = outer;
                }
            }

            var key = (_form.Handle, _form.WindowState, _form.Width, _form.Height, _form.DeviceDpi, UsesNativeCorners);
            if (key == _applied)
                return;
            _applied = key;
            _caption.SyncButtons();
            _caption.Invalidate();

            if (UsesNativeCorners)
            {
                ReplaceRegion(null);
                var preference = _form.WindowState == FormWindowState.Maximized ? DoNotRound : Round;
                LastCornerResult = DwmSetWindowAttribute(_form.Handle, CornerPreference, ref preference, sizeof(int));
                return;
            }

            if (_form.WindowState == FormWindowState.Maximized)
            {
                ReplaceRegion(null);
                return;
            }

            var radius = Math.Max(8, Radius * _form.DeviceDpi / 96);
            var region = CreateRoundRectRgn(0, 0, _form.Width + 1, _form.Height + 1, radius * 2, radius * 2);
            try
            {
                ReplaceRegion(Region.FromHrgn(region));
            }
            finally
            {
                DeleteObject(region);
            }
        }

        private void ReplaceRegion(Region? region)
        {
            var previous = _form.Region;
            _form.Region = region;
            if (previous != null && !ReferenceEquals(previous, region))
                previous.Dispose();
        }

        public void HitTest(ref Message message)
        {
            var packed = unchecked((int)message.LParam.ToInt64());
            var screenX = (short)(packed & 0xFFFF);
            var screenY = (short)((packed >> 16) & 0xFFFF);
            if (!GetWindowRect(_form.Handle, out var window))
            {
                message.Result = (IntPtr)HtClient;
                return;
            }

            var grip = Px(_form, 6);
            var left = screenX - window.Left;
            var top = screenY - window.Top;
            var right = window.Right - screenX;
            var bottom = window.Bottom - screenY;
            var resize = _form.WindowState != FormWindowState.Maximized
                && _form.FormBorderStyle is FormBorderStyle.Sizable or FormBorderStyle.SizableToolWindow;
            if (resize)
            {
                var nearLeft = left <= grip;
                var nearRight = right <= grip;
                var nearTop = top <= grip;
                var nearBottom = bottom <= grip;
                if (nearTop && nearLeft)
                {
                    message.Result = (IntPtr)HtTopLeft;
                    return;
                }

                if (nearTop && nearRight)
                {
                    message.Result = (IntPtr)HtTopRight;
                    return;
                }

                if (nearBottom && nearLeft)
                {
                    message.Result = (IntPtr)HtBottomLeft;
                    return;
                }

                if (nearBottom && nearRight)
                {
                    message.Result = (IntPtr)HtBottomRight;
                    return;
                }

                if (nearLeft)
                {
                    message.Result = (IntPtr)HtLeft;
                    return;
                }

                if (nearRight)
                {
                    message.Result = (IntPtr)HtRight;
                    return;
                }

                if (nearTop)
                {
                    message.Result = (IntPtr)HtTop;
                    return;
                }

                if (nearBottom)
                {
                    message.Result = (IntPtr)HtBottom;
                    return;
                }
            }

            var client = _form.PointToClient(new Point(screenX, screenY));
            if (client.Y >= 0 && client.Y < _caption.Height && !_caption.ContainsButton(client))
            {
                message.Result = (IntPtr)HtCaption;
                return;
            }

            message.Result = (IntPtr)HtClient;
        }

        public void Constrain(ref Message message)
        {
            var info = Marshal.PtrToStructure<MinMaxInfo>(message.LParam);
            var screen = Screen.FromHandle(_form.Handle);
            var area = screen.WorkingArea;
            var bounds = screen.Bounds;
            info.MaxPosition = new WinPoint { X = area.X - bounds.X, Y = area.Y - bounds.Y };
            info.MaxSize = new WinPoint { X = area.Width, Y = area.Height };
            info.MaxTrack = info.MaxSize;
            var minimum = _form.MinimumSize;
            if (minimum.Width > 0 && minimum.Height > 0)
                info.MinTrack = new WinPoint { X = minimum.Width, Y = minimum.Height };
            Marshal.StructureToPtr(info, message.LParam, false);
            message.Result = IntPtr.Zero;
        }

        public bool Handle(ref Message message)
        {
            switch (message.Msg)
            {
                case WmNcCalcSize when message.WParam != IntPtr.Zero:
                    if (_form.WindowState == FormWindowState.Maximized)
                    {
                        var screen = Screen.FromHandle(_form.Handle);
                        var area = screen.WorkingArea;
                        var parameters = Marshal.PtrToStructure<NcCalcSizeParams>(message.LParam);
                        parameters.Destination = new WinRect { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
                        Marshal.StructureToPtr(parameters, message.LParam, false);
                    }

                    message.Result = IntPtr.Zero;
                    return true;
                case WmNcHitTest:
                    HitTest(ref message);
                    return true;
                case WmGetMinMaxInfo:
                    Constrain(ref message);
                    return true;
                case WmNcActivate:
                    message.Result = (IntPtr)1;
                    return true;
                case WmNcPaint:
                    message.Result = IntPtr.Zero;
                    return true;
                default:
                    return false;
            }
        }
    }

    private sealed class FrameHook : NativeWindow
    {
        private readonly ChromeState _state;

        public FrameHook(ChromeState state) => _state = state;

        public void Assign(IntPtr handle)
        {
            if (Handle != handle)
            {
                if (Handle != IntPtr.Zero)
                    ReleaseHandle();
                AssignHandle(handle);
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0010)
            {
                _state.MarkClosing();
                base.WndProc(ref message);
                _state.ClearClosingIfAlive();
                return;
            }
            if (message.Msg == 0x0002)
            {
                _state.MarkClosing();
                base.WndProc(ref message);
                if (Handle != IntPtr.Zero)
                    ReleaseHandle();
                return;
            }

            if (message.Msg == 0x00A1)
            {
                var hit = unchecked((int)message.WParam.ToInt64());
                if (hit is >= 10 and <= 17)
                {
                    ReleaseCapture();
                    SendMessage(Handle, 0x0112, (IntPtr)(0xF000 + (hit - 9)), IntPtr.Zero);
                    message.Result = IntPtr.Zero;
                    return;
                }
            }

            if (_state.Closing && message.Msg is 0x0083 or 0x0085 or 0x0086)
            {
                message.Result = message.Msg == 0x0086 ? (IntPtr)1 : IntPtr.Zero;
                return;
            }

            if (_state.Handle(ref message))
                return;
            base.WndProc(ref message);
        }
    }

    private sealed class CaptionBar : Control
    {
        private readonly Form _form;
        private readonly CaptionButton _minimize;
        private readonly CaptionButton _maximize;
        private readonly CaptionButton _close;
        private Bitmap? _icon;

        public CaptionBar(Form form)
        {
            _form = form;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Dock = DockStyle.None;
            Anchor = AnchorStyles.None;
            Height = 38;
            BackColor = UiTheme.AppBack;
            TabStop = false;
            _minimize = new CaptionButton(CaptionGlyph.Minimize);
            _maximize = new CaptionButton(CaptionGlyph.Maximize);
            _close = new CaptionButton(CaptionGlyph.Close);
            _minimize.Click += (_, _) => form.WindowState = FormWindowState.Minimized;
            _maximize.Click += (_, _) => Toggle();
            _close.Click += (_, _) => form.Close();
            Controls.AddRange(new Control[] { _minimize, _maximize, _close });
            Resize += (_, _) => LayoutButtons();
        }

        public void SetIcon(Icon? icon)
        {
            _icon?.Dispose();
            _icon = icon == null ? null : icon.ToBitmap();
            Invalidate();
        }

        public void SyncButtons()
        {
            _minimize.Visible = _form.MinimizeBox;
            _maximize.Visible = _form.MaximizeBox;
            _maximize.Glyph = _form.WindowState == FormWindowState.Maximized ? CaptionGlyph.Restore : CaptionGlyph.Maximize;
            LayoutButtons();
        }

        public bool ContainsButton(Point formClient)
        {
            var local = PointToClient(_form.PointToScreen(formClient));
            return GetChildAtPoint(local) is CaptionButton;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(UiTheme.AppBack);
            var x = 12;
            if (_icon != null)
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(_icon, 10, (Height - 16) / 2, 16, 16);
                x = 32;
            }

            TextRenderer.DrawText(g, _form.Text, UiTheme.UiBold, new Rectangle(x, 0, Math.Max(0, Width - x - 160), Height), UiTheme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            using var line = new Pen(UiTheme.Line);
            g.DrawLine(line, 0, Height - 1, Width, Height - 1);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0014)
            {
                message.Result = (IntPtr)1;
                return;
            }

            if (message.Msg == 0x0084)
            {
                var packed = unchecked((int)message.LParam.ToInt64());
                var screen = new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
                if (GetWindowRect(_form.Handle, out var window))
                {
                    var grip = Math.Max(6, (int)Math.Round(6d * _form.DeviceDpi / 96d));
                    var nearEdge = screen.X - window.Left <= grip || window.Right - screen.X <= grip || screen.Y - window.Top <= grip || window.Bottom - screen.Y <= grip;
                    if (nearEdge)
                    {
                        message.Result = (IntPtr)(-1);
                        return;
                    }
                }

                var local = PointToClient(screen);
                message.Result = GetChildAtPoint(local) is CaptionButton ? (IntPtr)1 : (IntPtr)(-1);
                return;
            }

            base.WndProc(ref message);
        }

        private void Toggle()
        {
            _form.WindowState = _form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        private void LayoutButtons()
        {
            var width = Math.Max(46, Height + 8);
            var plan = new (CaptionButton Button, bool Show)[]
            {
                (_close, true),
                (_maximize, _form.MaximizeBox),
                (_minimize, _form.MinimizeBox)
            };
            if (Width < width)
                return;
            var x = Width;
            foreach (var item in plan)
            {
                item.Button.Height = Height;
                item.Button.Width = width;
                item.Button.Visible = item.Show;
                if (!item.Show)
                    continue;
                x -= width;
                item.Button.Location = new Point(x, 0);
            }
        }
    }

    private enum CaptionGlyph
    {
        Minimize,
        Maximize,
        Restore,
        Close
    }

    private sealed class CaptionButton : Control
    {
        private bool _hover;

        public CaptionButton(CaptionGlyph glyph)
        {
            Glyph = glyph;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Size = new Size(46, 38);
            TabStop = false;
            Cursor = Cursors.Hand;
        }

        public CaptionGlyph Glyph { get; set; }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var close = Glyph == CaptionGlyph.Close;
            var back = _hover ? close ? UiTheme.Danger : UiTheme.Hover : UiTheme.AppBack;
            var fore = _hover && close ? Color.White : UiTheme.Text;
            var g = e.Graphics;
            g.Clear(back);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Pen(fore, 1.4f);
            var cx = Width / 2;
            var cy = Height / 2;
            switch (Glyph)
            {
                case CaptionGlyph.Minimize:
                    g.DrawLine(pen, cx - 5, cy, cx + 5, cy);
                    break;
                case CaptionGlyph.Maximize:
                    g.DrawRectangle(pen, cx - 5, cy - 5, 10, 10);
                    break;
                case CaptionGlyph.Restore:
                    g.DrawRectangle(pen, cx - 4, cy - 2, 8, 8);
                    g.DrawLine(pen, cx - 2, cy - 4, cx + 6, cy - 4);
                    g.DrawLine(pen, cx + 6, cy - 4, cx + 6, cy + 4);
                    break;
                default:
                    g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                    g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
                    break;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0014)
            {
                message.Result = (IntPtr)1;
                return;
            }

            if (message.Msg == 0x0084)
            {
                var packed = unchecked((int)message.LParam.ToInt64());
                var screen = new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
                var form = FindForm();
                if (form != null && GetWindowRect(form.Handle, out var window))
                {
                    var grip = Math.Max(6, (int)Math.Round(6d * form.DeviceDpi / 96d));
                    if (screen.X - window.Left <= grip || window.Right - screen.X <= grip || screen.Y - window.Top <= grip || window.Bottom - screen.Y <= grip)
                    {
                        message.Result = (IntPtr)(-1);
                        return;
                    }
                }
            }

            base.WndProc(ref message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NcCalcSizeParams
    {
        public WinRect Destination;
        public WinRect Source;
        public WinRect Client;
        public IntPtr Position;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public WinPoint Reserved;
        public WinPoint MaxSize;
        public WinPoint MaxPosition;
        public WinPoint MinTrack;
        public WinPoint MaxTrack;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OsVersion
    {
        public int dwOSVersionInfoSize;
        public int dwMajorVersion;
        public int dwMinorVersion;
        public int dwBuildNumber;
        public int dwPlatformId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szCSDVersion;
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlGetVersion(ref OsVersion info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out WinRect rect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out WinRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
