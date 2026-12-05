namespace DesktopFileOrganizer.Models;

/// <summary>
/// File-format tokens written by 1.1.x. Never displayed. Never change.
/// </summary>
public static class LegacyHistoryTokens
{
    public const string StatusPendingMove = "\u5f85\u79fb\u52a8";
    public const string StatusProtected = "\u5df2\u4fdd\u62a4";
    public const string StatusPendingConfirm = "\u5f85\u786e\u8ba4";
    public const string StatusNeedsFullScan = "\u9700\u8981\u5b8c\u6574\u626b\u63cf";
    public const string StatusSuccess = "\u6210\u529f";
    public const string StatusFailed = "\u5931\u8d25";
    public const string StatusSkipped = "\u5df2\u8df3\u8fc7";
    public const string StatusCancelled = "\u5df2\u53d6\u6d88";
    public const string StatusPartialComplete = "\u90e8\u5206\u5b8c\u6210";

    public const string KindFile = "\u6587\u4ef6";
    public const string KindDirectory = "\u6587\u4ef6\u5939";
    public const string KindShortcut = "\u5feb\u6377\u65b9\u5f0f";

    public const string CategoryImages = "\u56fe\u7247";
    public const string CategoryDocuments = "\u6587\u6863";
    public const string CategorySpreadsheets = "\u8868\u683c";
    public const string CategoryPdf = "PDF";
    public const string CategoryPresentations = "\u6f14\u793a\u6587\u7a3f";
    public const string CategoryArchives = "\u538b\u7f29\u5305";
    public const string CategoryApplications = "\u5e94\u7528\u7a0b\u5e8f";
    public const string CategoryInstallers = "\u5b89\u88c5\u5305";
    public const string CategoryVideos = "\u89c6\u9891";
    public const string CategoryAudio = "\u97f3\u9891";
    public const string CategoryCode = "\u4ee3\u7801\u6587\u4ef6";
    public const string CategoryOther = "\u5176\u4ed6";
    public const string CategoryFolders = "\u6587\u4ef6\u5939";
    public const string CategoryShortcuts = "\u5feb\u6377\u65b9\u5f0f";

    public const string LegacyMode = "\u5386\u53f2";

    public const string WhitelistFavorites = "\u5e38\u7528\u8d44\u6599";
    public const string WhitelistInProgress = "\u5de5\u4f5c\u4e2d";

    private static readonly Dictionary<string, ItemStatus> StatusByToken = new(StringComparer.Ordinal)
    {
        [StatusPendingMove] = ItemStatus.PendingMove,
        [StatusProtected] = ItemStatus.Protected,
        [StatusPendingConfirm] = ItemStatus.PendingConfirm,
        [StatusNeedsFullScan] = ItemStatus.NeedsFullScan,
        [StatusSuccess] = ItemStatus.Success,
        [StatusFailed] = ItemStatus.Failed,
        [StatusSkipped] = ItemStatus.Skipped,
        [StatusCancelled] = ItemStatus.Cancelled,
        [StatusPartialComplete] = ItemStatus.PartialComplete
    };

    private static readonly Dictionary<string, ItemKind> KindByToken = new(StringComparer.Ordinal)
    {
        [KindFile] = ItemKind.File,
        [KindDirectory] = ItemKind.Directory,
        [KindShortcut] = ItemKind.Shortcut
    };

    private static readonly Dictionary<string, string> CategoryByToken = new(StringComparer.Ordinal)
    {
        [CategoryImages] = CategoryKey.Images,
        [CategoryDocuments] = CategoryKey.Documents,
        [CategorySpreadsheets] = CategoryKey.Spreadsheets,
        [CategoryPdf] = CategoryKey.Pdf,
        [CategoryPresentations] = CategoryKey.Presentations,
        [CategoryArchives] = CategoryKey.Archives,
        [CategoryApplications] = CategoryKey.Applications,
        [CategoryInstallers] = CategoryKey.Installers,
        [CategoryVideos] = CategoryKey.Videos,
        [CategoryAudio] = CategoryKey.Audio,
        [CategoryCode] = CategoryKey.Code,
        [CategoryOther] = CategoryKey.Other,
        [CategoryFolders] = CategoryKey.Folders,
        [CategoryShortcuts] = CategoryKey.Shortcuts
    };

    public static bool TryDecodeStatus(string? text, out ItemStatus status)
    {
        status = default;
        if (string.IsNullOrWhiteSpace(text) || IsNumeric(text))
            return false;
        if (Enum.TryParse(text, ignoreCase: false, out status) && Enum.IsDefined(status))
            return true;
        return StatusByToken.TryGetValue(text, out status);
    }

    public static bool TryDecodeKind(string? text, out ItemKind kind)
    {
        kind = default;
        if (string.IsNullOrWhiteSpace(text) || IsNumeric(text))
            return false;
        if (Enum.TryParse(text, ignoreCase: false, out kind) && Enum.IsDefined(kind))
            return true;
        return KindByToken.TryGetValue(text, out kind);
    }

    public static bool TryDecodeCategory(string? text, out string categoryKey)
    {
        categoryKey = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (CategoryByToken.TryGetValue(text, out var key))
        {
            categoryKey = key;
            return true;
        }

        if (CategoryKey.All.Contains(text, StringComparer.Ordinal))
        {
            categoryKey = text;
            return true;
        }

        return false;
    }

    public static string EncodeStatus(ItemStatus status) => status switch
    {
        ItemStatus.PendingMove => StatusPendingMove,
        ItemStatus.Protected => StatusProtected,
        ItemStatus.PendingConfirm => StatusPendingConfirm,
        ItemStatus.NeedsFullScan => StatusNeedsFullScan,
        ItemStatus.Success => StatusSuccess,
        ItemStatus.Failed => StatusFailed,
        ItemStatus.Skipped => StatusSkipped,
        ItemStatus.Cancelled => StatusCancelled,
        ItemStatus.PartialComplete => StatusPartialComplete,
        _ => status.ToString()
    };

    public static string EncodeKind(ItemKind kind) => kind switch
    {
        ItemKind.Directory => KindDirectory,
        ItemKind.Shortcut => KindShortcut,
        ItemKind.File => KindFile,
        _ => kind.ToString()
    };

    public static string EncodeCategory(string? categoryKey) => categoryKey switch
    {
        CategoryKey.Images => CategoryImages,
        CategoryKey.Documents => CategoryDocuments,
        CategoryKey.Spreadsheets => CategorySpreadsheets,
        CategoryKey.Pdf => CategoryPdf,
        CategoryKey.Presentations => CategoryPresentations,
        CategoryKey.Archives => CategoryArchives,
        CategoryKey.Applications => CategoryApplications,
        CategoryKey.Installers => CategoryInstallers,
        CategoryKey.Videos => CategoryVideos,
        CategoryKey.Audio => CategoryAudio,
        CategoryKey.Code => CategoryCode,
        CategoryKey.Other => CategoryOther,
        CategoryKey.Folders => CategoryFolders,
        CategoryKey.Shortcuts => CategoryShortcuts,
        _ => categoryKey ?? string.Empty
    };

    public static bool IsDefaultWhitelistName(string? name)
    {
        return string.Equals(name, WhitelistFavorites, StringComparison.Ordinal)
               || string.Equals(name, WhitelistInProgress, StringComparison.Ordinal);
    }

    public static IReadOnlyList<string> DefaultWhitelist { get; } = new[] { WhitelistFavorites, WhitelistInProgress };

    private static bool IsNumeric(string text)
    {
        foreach (var ch in text)
        {
            if (!char.IsDigit(ch))
                return false;
        }

        return text.Length > 0;
    }
}
