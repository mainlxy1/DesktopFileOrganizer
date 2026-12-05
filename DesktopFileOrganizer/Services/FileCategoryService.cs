namespace DesktopFileOrganizer.Services;

/// <summary>
/// 按扩展名给出归档分类。保护决策不在这里做。
/// </summary>
public class FileCategoryService
{
    private static readonly Dictionary<string, string> ExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "图片", [".jpeg"] = "图片", [".png"] = "图片", [".gif"] = "图片",
        [".bmp"] = "图片", [".webp"] = "图片", [".svg"] = "图片", [".ico"] = "图片",
        [".tif"] = "图片", [".tiff"] = "图片",
        [".doc"] = "文档", [".docx"] = "文档", [".txt"] = "文档", [".rtf"] = "文档", [".md"] = "文档",
        [".xls"] = "表格", [".xlsx"] = "表格", [".csv"] = "表格",
        [".pdf"] = "PDF",
        [".ppt"] = "演示文稿", [".pptx"] = "演示文稿",
        [".zip"] = "压缩包", [".rar"] = "压缩包", [".7z"] = "压缩包", [".tar"] = "压缩包", [".gz"] = "压缩包",
        [".exe"] = "应用程序", [".dll"] = "应用程序", [".bat"] = "应用程序", [".cmd"] = "应用程序",
        [".ps1"] = "应用程序", [".com"] = "应用程序", [".scr"] = "应用程序", [".vbs"] = "应用程序",
        [".msi"] = "安装包", [".msix"] = "安装包", [".appx"] = "安装包", [".application"] = "安装包",
        [".msixbundle"] = "安装包", [".appxbundle"] = "安装包", [".msp"] = "安装包",
        [".mp4"] = "视频", [".avi"] = "视频", [".mov"] = "视频", [".mkv"] = "视频", [".wmv"] = "视频",
        [".mp3"] = "音频", [".wav"] = "音频", [".aac"] = "音频", [".flac"] = "音频",
        [".cs"] = "代码文件", [".java"] = "代码文件", [".js"] = "代码文件", [".html"] = "代码文件",
        [".css"] = "代码文件", [".json"] = "代码文件", [".xml"] = "代码文件", [".sql"] = "代码文件",
        [".py"] = "代码文件", [".php"] = "代码文件"
    };

    public static readonly HashSet<string> OrdinaryMaterialExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".svg", ".ico", ".tif", ".tiff",
        ".doc", ".docx", ".txt", ".rtf", ".md", ".pdf",
        ".xls", ".xlsx", ".csv", ".ppt", ".pptx",
        ".zip", ".rar", ".7z", ".tar", ".gz",
        ".mp4", ".avi", ".mov", ".mkv", ".wmv",
        ".mp3", ".wav", ".aac", ".flac"
    };

    public string GetCategoryName(string extension)
    {
        var ext = (extension ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(ext))
            return "其他";

        if (!ext.StartsWith('.'))
            ext = "." + ext;

        return ExtensionMap.TryGetValue(ext, out var category) ? category : "其他";
    }
}
