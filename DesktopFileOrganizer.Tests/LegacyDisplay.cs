using System.Collections;
using System.Globalization;
using System.Resources;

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
            var current = L.Get(key);
            if (string.IsNullOrEmpty(current))
                continue;
            if (actual.Contains(current, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    public static bool Shows(string? actual, string key)
    {
        if (string.IsNullOrEmpty(actual))
            return false;
        var template = L.Get(key);
        if (actual.Contains(template, StringComparison.Ordinal))
            return true;
        var brace = template.IndexOf('{');
        if (brace <= 0)
            return false;
        var head = template[..brace];
        return head.Length > 0 && actual.Contains(head, StringComparison.Ordinal);
    }

    private static ResourceSet Chinese()
    {
        var manager = new ResourceManager("DesktopFileOrganizer.Strings.Strings", typeof(L).Assembly);
        return manager.GetResourceSet(CultureInfo.GetCultureInfo("zh-Hans"), true, true)
            ?? throw new InvalidOperationException("zh-Hans resources are missing");
    }
}
