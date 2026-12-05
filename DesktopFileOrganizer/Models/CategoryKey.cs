namespace DesktopFileOrganizer.Models;

public static class CategoryKey
{
    public const string Images = "Images";
    public const string Documents = "Documents";
    public const string Spreadsheets = "Spreadsheets";
    public const string Pdf = "Pdf";
    public const string Presentations = "Presentations";
    public const string Archives = "Archives";
    public const string Applications = "Applications";
    public const string Installers = "Installers";
    public const string Videos = "Videos";
    public const string Audio = "Audio";
    public const string Code = "Code";
    public const string Other = "Other";
    public const string Folders = "Folders";
    public const string Shortcuts = "Shortcuts";

    public static readonly string[] All =
    {
        Images,
        Documents,
        Spreadsheets,
        Pdf,
        Presentations,
        Archives,
        Applications,
        Installers,
        Videos,
        Audio,
        Code,
        Other,
        Folders,
        Shortcuts
    };
}
