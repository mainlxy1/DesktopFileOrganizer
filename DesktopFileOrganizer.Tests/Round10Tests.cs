using System.Drawing;
using DesktopFileOrganizer.Forms;

namespace DesktopFileOrganizer.Tests;

public class Round10Tests
{
    [Fact]
    public void T163_rounded_button_corners_match_parent_surface()
    {
        Evidence.Check("T163", "圆角按钮在白、浅灰、浅蓝背景上的四角与父背景一致", "四角不是黑色或白色矩形残影", () =>
        {
            string text = string.Empty;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new Form { ClientSize = new Size(420, 80), BackColor = Color.Magenta, ShowInTaskbar = false };
                    var surfaces = new[] { Color.White, ColorTranslator.FromHtml("#F4F6FA"), ColorTranslator.FromHtml("#EFF6FF") };
                    var buttons = new List<RoundedButton>();
                    for (var i = 0; i < surfaces.Length; i++)
                    {
                        var panel = new Panel { Bounds = new Rectangle(8 + i * 130, 8, 120, 60), BackColor = surfaces[i] };
                        var button = new RoundedButton { Text = "按钮", Bounds = new Rectangle(12, 12, 96, 36), Tone = i == 1 ? ButtonTone.Primary : ButtonTone.Neutral };
                        panel.Controls.Add(button);
                        form.Controls.Add(panel);
                        buttons.Add(button);
                    }

                    form.Show();
                    Application.DoEvents();
                    foreach (var button in buttons)
                    {
                        using var bitmap = new Bitmap(button.Width, button.Height);
                        button.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        var parent = PaintSurface.Behind(button);
                        foreach (var point in new[] { new Point(1, 1), new Point(bitmap.Width - 2, 1), new Point(1, bitmap.Height - 2), new Point(bitmap.Width - 2, bitmap.Height - 2) })
                        {
                            var pixel = bitmap.GetPixel(point.X, point.Y);
                            Assert.True(pixel.R + pixel.G + pixel.B > 40, point + " " + pixel);
                            Assert.True(Close(pixel, parent), point + " " + pixel + " parent " + parent);
                        }
                    }

                    form.Close();
                    text = "三个背景上的按钮四角都贴近父背景";
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(20000));
            if (failure != null)
                throw failure;
            return text;
        });
    }

    [Fact]
    public void T164_window_has_no_classic_nonclient_frame()
    {
        Evidence.Check("T164", "自定义窗体去掉厚非客户区", "客户区与窗口外框相差不超过 2 像素", () =>
        {
            string text = string.Empty;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(60, 60, 640, 420), Text = "框架验收" };
                    WindowChrome.Attach(form, 12);
                    form.Show();
                    Application.DoEvents();
                    Assert.True(WindowChrome.NonClientFrameRemoved(form));
                    if (!WindowChrome.UsesNativeCorners)
                    {
                        Assert.NotNull(form.Region);
                        Assert.False(form.Region!.IsVisible(0, 0));
                    }

                    form.Close();
                    text = "窗口外框不再保留经典非客户区厚度";
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(20000));
            if (failure != null)
                throw failure;
            return text;
        });
    }

    [Fact]
    public void T165_history_labels_keep_partial_state_visible()
    {
        Evidence.Check("T165", "历史状态显示为中文且保留部分完成", "PartialComplete 显示为部分完成，Manual 显示为手动整理", () =>
        {
            Assert.Equal(L.BatchState("PartialComplete"), HistoryLabels.State("PartialComplete"));
            Assert.Equal(L.BatchState("Completed"), HistoryLabels.State("Completed"));
            Assert.Equal(L.BatchState("CancelledPartial"), HistoryLabels.State("CancelledPartial"));
            Assert.Equal(L.Mode("Manual"), HistoryLabels.Mode("Manual"));
            Assert.Equal(L.Mode("Auto"), HistoryLabels.Mode("Auto"));
            return "历史显示层已中文化，不改原始记录";
        });
    }

    private static bool Close(Color left, Color right)
    {
        return Math.Abs(left.R - right.R) <= 36 && Math.Abs(left.G - right.G) <= 36 && Math.Abs(left.B - right.B) <= 36;
    }
}
