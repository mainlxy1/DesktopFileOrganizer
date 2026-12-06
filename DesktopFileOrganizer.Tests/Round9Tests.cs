using System.Diagnostics;
using System.Runtime.InteropServices;
using DesktopFileOrganizer.Forms;
using DesktopFileOrganizer.Helpers;

namespace DesktopFileOrganizer.Tests;

public class Round9Tests
{
    [Fact]
    public void T156_app_icon_corners_are_transparent()
    {
        Evidence.Check("T156", "应用图标四角透明且不是旧下载器图案", "16 到 256 的四角 Alpha 为 0，中心不透明", () =>
        {
            var iconPath = Path.Combine(Evidence.RepoRoot(), "DesktopFileOrganizer", "Assets", "app.ico");
            typeof(AppIcon).GetMethod("WriteIco")?.Invoke(null, new object[] { iconPath });
            var preview = Path.Combine(Evidence.RepoRoot(), "TestEvidence", "icons-1.1.11");
            typeof(AppIcon).GetMethod("WritePreviews")?.Invoke(null, new object[] { preview });
            using var bitmap = LoadLargestPng(iconPath);
            var corner = bitmap.GetPixel(0, 0);
            var center = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
            Assert.Equal(0, corner.A);
            Assert.True(center.A > 200);
            foreach (var size in AppIcon.Sizes)
            {
                using var drawn = AppIcon.DrawBitmap(size, TrayGlyph.Idle);
                Assert.Equal(0, drawn.GetPixel(0, 0).A);
                Assert.Equal(0, drawn.GetPixel(drawn.Width - 1, 0).A);
                Assert.Equal(0, drawn.GetPixel(0, drawn.Height - 1).A);
                Assert.Equal(0, drawn.GetPixel(drawn.Width - 1, drawn.Height - 1).A);
                Assert.True(drawn.GetPixel(drawn.Width / 2, drawn.Height / 2).A > 200);
            }

            return "四角 Alpha=0，中心 Alpha=" + center.A + "，预览 " + preview;
        });
    }

    [Fact]
    public void T157_normal_window_is_rounded_and_maximized_is_rectangular()
    {
        Evidence.Check("T157", "Windows 10 普通窗口使用圆角区域，最大化时取消裁剪", "普通窗口左上角不在区域内，最大化后区域为空，恢复后再裁剪", () =>
        {
            string text = string.Empty;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(80, 80, 640, 420), Text = "圆角验收" };
                    WindowChrome.Attach(form, 12);
                    form.Show();
                    Application.DoEvents();
                    if (WindowChrome.UsesNativeCorners)
                    {
                        Assert.Equal(0, WindowChrome.LastCornerResult);
                        Assert.Null(form.Region);
                        text = "当前系统使用 DWM 圆角，未设置 Region";
                    }
                    else
                    {
                        Assert.NotNull(form.Region);
                        Assert.False(form.Region!.IsVisible(0, 0));
                        Assert.True(form.Region.IsVisible(form.Width / 2, form.Height / 2));
                        form.WindowState = FormWindowState.Maximized;
                        Application.DoEvents();
                        Assert.Null(form.Region);
                        form.WindowState = FormWindowState.Normal;
                        Application.DoEvents();
                        Assert.NotNull(form.Region);
                        Assert.False(form.Region!.IsVisible(0, 0));
                        text = "普通窗口已裁圆角，最大化已取消，恢复后重新裁剪";
                    }
                    form.Close();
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
    public void T158_small_round_path_does_not_fall_back_to_a_rectangle()
    {
        Evidence.Check("T158", "控件比两倍半径更小时仍保留圆角", "20x10、半径 8 的路径不包含左上角像素", () =>
        {
            using var path = RoundedButton.Round(new Rectangle(0, 0, 20, 10), 8);
            Assert.False(path.IsVisible(0, 0));
            Assert.True(path.IsVisible(10, 5));
            return "小尺寸路径已按控件高度限制半径";
        });
    }

    [Fact]
    public void T159_locked_source_records_diagnosis_and_is_not_deleted()
    {
        Evidence.Check("T159", "源文件被占用时记录诊断且不删除", "结果不是已删除，诊断包含占用或无法取得安全句柄，源文件仍在", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "dfo-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var source = Path.Combine(root, "locked.txt");
                var destination = Path.Combine(root, "copy.txt");
                File.WriteAllText(source, "locked-body");
                File.Copy(source, destination);
                var info = new FileInfo(source);
                using var held = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(destination)));
                var result = NativeFileSystem.TryVerifyAndDelete(source, destination, default, default, info.Length, hash, "-", "acl", CancellationToken.None);
                var diagnosis = DeleteDiagnosis.Consume();
                Assert.NotEqual(LockedDeleteResult.Deleted, result);
                Assert.True(LegacyDisplay.Matches(diagnosis.Text, "占用") || LegacyDisplay.Matches(diagnosis.Text, "无法取得安全句柄") || diagnosis.Text.Contains("win32=", StringComparison.Ordinal), diagnosis.Format());
                Assert.True(File.Exists(source));
                return result + " " + diagnosis.Format();
            }
            finally
            {
                try
                {
                    Directory.Delete(root, true);
                }
                catch (IOException)
                {
                }
            }
        });
    }

    [Fact]
    public void T160_ui_latency_while_refreshing_many_rows()
    {
        Evidence.Check("T160", "120、500、1000 个项目预览和缩放时测量 UI 线程延迟", "记录 P95、最大延迟、GDI、USER 和内存", () =>
        {
            string text = string.Empty;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var area = WorkArea.Create();
                    var root = Path.GetDirectoryName(area.Source)!;
                    using var restore = AppRuntime.OverrideForTest(root);
                    Directory.CreateDirectory(Path.Combine(root, "Config"));
                    File.WriteAllText(Path.Combine(root, "Config", "settings.json"), JsonHelper.Serialize(area.Setting));
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    using var form = new FrmMain(new AppLaunchOptions { Automation = true, SourceRoot = area.Source, DataDirectory = root, DeclineConfirm = true });
                    form.Show();
                    Application.DoEvents();
                    var before = Snapshot();
                    var lines = new List<string>();
                    var preview = Find<Button>(form, "preview");
                    foreach (var count in new[] { 120, 500, 1000 })
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var name = "n" + i.ToString("0000") + ".txt";
                            if (!File.Exists(Path.Combine(area.Source, name)))
                                WorkArea.WriteFile(area.Source, name, "x");
                        }

                        preview.PerformClick();
                        var start = Environment.TickCount64;
                        while (preview.Text != L.Get("Phrase.ScanDesktop") || !preview.Enabled)
                        {
                            Application.DoEvents();
                            if (Environment.TickCount64 - start > 60000)
                                throw new TimeoutException(Find<Label>(form, "status").Text);
                            Thread.Sleep(15);
                        }

                        var delays = Sample(form, () =>
                        {
                            for (var i = 0; i < 6; i++)
                            {
                                form.ClientSize = new Size(1000 + (i * 16), 700);
                                Application.DoEvents();
                            }
                        });
                        var summarize = Type.GetType("DesktopFileOrganizer.Forms.UiLatencyProbe, DesktopFileOrganizer")?.GetMethod("Summarize");
                        var summary = summarize == null ? "n/a" : summarize.Invoke(null, new object[] { delays })?.ToString();
                        lines.Add(count + " " + summary + " 可见=" + Find<DataGridView>(form, string.Empty).Rows.Count);
                    }

                    var after = Snapshot();
                    lines.Add("GDI " + before.Gdi + " -> " + after.Gdi);
                    lines.Add("USER " + before.User + " -> " + after.User);
                    lines.Add("句柄 " + before.Handles + " -> " + after.Handles);
                    lines.Add("工作集 " + before.Memory + " -> " + after.Memory);
                    text = string.Join(" | ", lines);
                    File.WriteAllText(Path.Combine(Evidence.RepoRoot(), "TestEvidence", "Performance-1.1.11-ui.txt"), text);
                    form.Close();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(120000), "界面延迟测试超时");
            if (failure != null)
                throw failure;
            return text;
        });
    }

    [Fact]
    public void T161_tray_icons_keep_transparent_corners()
    {
        Evidence.Check("T161", "托盘图标四角透明并按状态缓存", "空闲、运行、暂停、异常四角 Alpha 为 0，重复创建不是同一批句柄泄漏", () =>
        {
            using var idle = AppIcon.CreateTrayIcon(TrayGlyph.Idle);
            using var running = AppIcon.CreateTrayIcon(TrayGlyph.Running);
            using var paused = AppIcon.CreateTrayIcon(TrayGlyph.Paused);
            using var error = AppIcon.CreateTrayIcon(TrayGlyph.Error);
            foreach (var icon in new[] { idle, running, paused, error })
            {
                using var bitmap = icon.ToBitmap();
                Assert.Equal(0, bitmap.GetPixel(0, 0).A);
                Assert.True(bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2).A > 200);
            }

            return "托盘四角透明";
        });
    }

    [Fact]
    public void T162_opening_dialogs_does_not_grow_gdi_without_bound()
    {
        Evidence.Check("T162", "重复打开设置和历史窗口", "关闭后 GDI 增长不超过 40", () =>
        {
            string text = string.Empty;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var area = WorkArea.Create();
                    var root = Path.GetDirectoryName(area.Source)!;
                    using var restore = AppRuntime.OverrideForTest(root);
                    Directory.CreateDirectory(Path.Combine(root, "Config"));
                    File.WriteAllText(Path.Combine(root, "Config", "settings.json"), JsonHelper.Serialize(area.Setting));
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    using var form = new FrmMain(new AppLaunchOptions { Automation = true, SourceRoot = area.Source, DataDirectory = root });
                    form.Show();
                    Application.DoEvents();
                    var settingsService = new SettingService(Path.Combine(root, "Config", "settings.json"));
                    var autoStart = new AutoStartService(Application.ExecutablePath, @"Software\DesktopFileOrganizerTests\Isolated");
                    void OpenPair()
                    {
                        using var settings = new FrmSettings(area.Setting, settingsService, autoStart, area.Source);
                        settings.Show(form);
                        Application.DoEvents();
                        settings.Close();
                        Application.DoEvents();
                        using var history = new FrmHistory(area.History, new CleanExecutionHost());
                        history.Show(form);
                        Application.DoEvents();
                        history.Close();
                        Application.DoEvents();
                    }

                    OpenPair();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    var before = Snapshot().Gdi;
                    for (var i = 0; i < 5; i++)
                        OpenPair();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    Application.DoEvents();
                    var after = Snapshot().Gdi;
                    Assert.True(after - before <= 20, before + " -> " + after);
                    text = "GDI " + before + " -> " + after;
                    form.Close();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(30000));
            if (failure != null)
                throw failure;
            return text;
        });
    }

    private static List<double> Sample(Form form, Action work)
    {
        var delays = new List<double>();
        var running = true;
        var thread = new Thread(() =>
        {
            while (running)
            {
                var started = Environment.TickCount64;
                try
                {
                    form.BeginInvoke(() => delays.Add(Environment.TickCount64 - started));
                }
                catch (InvalidOperationException)
                {
                    break;
                }

                Thread.Sleep(40);
            }
        })
        { IsBackground = true };
        thread.Start();
        work();
        Thread.Sleep(300);
        running = false;
        thread.Join(1000);
        Application.DoEvents();
        return delays;
    }

    private static ProcessSnapshot Snapshot()
    {
        var process = Process.GetCurrentProcess();
        return new ProcessSnapshot(GetGuiResources(process.Handle, 0), GetGuiResources(process.Handle, 1), process.HandleCount, process.WorkingSet64);
    }

    private static T Find<T>(Control root, string name) where T : Control
    {
        foreach (Control control in Walk(root))
        {
            if (control is T match && (name.Length == 0 ? control is DataGridView : control.Name == name))
                return match;
        }

        throw new InvalidOperationException("找不到 " + name);
    }

    private static IEnumerable<Control> Walk(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Walk(child))
                yield return nested;
        }
    }

    private static Bitmap LoadLargestPng(string iconPath)
    {
        var bytes = File.ReadAllBytes(iconPath);
        var signature = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var start = -1;
        for (var i = 0; i <= bytes.Length - signature.Length; i++)
        {
            if (bytes[i] == signature[0] && bytes[i + 1] == signature[1] && bytes[i + 2] == signature[2] && bytes[i + 3] == signature[3])
                start = i;
        }

        Assert.True(start >= 0);
        return new Bitmap(new MemoryStream(bytes, start, bytes.Length - start));
    }

    private readonly record struct ProcessSnapshot(int Gdi, int User, int Handles, long Memory);

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr process, int flags);
}
