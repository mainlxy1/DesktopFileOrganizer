namespace DesktopFileOrganizer.Models;

public class CleanLogItem
{
    public int SchemaVersion { get; set; }

    public string BatchId { get; set; } = string.Empty;

    public string Mode { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string ItemType { get; set; } = string.Empty;

    public string KindCode { get; set; } = string.Empty;

    public string CategoryName { get; set; } = string.Empty;

    public string CategoryKey { get; set; } = string.Empty;

    public string ArchiveSegment { get; set; } = string.Empty;

    public string SourcePath { get; set; } = string.Empty;

    public string TargetPath { get; set; } = string.Empty;

    public string ActualTargetPath { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string StatusCode { get; set; } = string.Empty;

    public string Stage { get; set; } = string.Empty;

    public string MoveMethod { get; set; } = string.Empty;

    public string ErrorMessage { get; set; } = string.Empty;

    public string Remark { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;

    public int FileCount { get; set; }

    public long TotalBytes { get; set; }

    public bool SourceDeleted { get; set; }

    public DateTime CleanTime { get; set; } = DateTime.Now;
}
