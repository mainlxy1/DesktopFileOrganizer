using System.Globalization;
using System.Resources;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer;

public static class L
{
    private static readonly ResourceManager Resources = new("DesktopFileOrganizer.Strings.Strings", typeof(L).Assembly);

    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
            return string.Empty;
        return Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;
    }

    public static string Format(string key, params object?[] args)
    {
        var template = Get(key);
        return string.Format(CultureInfo.CurrentUICulture, template, args);
    }

    public static string Count(int count, string oneKey, string manyKey)
        => Format(count == 1 ? oneKey : manyKey, count);

    public static string JoinList(IEnumerable<string>? parts)
    {
        var items = new List<string>();
        if (parts != null)
        {
            foreach (var part in parts)
            {
                if (!string.IsNullOrEmpty(part))
                    items.Add(part);
            }
        }

        if (items.Count == 0)
            return string.Empty;
        var text = items[0];
        for (var index = 1; index < items.Count; index++)
            text = Format("List.Append", text, items[index]);
        return text;
    }

    public static string Status(ItemStatus status) => Get("Status." + status);

    public static string Kind(ItemKind kind) => Get("Kind." + kind);

    public static string Category(string? categoryKey)
    {
        if (string.IsNullOrWhiteSpace(categoryKey))
            return string.Empty;
        var value = Resources.GetString("Category." + categoryKey, CultureInfo.CurrentUICulture);
        return string.IsNullOrEmpty(value) ? categoryKey : value;
    }

    public static string Segment(string? categoryKey) => SegmentValidator.Resolve(categoryKey);

    internal static string SegmentRaw(string? categoryKey)
    {
        if (string.IsNullOrWhiteSpace(categoryKey))
            return string.Empty;
        return Resources.GetString("Segment." + categoryKey, CultureInfo.CurrentUICulture) ?? string.Empty;
    }

    public static string BatchState(string? code)
    {
        if (string.IsNullOrEmpty(code))
            return Get("Batch.Empty");
        var value = Resources.GetString("Batch." + code, CultureInfo.CurrentUICulture);
        return string.IsNullOrEmpty(value) ? code : value;
    }

    public static string Mode(string? code)
    {
        if (string.IsNullOrEmpty(code))
            return Get("Mode.Empty");
        if (string.Equals(code, LegacyHistoryTokens.LegacyMode, StringComparison.Ordinal))
            code = "Legacy";
        var value = Resources.GetString("Mode." + code, CultureInfo.CurrentUICulture);
        return string.IsNullOrEmpty(value) ? code : value;
    }

    public static string Cleanup(string? cleanupCode)
    {
        if (string.IsNullOrWhiteSpace(cleanupCode))
            return string.Empty;
        var value = Resources.GetString("Cleanup." + cleanupCode, CultureInfo.CurrentUICulture);
        return string.IsNullOrEmpty(value) ? cleanupCode : value;
    }

    public static string Stage(MoveStage stage) => Get("Stage." + stage);

    public static string Phase(ScanPhase phase) => Get("Phase." + phase);

    public static string Rule(ProtectionRule rule) => Get("Rule." + rule);

    public static IReadOnlyList<string> DefaultWhitelist()
    {
        return new[] { Get("Whitelist.Default1"), Get("Whitelist.Default2") };
    }
}
