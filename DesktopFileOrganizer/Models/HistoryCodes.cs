namespace DesktopFileOrganizer.Models;

public static class HistoryCodes
{
    public static ItemStatus? Status(CleanBatchItemRecord record)
    {
        if (record == null)
            return null;
        if (LegacyHistoryTokens.TryDecodeStatus(record.StatusCode, out var coded))
            return coded;
        if (LegacyHistoryTokens.TryDecodeStatus(record.Status, out var legacy))
            return legacy;
        return null;
    }

    public static ItemKind? Kind(CleanBatchItemRecord record)
    {
        if (record == null)
            return null;
        if (LegacyHistoryTokens.TryDecodeKind(record.KindCode, out var coded))
            return coded;
        if (LegacyHistoryTokens.TryDecodeKind(record.Kind, out var legacy))
            return legacy;
        return null;
    }

    public static ItemStatus? Status(CleanLogItem item)
    {
        if (item == null)
            return null;
        return Status(new CleanBatchItemRecord
        {
            StatusCode = item.StatusCode,
            Status = item.Status
        });
    }

    public static ItemKind? Kind(CleanLogItem item)
    {
        if (item == null)
            return null;
        return Kind(new CleanBatchItemRecord
        {
            KindCode = item.KindCode,
            Kind = string.IsNullOrWhiteSpace(item.ItemType) ? item.KindCode : item.ItemType
        });
    }
}

public static class BatchStates
{
    public const string Running = "Running";
    public const string Interrupted = "Interrupted";
    public const string Completed = "Completed";
    public const string CompletedWithErrors = "CompletedWithErrors";
    public const string PartialComplete = "PartialComplete";
    public const string Cancelled = "Cancelled";
    public const string CancelledPartial = "CancelledPartial";
    public const string Failed = "Failed";
    public const string Undone = "Undone";
    public const string PartiallyUndone = "PartiallyUndone";
    public const string Legacy = "Legacy";

    public static readonly string[] All =
    {
        Running,
        Interrupted,
        Completed,
        CompletedWithErrors,
        PartialComplete,
        Cancelled,
        CancelledPartial,
        Failed,
        Undone,
        PartiallyUndone,
        Legacy
    };
}
