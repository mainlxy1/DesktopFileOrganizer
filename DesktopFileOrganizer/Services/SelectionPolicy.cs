using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public static class SelectionPolicy
{
    public static bool CanToggle(FileMoveItem item)
    {
        if (item.Disposition == ProtectionDisposition.Protect || item.StatusCode is ItemStatus.Protected or ItemStatus.NeedsFullScan)
            return false;

        return item.StatusCode is ItemStatus.PendingMove or ItemStatus.PendingConfirm;
    }

    public static void SelectAllEligible(IEnumerable<FileMoveItem> items)
    {
        foreach (var item in items)
        {
            if (!CanToggle(item))
            {
                if (item.Disposition == ProtectionDisposition.Protect || item.StatusCode == ItemStatus.Protected)
                    item.IsSelected = false;
                continue;
            }

            if (item.StatusCode == ItemStatus.PendingConfirm && !item.UserConfirmed)
            {
                item.IsSelected = false;
                continue;
            }

            item.IsSelected = true;
        }
    }

    public static void ClearSelection(IEnumerable<FileMoveItem> items)
    {
        foreach (var item in items)
            item.IsSelected = false;
    }

    public static void InvertEligible(IEnumerable<FileMoveItem> items)
    {
        foreach (var item in items)
        {
            if (!CanToggle(item))
            {
                if (item.Disposition == ProtectionDisposition.Protect || item.StatusCode == ItemStatus.Protected)
                    item.IsSelected = false;
                continue;
            }

            if (item.StatusCode == ItemStatus.PendingConfirm && !item.UserConfirmed)
            {
                item.IsSelected = false;
                continue;
            }

            item.IsSelected = !item.IsSelected;
        }
    }

    public static bool IsExecutableSelection(FileMoveItem item)
    {
        if (!item.IsSelected || item.Disposition == ProtectionDisposition.Protect)
            return false;

        if (item.StatusCode == ItemStatus.PendingMove && item.Disposition == ProtectionDisposition.Allow)
            return true;

        return item.StatusCode == ItemStatus.PendingConfirm
               && item.Disposition == ProtectionDisposition.Confirm
               && item.UserConfirmed;
    }
}

public static class PreviewSignature
{
    public static string Compute(AppSetting setting, string sourceRoot)
    {
        var names = (setting.WhiteListNames ?? new List<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
        return string.Join("\n", new[]
        {
            sourceRoot.Trim(),
            (setting.ArchiveRootPath ?? string.Empty).Trim(),
            setting.IgnoreRecentModifiedMinutes.ToString(),
            setting.EnableAutoCleanFolders ? "1" : "0",
            setting.UiLanguage ?? string.Empty,
            UiLanguageBoot.EffectiveName(),
            SegmentValidator.Fingerprint(),
            string.Join("|", names)
        });
    }
}
