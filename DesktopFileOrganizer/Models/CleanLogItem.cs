namespace DesktopFileOrganizer.Models;

/// <summary>
/// 整理摘要日志。旧版日志只有基础字段，反序列化时新字段保持默认值。
/// </summary>
public class CleanLogItem
{
    public int SchemaVersion { get; set; }

    public string BatchId { get; set; } = string.Empty;

    public string Mode { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string ItemType { get; set; } = string.Empty;

    public string CategoryName { get; set; } = string.Empty;

    public string SourcePath { get; set; } = string.Empty;

    public string TargetPath { get; set; } = string.Empty;

    public string ActualTargetPath { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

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
