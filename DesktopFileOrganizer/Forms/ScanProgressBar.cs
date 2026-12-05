using System.Drawing.Drawing2D;

namespace DesktopFileOrganizer.Forms;

/// <summary>
/// 扫描进度条。总数未知时只绘制滑动色块，不给出百分比；总数已知后按项目数填充。
/// 滑动由控件自己重绘，不改变 Value，也不使用会卡死界面的系统走马灯。
/// </summary>
public sealed class ScanProgressBar : Control
{
    private readonly System.Windows.Forms.Timer _slide = new() { Interval = 40 };
    private bool _indeterminate = true;
    private int _maximum = 100;
    private int _value;

    public ScanProgressBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 10;
        _slide.Tick += (_, _) =>
        {
            if (_indeterminate && Visible)
                Invalidate();
        };
    }

    public bool Indeterminate
    {
        get => _indeterminate;
        set
        {
            _indeterminate = value;
            _slide.Enabled = value && Visible && IsHandleCreated;
            Invalidate();
        }
    }

    public int Maximum
    {
        get => _maximum;
        set
        {
            _maximum = Math.Max(value, 1);
            if (_value > _maximum)
                _value = _maximum;
            if (!_indeterminate)
                Invalidate();
        }
    }

    public int Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, 0, _maximum);
            if (!_indeterminate)
                Invalidate();
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _slide.Enabled = _indeterminate && Visible;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _slide.Enabled = _indeterminate && Visible && IsHandleCreated;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _slide.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var bounds = ClientRectangle;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        var graphics = e.Graphics;
        var saved = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        PaintSurface.FillBehind(graphics, this, bounds);
        var track = bounds;
        track.Width -= 1;
        track.Height -= 1;
        using var trackPath = RoundedButton.Round(track, Math.Max(2, track.Height / 2));
        using (var trackBrush = new SolidBrush(Color.FromArgb(226, 232, 240)))
            graphics.FillPath(trackBrush, trackPath);
        if (_indeterminate || _maximum <= 0)
        {
            var chunk = Math.Max(24, bounds.Width / 5);
            var span = bounds.Width + chunk;
            var x = (int)(Environment.TickCount64 / 12 % span) - chunk;
            graphics.SetClip(trackPath);
            using var brush = new SolidBrush(Color.FromArgb(37, 99, 235));
            graphics.FillRectangle(brush, x, 0, chunk, bounds.Height);
            graphics.Restore(saved);
            return;
        }

        var width = (int)Math.Round(bounds.Width * (_value / (double)_maximum));
        if (width <= 1)
        {
            graphics.Restore(saved);
            return;
        }
        var fillBounds = track;
        fillBounds.Width = Math.Min(width, track.Width);
        using var fillPath = RoundedButton.Round(fillBounds, Math.Max(2, fillBounds.Height / 2));
        using var fill = new SolidBrush(Color.FromArgb(37, 99, 235));
        graphics.FillPath(fill, fillPath);
        graphics.Restore(saved);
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
