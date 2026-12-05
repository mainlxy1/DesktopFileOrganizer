using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer;

public static class SegmentValidator
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static bool IsValid(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return false;
        if (segment.EndsWith('.') || segment.EndsWith(' '))
            return false;
        if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        var stem = segment;
        var dot = stem.IndexOf('.');
        if (dot >= 0)
            stem = stem[..dot];
        return !Reserved.Contains(stem);
    }

    public static string Resolve(string? categoryKey)
    {
        if (string.IsNullOrWhiteSpace(categoryKey))
            return CategoryKey.Other;
        var raw = L.SegmentRaw(categoryKey);
        if (!IsValid(raw) || !Unique(categoryKey, raw))
            return categoryKey;
        return raw;
    }

    public static string Fingerprint()
    {
        return string.Join("|", CategoryKey.All.Select(key => key + "=" + Resolve(key)));
    }

    private static bool Unique(string categoryKey, string raw)
    {
        foreach (var other in CategoryKey.All)
        {
            if (string.Equals(other, categoryKey, StringComparison.Ordinal))
                continue;
            var value = L.SegmentRaw(other);
            if (string.Equals(value, raw, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }
}
