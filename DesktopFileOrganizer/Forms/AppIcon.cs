using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DesktopFileOrganizer.Forms;

public enum TrayGlyph
{
    Idle,
    Running,
    Paused,
    Error
}

public static class AppIcon
{
    public static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

#if DFO_TEST_DRIVER
    public static void WriteIco(string path)
    {
        var images = Sizes.Select(Png).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)images.Length);
        var offset = 6 + (16 * images.Length);
        for (var i = 0; i < Sizes.Length; i++)
        {
            var size = Sizes[i];
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(images[i].Length);
            writer.Write(offset);
            offset += images[i].Length;
        }

        foreach (var image in images)
            writer.Write(image);
    }
#endif

#if DFO_TEST_DRIVER
    public static void WritePreviews(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var size in Sizes)
        {
            using var bitmap = DrawBitmap(size, TrayGlyph.Idle);
            bitmap.Save(Path.Combine(directory, size + ".png"), ImageFormat.Png);
        }

        using var sheet = new Bitmap(640, 96, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(sheet))
        {
            graphics.Clear(Color.FromArgb(244, 246, 250));
            var x = 8;
            foreach (var size in Sizes)
            {
                using var bitmap = DrawBitmap(size, TrayGlyph.Idle);
                graphics.DrawImage(bitmap, x, (sheet.Height - size) / 2, size, size);
                x += size + 8;
            }
        }

        sheet.Save(Path.Combine(directory, "sheet.png"), ImageFormat.Png);
    }
#endif

    public static Bitmap DrawBitmap(int size, TrayGlyph glyph)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        Draw(graphics, new Rectangle(0, 0, size, size), glyph);
        return bitmap;
    }

    public static Icon CreateTrayIcon(TrayGlyph glyph)
    {
        using var bitmap = DrawBitmap(32, glyph);
        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public static void Draw(Graphics graphics, Rectangle bounds, TrayGlyph glyph)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.Clear(Color.Transparent);
        if (bounds.Width <= 20)
        {
            DrawSmall(graphics, bounds, glyph);
            return;
        }

        var radius = Math.Max(2, (int)Math.Round(bounds.Width * 0.22));
        using (var plate = RoundedButton.Round(bounds, radius))
        using (var blue = new SolidBrush(Color.FromArgb(37, 99, 235)))
            graphics.FillPath(blue, plate);

        var unit = bounds.Width / 16f;
        using var white = new SolidBrush(Color.White);
        var tab = new RectangleF(bounds.X + unit * 2.3f, bounds.Y + unit * 4.3f, unit * 3.4f, unit * 1.7f);
        var body = new RectangleF(bounds.X + unit * 2.3f, bounds.Y + unit * 5.6f, unit * 6.6f, unit * 5.4f);
        using (var tabPath = RoundedButton.Round(Rectangle.Round(tab), Math.Max(1, (int)unit)))
            graphics.FillPath(white, tabPath);
        using (var bodyPath = RoundedButton.Round(Rectangle.Round(body), Math.Max(1, (int)(unit * 1.1f))))
            graphics.FillPath(white, bodyPath);

        using var check = new Pen(Color.White, Math.Max(1.7f, unit * 1.45f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        var x = bounds.X + unit * 9.1f;
        var y = bounds.Y + unit * 6.6f;
        graphics.DrawLines(check, new[]
        {
            new PointF(x, y + unit * 2.3f),
            new PointF(x + unit * 1.9f, y + unit * 4.3f),
            new PointF(x + unit * 5.1f, y + unit * 0.2f)
        });

        if (glyph == TrayGlyph.Idle)
            return;

        var badge = glyph switch
        {
            TrayGlyph.Running => Color.FromArgb(22, 163, 74),
            TrayGlyph.Paused => Color.FromArgb(217, 119, 6),
            _ => Color.FromArgb(220, 38, 38)
        };
        var dot = Math.Max(4, (int)Math.Round(unit * 4.2f));
        var dotRect = new Rectangle(bounds.Right - dot - (int)unit, bounds.Bottom - dot - (int)unit, dot, dot);
        using var ring = new SolidBrush(Color.White);
        graphics.FillEllipse(ring, dotRect.X - 1, dotRect.Y - 1, dotRect.Width + 2, dotRect.Height + 2);
        using var dotBrush = new SolidBrush(badge);
        graphics.FillEllipse(dotBrush, dotRect);
    }

    private static void DrawSmall(Graphics graphics, Rectangle bounds, TrayGlyph glyph)
    {
        var radius = Math.Max(2, (int)Math.Round(bounds.Width * 0.22));
        using (var plate = RoundedButton.Round(bounds, radius))
        using (var blue = new SolidBrush(Color.FromArgb(37, 99, 235)))
            graphics.FillPath(blue, plate);
        using var white = new SolidBrush(Color.White);
        var scale = bounds.Width / 16f;
        graphics.FillRectangle(white, bounds.X + 2 * scale, bounds.Y + 4 * scale, 4 * scale, 2 * scale);
        graphics.FillRectangle(white, bounds.X + 2 * scale, bounds.Y + 6 * scale, 7 * scale, 6 * scale);
        using var check = new Pen(Color.White, Math.Max(1.4f, scale * 1.6f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        graphics.DrawLines(check, new[]
        {
            new PointF(bounds.X + 9 * scale, bounds.Y + 8 * scale),
            new PointF(bounds.X + 11 * scale, bounds.Y + 11 * scale),
            new PointF(bounds.X + 14 * scale, bounds.Y + 5 * scale)
        });
        if (glyph == TrayGlyph.Idle)
            return;
        var badge = glyph == TrayGlyph.Running ? Color.FromArgb(22, 163, 74) : glyph == TrayGlyph.Paused ? Color.FromArgb(217, 119, 6) : Color.FromArgb(220, 38, 38);
        using var dot = new SolidBrush(badge);
        graphics.FillEllipse(dot, bounds.Right - 5 * scale, bounds.Bottom - 5 * scale, 3.5f * scale, 3.5f * scale);
    }

    private static byte[] Png(int size)
    {
        using var bitmap = DrawBitmap(size, TrayGlyph.Idle);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}
