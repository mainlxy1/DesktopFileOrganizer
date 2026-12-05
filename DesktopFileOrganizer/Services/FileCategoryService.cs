using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public class FileCategoryService
{
    private static readonly Dictionary<string, string> ExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = CategoryKey.Images, [".jpeg"] = CategoryKey.Images, [".png"] = CategoryKey.Images, [".gif"] = CategoryKey.Images,
        [".bmp"] = CategoryKey.Images, [".webp"] = CategoryKey.Images, [".svg"] = CategoryKey.Images, [".ico"] = CategoryKey.Images,
        [".tif"] = CategoryKey.Images, [".tiff"] = CategoryKey.Images,
        [".doc"] = CategoryKey.Documents, [".docx"] = CategoryKey.Documents, [".txt"] = CategoryKey.Documents, [".rtf"] = CategoryKey.Documents, [".md"] = CategoryKey.Documents,
        [".xls"] = CategoryKey.Spreadsheets, [".xlsx"] = CategoryKey.Spreadsheets, [".csv"] = CategoryKey.Spreadsheets,
        [".pdf"] = CategoryKey.Pdf,
        [".ppt"] = CategoryKey.Presentations, [".pptx"] = CategoryKey.Presentations,
        [".zip"] = CategoryKey.Archives, [".rar"] = CategoryKey.Archives, [".7z"] = CategoryKey.Archives, [".tar"] = CategoryKey.Archives, [".gz"] = CategoryKey.Archives,
        [".exe"] = CategoryKey.Applications, [".dll"] = CategoryKey.Applications, [".bat"] = CategoryKey.Applications, [".cmd"] = CategoryKey.Applications,
        [".ps1"] = CategoryKey.Applications, [".com"] = CategoryKey.Applications, [".scr"] = CategoryKey.Applications, [".vbs"] = CategoryKey.Applications,
        [".msi"] = CategoryKey.Installers, [".msix"] = CategoryKey.Installers, [".appx"] = CategoryKey.Installers, [".application"] = CategoryKey.Installers,
        [".msixbundle"] = CategoryKey.Installers, [".appxbundle"] = CategoryKey.Installers, [".msp"] = CategoryKey.Installers,
        [".mp4"] = CategoryKey.Videos, [".avi"] = CategoryKey.Videos, [".mov"] = CategoryKey.Videos, [".mkv"] = CategoryKey.Videos, [".wmv"] = CategoryKey.Videos,
        [".mp3"] = CategoryKey.Audio, [".wav"] = CategoryKey.Audio, [".aac"] = CategoryKey.Audio, [".flac"] = CategoryKey.Audio,
        [".cs"] = CategoryKey.Code, [".java"] = CategoryKey.Code, [".js"] = CategoryKey.Code, [".html"] = CategoryKey.Code,
        [".css"] = CategoryKey.Code, [".json"] = CategoryKey.Code, [".xml"] = CategoryKey.Code, [".sql"] = CategoryKey.Code,
        [".py"] = CategoryKey.Code, [".php"] = CategoryKey.Code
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
            return CategoryKey.Other;

        if (!ext.StartsWith('.'))
            ext = "." + ext;

        return ExtensionMap.TryGetValue(ext, out var category) ? category : CategoryKey.Other;
    }
}
