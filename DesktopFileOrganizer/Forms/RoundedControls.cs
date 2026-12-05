using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Forms;

public static class PaintSurface
{
    public static Color Behind(Control control)
    {
        for (var node = control.Parent; node != null; node = node.Parent)
        {
            if (node.BackColor.A == 255)
                return node.BackColor;
        }

        return UiTheme.AppBack;
    }

    public static int ScaledRadius(Control control, int logical)
    {
        var scaled = Math.Max(1, logical * Math.Max(control.DeviceDpi, 96) / 96);
        var limit = Math.Max(1, Math.Min(Math.Max(control.Width, 1), Math.Max(control.Height, 1)) / 2);
        return Math.Min(scaled, limit);
    }

    public static void FillBehind(Graphics graphics, Control control, Rectangle bounds)
    {
        using var brush = new SolidBrush(Behind(control));
        graphics.FillRectangle(brush, bounds);
    }
}

public enum ButtonTone
{
    Neutral,
    Primary,
    Success,
    Danger
}

public sealed class RoundedButton : Button
{
    private bool _hover;
    private bool _pressed;

    public RoundedButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        FlatAppearance.MouseOverBackColor = Color.Transparent;
        FlatAppearance.MouseDownBackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        Font = UiTheme.Ui;
        MinimumSize = new Size(88, 36);
        Height = 36;
        Padding = new Padding(12, 0, 12, 0);
        UseVisualStyleBackColor = false;
        BackColor = UiTheme.AppBack;
    }

    public void ShowState(bool hover, bool pressed)
    {
        _hover = hover;
        _pressed = pressed;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        PaintSurface.FillBehind(pevent.Graphics, this, ClientRectangle);
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        Invalidate();
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0014)
        {
            message.Result = (IntPtr)1;
            return;
        }

        base.WndProc(ref message);
    }

    private ButtonTone _tone = ButtonTone.Neutral;

    public ButtonTone Tone
    {
        get => _tone;
        set
        {
            if (_tone == value)
                return;
            _tone = value;
            Invalidate();
        }
    }

    public int CornerRadius { get; set; } = 8;

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _pressed = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        PaintSurface.FillBehind(g, this, ClientRectangle);
        var bounds = ClientRectangle;
        bounds.Width -= 1;
        bounds.Height -= 1;
        using var path = Round(bounds, PaintSurface.ScaledRadius(this, CornerRadius));
        var fill = FillColor();
        var border = BorderColor(fill);
        var text = TextColor();
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        using (var pen = new Pen(border))
            g.DrawPath(pen, path);
        if (Focused && Enabled)
        {
            var focus = bounds;
            focus.Inflate(-3, -3);
            using var focusPath = Round(focus, Math.Max(4, CornerRadius - 2));
            using var focusPen = new Pen(Color.FromArgb(120, UiTheme.Primary));
            g.DrawPath(focusPen, focusPath);
        }

        TextRenderer.DrawText(g, Text, Font, ClientRectangle, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        g.Restore(state);
    }

    private Color FillColor()
    {
        if (!Enabled)
            return Color.FromArgb(226, 232, 240);
        var baseColor = Tone switch
        {
            ButtonTone.Primary => UiTheme.Primary,
            ButtonTone.Success => UiTheme.Success,
            ButtonTone.Danger => UiTheme.Danger,
            _ => Color.White
        };
        if (_pressed)
            return ControlPaint.Dark(baseColor, 0.05f);
        if (_hover && Tone == ButtonTone.Neutral)
            return UiTheme.Hover;
        if (_hover)
            return ControlPaint.Light(baseColor, 0.15f);
        return baseColor;
    }

    private Color BorderColor(Color fill)
    {
        if (!Enabled)
            return Color.FromArgb(203, 213, 225);
        return Tone == ButtonTone.Neutral ? UiTheme.Line : fill;
    }

    private Color TextColor()
    {
        if (!Enabled)
            return Color.FromArgb(148, 163, 184);
        return Tone == ButtonTone.Neutral ? UiTheme.Text : Color.White;
    }

    public static GraphicsPath Round(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width < 2 || bounds.Height < 2)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var limit = Math.Max(1, Math.Min(bounds.Width, bounds.Height) / 2);
        var used = Math.Clamp(radius, 1, limit);
        var size = used * 2;
        path.AddArc(bounds.X, bounds.Y, size, size, 180, 90);
        path.AddArc(bounds.Right - size, bounds.Y, size, size, 270, 90);
        path.AddArc(bounds.Right - size, bounds.Bottom - size, size, size, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - size, size, size, 90, 90);
        path.CloseFigure();
        return path;
    }
}

public class RoundedPanel : Panel
{
    public RoundedPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Color.White;
        Padding = new Padding(10, 8, 10, 8);
    }

    public int CornerRadius { get; set; } = 12;

    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            ApplyFill();
        }
    }

    public Color Accent { get; set; } = UiTheme.Primary;

    private bool _selected;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        PaintSurface.FillBehind(g, this, ClientRectangle);
        var bounds = ClientRectangle;
        bounds.Width -= 1;
        bounds.Height -= 1;
        using var path = RoundedButton.Round(bounds, PaintSurface.ScaledRadius(this, CornerRadius));
        var fill = _selected ? UiTheme.Selected : Hovered ? UiTheme.Hover : Color.White;
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        using var pen = new Pen(_selected || Focused ? UiTheme.Primary : UiTheme.Line, Focused ? 2f : 1f);
        g.DrawPath(pen, path);
        g.Restore(state);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0014)
        {
            message.Result = (IntPtr)1;
            return;
        }

        base.WndProc(ref message);
    }

    private void ApplyFill()
    {
        var fill = _selected ? UiTheme.Selected : Hovered ? UiTheme.Hover : Color.White;
        if (BackColor != fill)
            BackColor = fill;
        Invalidate();
    }

    public bool Hovered { get; set; }

    protected override void OnEnter(EventArgs e)
    {
        Invalidate();
        base.OnEnter(e);
    }

    protected override void OnLeave(EventArgs e)
    {
        Invalidate();
        base.OnLeave(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        Hovered = true;
        ApplyFill();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        Hovered = false;
        ApplyFill();
        base.OnMouseLeave(e);
    }
}

public sealed class StatusPill : Label
{
    public StatusPill()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        AutoSize = true;
        Font = UiTheme.Ui;
        ForeColor = UiTheme.Muted;
        Padding = new Padding(10, 4, 10, 4);
        BackColor = Color.FromArgb(241, 245, 249);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        Invalidate();
        base.OnTextChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PaintSurface.FillBehind(g, this, ClientRectangle);
        var bounds = ClientRectangle;
        bounds.Width -= 1;
        bounds.Height -= 1;
        using var path = RoundedButton.Round(bounds, Math.Max(4, bounds.Height / 2));
        using var brush = new SolidBrush(BackColor);
        g.FillPath(brush, path);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        g.Restore(state);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0014)
        {
            message.Result = (IntPtr)1;
            return;
        }

        base.WndProc(ref message);
    }
}

public sealed class ModernToggle : CheckBox
{
    public ModernToggle()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        AutoSize = false;
        Height = 28;
        BackColor = Color.White;
        MinimumSize = new Size(180, 28);
        Cursor = Cursors.Hand;
        Font = UiTheme.Ui;
        ForeColor = UiTheme.Text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PaintSurface.FillBehind(g, this, ClientRectangle);
        var track = new Rectangle(2, (Height - 18) / 2, 36, 18);
        var on = CheckState == CheckState.Checked;
        var mid = CheckState == CheckState.Indeterminate;
        using (var path = RoundedButton.Round(track, 9))
        using (var brush = new SolidBrush(!Enabled ? Color.FromArgb(226, 232, 240) : on ? UiTheme.Primary : mid ? UiTheme.Warning : Color.FromArgb(203, 213, 225)))
            g.FillPath(brush, path);
        var knobX = on ? track.Right - 16 : mid ? track.X + 11 : track.X + 2;
        using (var knob = new SolidBrush(Color.White))
            g.FillEllipse(knob, knobX, track.Y + 2, 14, 14);
        var textRect = new Rectangle(46, 0, Math.Max(0, Width - 46), Height);
        TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? ForeColor : UiTheme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        g.Restore(state);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0014)
        {
            message.Result = (IntPtr)1;
            return;
        }

        base.WndProc(ref message);
    }

    protected override bool ShowFocusCues => false;
}

public sealed class RoundedHost : Panel
{
    private bool _focused;
    private ComboSurface? _surface;
    private FlatEdge? _flat;

    private sealed class FlatEdge : NativeWindow
    {
        public FlatEdge(Control control)
        {
            if (control.IsHandleCreated)
                AssignHandle(control.Handle);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0085)
            {
                message.Result = IntPtr.Zero;
                return;
            }

            base.WndProc(ref message);
        }
    }

    public RoundedHost()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Height = 36;
        BackColor = Color.White;
        Padding = new Padding(8, 6, 8, 6);
        Margin = new Padding(0, 2, 8, 0);
    }

    public bool ShowSearchIcon { get; set; }

    public int CornerRadius { get; set; } = 8;

    public void Place(Control child)
    {
        child.Dock = DockStyle.Fill;
        child.Margin = Padding.Empty;
        if (child is TextBox box)
        {
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Color.White;
            box.HandleCreated += (_, _) => ApplyCue(box);
            box.VisibleChanged += (_, _) => ApplyCue(box);
            box.TextChanged += (_, _) =>
            {
                if (box.TextLength == 0)
                    ApplyCue(box);
            };
            box.Leave += (_, _) => ApplyCue(box);
        }

        if (child is ComboBox combo)
        {
            combo.FlatStyle = FlatStyle.Flat;
            combo.BackColor = Color.White;
            combo.ForeColor = UiTheme.Text;
            _surface = new ComboSurface(combo);
        }

        if (child is NumericUpDown number)
        {
            number.BorderStyle = BorderStyle.None;
            number.BackColor = Color.White;
            number.HandleCreated += (_, _) => _flat ??= new FlatEdge(number);
        }

        child.Enter += (_, _) => { _focused = true; Invalidate(); };
        child.Leave += (_, _) => { _focused = false; Invalidate(); };
        Controls.Add(child);
        if (ShowSearchIcon)
            Padding = new Padding(28, 7, 8, 6);
    }

    private static void ApplyCue(TextBox box)
    {
        if (!box.IsHandleCreated || string.IsNullOrEmpty(box.PlaceholderText))
            return;
        SendCue(box.Handle, 0x1501, IntPtr.Zero, box.PlaceholderText);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendCue(IntPtr hwnd, int message, IntPtr wParam, string text);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PaintSurface.FillBehind(g, this, ClientRectangle);
        var bounds = ClientRectangle;
        bounds.Width -= 1;
        bounds.Height -= 1;
        using var path = RoundedButton.Round(bounds, PaintSurface.ScaledRadius(this, CornerRadius));
        using (var brush = new SolidBrush(Color.White))
            g.FillPath(brush, path);
        using var pen = new Pen(_focused ? UiTheme.Primary : UiTheme.Line);
        g.DrawPath(pen, path);
        if (ShowSearchIcon)
        {
            var y = bounds.Y + bounds.Height / 2;
            using var icon = new Pen(UiTheme.Muted, 1.4f);
            g.DrawEllipse(icon, 10, y - 5, 8, 8);
            g.DrawLine(icon, 17, y + 2, 21, y + 6);
        }

        g.Restore(state);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0014)
        {
            message.Result = (IntPtr)1;
            return;
        }

        base.WndProc(ref message);
    }

    private sealed class ComboSurface : NativeWindow
    {
        private readonly ComboBox _box;

        public ComboSurface(ComboBox box)
        {
            _box = box;
            box.HandleCreated += (_, _) => Assign();
            box.HandleDestroyed += (_, _) =>
            {
                if (Handle != IntPtr.Zero)
                    ReleaseHandle();
            };
            if (box.IsHandleCreated)
                Assign();
        }

        private void Assign()
        {
            if (Handle == _box.Handle)
                return;
            if (Handle != IntPtr.Zero)
                ReleaseHandle();
            AssignHandle(_box.Handle);
            _box.BackColor = Color.White;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x000F && !_box.IsDisposed && _box.DropDownStyle == ComboBoxStyle.DropDownList)
            {
                var paint = new PaintInfo { reserved = new byte[32] };
                var dc = BeginPaint(_box.Handle, ref paint);
                try
                {
                    using var graphics = Graphics.FromHdc(dc);
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.Clear(_box.Enabled ? Color.White : Color.FromArgb(241, 245, 249));
                    var text = _box.SelectedIndex >= 0 ? _box.GetItemText(_box.SelectedItem) : _box.Text;
                    var button = 22;
                    TextRenderer.DrawText(graphics, text, _box.Font, new Rectangle(4, 0, Math.Max(0, _box.ClientSize.Width - button - 6), _box.ClientSize.Height), _box.Enabled ? UiTheme.Text : UiTheme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    var midX = _box.ClientSize.Width - 12;
                    var midY = _box.ClientSize.Height / 2;
                    using var pen = new Pen(_box.Enabled ? UiTheme.Muted : Color.FromArgb(203, 213, 225), 1.6f);
                    graphics.DrawLines(pen, new[]
                    {
                        new Point(midX - 4, midY - 2),
                        new Point(midX, midY + 2),
                        new Point(midX + 4, midY - 2)
                    });
                }
                finally
                {
                    EndPaint(_box.Handle, ref paint);
                }

                message.Result = IntPtr.Zero;
                return;
            }

            if (message.Msg == 0x0014)
            {
                message.Result = (IntPtr)1;
                return;
            }

            base.WndProc(ref message);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PaintInfo
        {
            public IntPtr hdc;
            public int erase;
            public int left;
            public int top;
            public int right;
            public int bottom;
            public int restore;
            public int update;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] reserved;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr BeginPaint(IntPtr hwnd, ref PaintInfo paint);

        [DllImport("user32.dll")]
        private static extern bool EndPaint(IntPtr hwnd, ref PaintInfo paint);
    }
}

public static class FileGlyphs
{
    private static readonly Dictionary<string, Bitmap> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap For(FileMoveItem item)
    {
        var key = item.Kind == ItemKind.Directory ? "dir" : ExtensionKey(item.Extension);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var found))
                return found;
            var created = Draw(key);
            Cache[key] = created;
            return created;
        }
    }

    private static string ExtensionKey(string extension)
    {
        var ext = extension.StartsWith('.') ? extension : "." + extension;
        return ext.ToLowerInvariant() switch
        {
            ".lnk" => "link",
            ".exe" or ".msi" or ".bat" or ".cmd" => "app",
            ".pdf" => "pdf",
            ".xls" or ".xlsx" or ".csv" => "sheet",
            ".doc" or ".docx" => "doc",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" => "image",
            ".zip" or ".rar" or ".7z" => "zip",
            _ => "file"
        };
    }

    private static Bitmap Draw(string key)
    {
        var bmp = new Bitmap(18, 18);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        var color = key switch
        {
            "dir" => Color.FromArgb(217, 119, 6),
            "pdf" => Color.FromArgb(220, 38, 38),
            "sheet" => Color.FromArgb(22, 163, 74),
            "doc" => Color.FromArgb(37, 99, 235),
            "image" => Color.FromArgb(124, 58, 237),
            "zip" => Color.FromArgb(234, 88, 12),
            "link" => Color.FromArgb(100, 116, 139),
            "app" => Color.FromArgb(15, 118, 110),
            _ => Color.FromArgb(100, 116, 139)
        };
        using var brush = new SolidBrush(color);
        if (key == "dir")
        {
            using var tab = RoundedButton.Round(new Rectangle(1, 3, 7, 4), 1);
            using var body = RoundedButton.Round(new Rectangle(1, 6, 16, 10), 2);
            g.FillPath(brush, tab);
            g.FillPath(brush, body);
        }
        else
        {
            using var page = RoundedButton.Round(new Rectangle(3, 1, 11, 16), 2);
            g.FillPath(brush, page);
            using var mark = new SolidBrush(Color.White);
            g.FillRectangle(mark, 6, 5, 6, 1);
            g.FillRectangle(mark, 6, 8, 6, 1);
            g.FillRectangle(mark, 6, 11, 5, 1);
        }

        return bmp;
    }
}
