using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;

namespace DesktopFileOrganizer.Tests;

internal static class LegacyDisplay
{
    public static string Text(string legacy)
    {
        foreach (DictionaryEntry entry in Chinese())
        {
            if (entry.Value is string value && value == legacy && entry.Key is string key)
                return L.Get(key);
        }

        return legacy;
    }

    public static void Contains(string actual, string legacyFragment)
    {
        Assert.True(Matches(actual, legacyFragment), actual + " || " + legacyFragment);
    }

    public static void DoesNotContain(string actual, string legacyFragment)
    {
        Assert.False(Matches(actual, legacyFragment), actual + " || " + legacyFragment);
    }

    public static bool Matches(string? actual, string legacyFragment)
    {
        if (string.IsNullOrEmpty(actual))
            return false;
        if (actual.Contains(legacyFragment, StringComparison.Ordinal))
            return true;
        foreach (DictionaryEntry entry in Chinese())
        {
            if (entry.Value is not string chinese || entry.Key is not string key)
                continue;
            if (!chinese.Contains(legacyFragment, StringComparison.Ordinal))
                continue;
            if (Shows(actual, key))
                return true;
        }

        return false;
    }

    public static bool Shows(string? actual, string key)
    {
        if (string.IsNullOrEmpty(actual))
            return false;
        var template = L.Get(key);
        if (template.Length == 0)
            return false;
        if (!template.Contains('{'))
            return actual.Contains(template, StringComparison.Ordinal);
        return SegmentsFit(actual, template);
    }

    private static bool SegmentsFit(string actual, string template)
    {
        var parts = Regex.Split(template, @"\{\d+\}");
        var index = 0;
        var any = false;
        foreach (var part in parts)
        {
            if (part.Length == 0)
                continue;
            any = true;
            var found = actual.IndexOf(part, index, StringComparison.Ordinal);
            if (found < 0)
                return false;
            index = found + part.Length;
        }

        return any;
    }

    private static ResourceSet Chinese()
    {
        var manager = new ResourceManager("DesktopFileOrganizer.Strings.Strings", typeof(L).Assembly);
        return manager.GetResourceSet(CultureInfo.GetCultureInfo("zh-Hans"), true, true)
            ?? throw new InvalidOperationException("zh-Hans resources are missing");
    }
}
