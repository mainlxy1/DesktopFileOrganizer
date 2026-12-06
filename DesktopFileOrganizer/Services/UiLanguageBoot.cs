using System.Globalization;
using System.Text.Json;

namespace DesktopFileOrganizer;

public static class UiLanguageBoot
{
    public static void Apply(string[] args)
    {
        var raw = ReadRaw(args);
#if DFO_TEST_DRIVER
        if (string.IsNullOrWhiteSpace(raw))
        {
            var forced = Environment.GetEnvironmentVariable("DFO_TEST_CULTURE");
            if (!string.IsNullOrWhiteSpace(forced))
                raw = forced;
        }
#endif
        var culture = ToCulture(raw);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static CultureInfo ToCulture(string? value)
    {
        var choice = (value ?? string.Empty).Trim();
        if (choice.Equals("en", StringComparison.OrdinalIgnoreCase))
            return CultureInfo.GetCultureInfo("en");
        if (choice.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase))
            return CultureInfo.GetCultureInfo("zh-Hans");
        var windows = CultureInfo.CurrentUICulture;
        if (windows.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return CultureInfo.GetCultureInfo("zh-Hans");
        return CultureInfo.GetCultureInfo("en");
    }

    public static string EffectiveName()
    {
        return CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "zh-Hans"
            : "en";
    }

    private static string ReadRaw(string[] args)
    {
        var path = ConfigPath(args);
        if (path == null || !File.Exists(path))
            return string.Empty;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("UiLanguage", out var property) && property.ValueKind == JsonValueKind.String)
                return property.GetString() ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return string.Empty;
        }

        return string.Empty;
    }

    private static string? ConfigPath(string[] args)
    {
        string? data = null;
        string? config = null;
        var isolated = false;
        foreach (var arg in args)
        {
            if (arg.Equals("--probe-instance", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--automation", StringComparison.OrdinalIgnoreCase))
                isolated = true;
            else if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                isolated = true;
                data = arg["--data-dir=".Length..];
            }
            else if (arg.StartsWith("--config-dir=", StringComparison.OrdinalIgnoreCase))
            {
                isolated = true;
                config = arg["--config-dir=".Length..];
            }
        }

        if (!string.IsNullOrWhiteSpace(data) && Path.IsPathFullyQualified(data))
            return Path.Combine(Path.GetFullPath(data), "Config", "settings.json");
        if (!string.IsNullOrWhiteSpace(config) && Path.IsPathFullyQualified(config))
            return Path.Combine(Path.GetFullPath(config), "settings.json");
        if (isolated)
            return null;

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopFileOrganizer");
        return Path.Combine(root, "Config", "settings.json");
    }
}
