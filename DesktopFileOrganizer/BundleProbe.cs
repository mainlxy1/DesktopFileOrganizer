using System.Globalization;
using System.Resources;

namespace DesktopFileOrganizer;

internal static class BundleProbe
{
    public static int Run()
    {
        var manager = new ResourceManager("DesktopFileOrganizer.Strings.Strings", typeof(L).Assembly);
        var english = manager.GetString("Attention.Title", CultureInfo.GetCultureInfo("en"));
        var chinese = manager.GetString("Attention.Title", CultureInfo.GetCultureInfo("zh-Hans"));
        if (string.IsNullOrEmpty(english) || string.IsNullOrEmpty(chinese) || string.Equals(english, chinese, StringComparison.Ordinal))
            return 5;
        if (!chinese.Any(character => character > 127))
            return 5;

        using var stream = typeof(BundleProbe).Assembly.GetManifestResourceStream("DesktopFileOrganizer.app.ico");
        if (stream == null || stream.Length < 32)
            return 6;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        copy.Position = 0;
        using var icon = new Icon(copy);
        if (icon.Width < 16 || icon.Height < 16)
            return 6;

        Console.WriteLine("bundle resources=zh-Hans icon=" + icon.Width + "x" + icon.Height + " bytes=" + stream.Length);
        return 0;
    }
}
