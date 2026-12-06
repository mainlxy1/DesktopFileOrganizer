namespace DesktopFileOrganizer.Models;

public enum CleanMode
{
    Manual,
    Auto
}

public enum CleanTrigger
{
    Manual,
    Auto
}

public enum ItemKind
{
    File,
    Directory,
    Shortcut
}

public enum ItemStatus
{
    PendingMove,
    Protected,
    PendingConfirm,
    NeedsFullScan,
    Success,
    Failed,
    Skipped,
    Cancelled,
    PartialComplete
}

public enum ProtectionDisposition
{
    Allow,
    Confirm,
    Protect,
    ScanRequired
}

public enum ProtectionRule
{
    None,
    SystemOrSelf,
    Whitelist,
    ProjectOrProgram,
    RecentOrBusy,
    Normal
}

public enum MoveMethod
{
    None,
    SameVolumeNative,
    CrossVolumeVerifiedCopy
}

public enum AutoStartState
{
    Disabled,
    Enabled,
    PathMismatch,
    ReadFailed
}

public enum MoveStage
{
    Preparing,
    Rechecking,
    Moving,
    Copying,
    Verifying,
    CleaningSource,
    SavingRecord,
    Done
}

public enum ScanPhase
{
    Enumerating,
    Previewing,
    FullScan
}

public enum RecoveryKind
{
    Unknown,
    CommittedSourceRemains,
    CommittedSourceGone,
    SourceDeleting,
    VerifiedSourceGone,
    VerifiedBothExist,
    StagingRetained,
    BothExist,
    Unfinished
}

public static class ItemStatusText
{
    public static string ToText(ItemStatus status) => L.Status(status);

    public static string KindText(ItemKind kind) => L.Kind(kind);
}

public static class MoveStages
{
    public const string Planned = "Planned";
    public const string Copying = "Copying";
    public const string Verified = "Verified";
    public const string Committed = "Committed";
    public const string SourceDeleting = "SourceDeleting";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string Partial = "Partial";
    public const string Acknowledged = "Acknowledged";
    public const string ResidualCleaned = "ResidualCleaned";
}

public sealed class ProtectionContext
{
    public string ApplicationDirectory { get; init; } = AppContext.BaseDirectory;

    public string ExecutablePath { get; init; } = Environment.ProcessPath ?? string.Empty;
}

public sealed class ProtectionDecision
{
    public ProtectionDisposition Disposition { get; init; }

    public ProtectionRule Rule { get; init; }

    public string Reason { get; init; } = string.Empty;

    public long SizeBytes { get; init; }

    public DateTime? ModifiedAtUtc { get; init; }

    public int FileCount { get; init; }

    public string FingerprintHash { get; init; } = string.Empty;

    public long FingerprintLength { get; init; }

    public long FingerprintTicks { get; init; }

    public int FingerprintEntries { get; init; }

    public long FingerprintTotalBytes { get; init; }

    public bool HadZoneIdentifier { get; init; }

    public bool TimeUnreadable { get; init; }
}

public sealed class DirectoryInspection
{
    public bool AccessDenied { get; set; }

    public bool RootIsReparse { get; set; }

    public bool ContainsReparse { get; set; }

    public bool ContainsProjectMarker { get; set; }

    public string ProjectMarker { get; set; } = string.Empty;

    public bool ContainsProgramFile { get; set; }

    public bool ContainsBusyOrTemp { get; set; }

    public bool ContainsRecent { get; set; }

    public bool TimeUnreadable { get; set; }

    public bool FutureTimestamp { get; set; }

    public bool ContainsUnsafePayload { get; set; }

    public string UnsafeReason { get; set; } = string.Empty;

    public bool Truncated { get; set; }

    public bool HadZoneIdentifier { get; set; }

    public long TotalBytes { get; set; }

    public int FileCount { get; set; }

    public int DirectoryCount { get; set; }

    public DateTime? NewestWriteUtc { get; set; }

    public string FingerprintHash { get; set; } = string.Empty;

    public string Error { get; set; } = string.Empty;
}

public sealed class PathValidationResult
{
    public bool IsValid { get; init; }

    public string Message { get; init; } = string.Empty;

    public string NormalizedSource { get; init; } = string.Empty;

    public string NormalizedArchive { get; init; } = string.Empty;

    public string FinalSource { get; init; } = string.Empty;

    public string FinalArchive { get; init; } = string.Empty;

    public static PathValidationResult Fail(string message) => new() { IsValid = false, Message = message };
}

public sealed class SettingLoadResult
{
    public AppSetting Setting { get; init; } = new();

    public bool LoadedFromFile { get; init; }

    public bool IsCorrupt { get; init; }

    public string Error { get; init; } = string.Empty;

    public bool CreatedDefaultFile { get; init; }
}

public sealed class AutoStartStatus
{
    public AutoStartState State { get; init; }

    public string RegistryPath { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;
}

public sealed class PreviewResult
{
    public bool Success { get; init; }

    public bool Cancelled { get; init; }

    public string Error { get; init; } = string.Empty;

    public string Signature { get; init; } = string.Empty;

    public List<FileMoveItem> Items { get; init; } = new();

    public static PreviewResult Fail(string error) => new() { Success = false, Error = error };

    public static PreviewResult Cancel(string error) => new() { Success = false, Cancelled = true, Error = error };

    public static PreviewResult Ok(List<FileMoveItem> items, string signature) =>
        new() { Success = true, Items = items, Signature = signature };
}

public sealed class ExecuteRequest
{
    public List<FileMoveItem> Items { get; init; } = new();

    public AppSetting Setting { get; init; } = new();

    public string SourceRoot { get; init; } = string.Empty;

    public string PreviewSignature { get; init; } = string.Empty;

    public bool PreviewValid { get; init; }

    public CleanMode Mode { get; init; }

    public Action<FileMoveItem>? OnItemFinished { get; init; }
}

public sealed class ExecuteResult
{
    public bool Started { get; init; }

    public string BlockReason { get; init; } = string.Empty;

    public string BatchId { get; init; } = string.Empty;

    public string BatchFilePath { get; init; } = string.Empty;

    public string SummaryLogPath { get; init; } = string.Empty;

    public string SecondaryError { get; init; } = string.Empty;

    public List<FileMoveItem> Items { get; init; } = new();
}

public sealed class MoveProgressInfo
{
    public string ItemName { get; init; } = string.Empty;

    public string Stage { get; init; } = string.Empty;

    public MoveStage StageCode { get; init; }

    public string CurrentFile { get; init; } = string.Empty;

    public long BytesDone { get; init; }

    public long BytesTotal { get; init; }

    public int ItemIndex { get; init; }

    public int ItemCount { get; init; }
}

public sealed class ScanProgressInfo
{
    public string Phase { get; init; } = string.Empty;

    public ScanPhase PhaseCode { get; init; }

    public string Stage { get; init; } = string.Empty;

    public string ScopeName { get; init; } = string.Empty;

    public string CurrentPath { get; init; } = string.Empty;

    public int Completed { get; init; }

    public int Total { get; init; }

    public bool TotalKnown { get; init; }

    public int FileCount { get; init; }

    public int DirectoryCount { get; init; }
}

public enum AppActivity
{
    Idle,
    Scanning,
    ViewingPreview,
    EditingSettings,
    ManualClean,
    AutoClean,
    RecoveryOrUndo,
    AutoPaused,
    UserPrompt
}

public sealed class SafeMoveHooks
{
    public Func<string, long?>? FreeBytesOverride { get; init; }

    public Action<string>? BeforeCopyFile { get; init; }

    public Action<string>? DuringCopy { get; init; }

    public Action<string>? BeforeCommit { get; init; }

    public Action<string>? AfterCommitBeforeJournal { get; init; }

    public Action<string>? BeforeDeleteSource { get; init; }

    public Action<string>? BeforeDeleteEntry { get; init; }

    public Action<string>? AfterSideCheck { get; init; }

    public Action<string>? AfterSourceDeleted { get; init; }

    public Action<string>? AfterNativeMove { get; init; }
}

public sealed class SafeMoveResult
{
    public ItemStatus Status { get; init; }

    public MoveMethod Method { get; init; }

    public string Stage { get; init; } = string.Empty;

    public string ActualTargetPath { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;

    public string Remark { get; init; } = string.Empty;

    public string ContentHash { get; init; } = string.Empty;

    public int FileCount { get; init; }

    public long TotalBytes { get; init; }

    public bool SourceDeleted { get; init; }

    public bool SourceIntact { get; init; } = true;

    public string SourceVolumeId { get; init; } = string.Empty;

    public string TargetVolumeId { get; init; } = string.Empty;

    public string FailureCode { get; init; } = string.Empty;

    public string FailureDetail { get; init; } = string.Empty;

    public uint SourceVolumeSerial { get; init; }

    public ulong SourceFileIndex { get; init; }

    public string ZoneToken { get; init; } = string.Empty;

    public string AclDigest { get; init; } = string.Empty;

    public int HResult { get; init; }
}

public sealed class CleanBatchRecord
{
    public int SchemaVersion { get; set; } = 3;

    public string BatchId { get; set; } = string.Empty;

    public string Mode { get; set; } = string.Empty;

    public DateTime StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    public string SourceRoot { get; set; } = string.Empty;

    public string ArchiveRoot { get; set; } = string.Empty;

    public string State { get; set; } = "Running";

    public List<CleanBatchItemRecord> Items { get; set; } = new();
}

public sealed class CleanBatchItemRecord
{
    public string ItemId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public string KindCode { get; set; } = string.Empty;

    public string CategoryName { get; set; } = string.Empty;

    public string CategoryKey { get; set; } = string.Empty;

    public string ArchiveSegment { get; set; } = string.Empty;

    public string SourcePath { get; set; } = string.Empty;

    public string PlannedTargetPath { get; set; } = string.Empty;

    public string ActualTargetPath { get; set; } = string.Empty;

    public string StagingPath { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string StatusCode { get; set; } = string.Empty;

    public string Stage { get; set; } = string.Empty;

    public string UndoStage { get; set; } = string.Empty;

    public string UndoTarget { get; set; } = string.Empty;

    public string MoveMethod { get; set; } = string.Empty;

    public int FileCount { get; set; }

    public long TotalBytes { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    public string ProtectionReason { get; set; } = string.Empty;

    public string Error { get; set; } = string.Empty;

    public string Remark { get; set; } = string.Empty;

    public bool SourceDeleted { get; set; }

    public bool UndoCompleted { get; set; }

    public string UndoError { get; set; } = string.Empty;

    public DateTime? CompletedAt { get; set; }

    public string FailureCode { get; set; } = string.Empty;

    public string FailureDetail { get; set; } = string.Empty;

    public uint SourceVolumeSerial { get; set; }

    public ulong SourceFileIndex { get; set; }

    public string ZoneToken { get; set; } = string.Empty;

    public string AclDigest { get; set; } = string.Empty;

    public bool ResidualCleaned { get; set; }

    public string ResidualDetail { get; set; } = string.Empty;

    public bool ResidualUndoReady { get; set; }
}

public sealed class JournalLine
{
    public DateTime Time { get; set; }

    public string ItemId { get; set; } = string.Empty;

    public string Stage { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public string Target { get; set; } = string.Empty;

    public string Staging { get; set; } = string.Empty;

    public string Detail { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;
}

public sealed class ResidualDirectoryFinding
{
    public string BatchFile { get; init; } = string.Empty;

    public string BatchId { get; init; } = string.Empty;

    public string ItemId { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Source { get; init; } = string.Empty;

    public string Target { get; init; } = string.Empty;

    public string OriginalFailure { get; init; } = string.Empty;

    public string FailureCode { get; init; } = string.Empty;

    public bool CanClean { get; init; }

    public string Reason { get; init; } = string.Empty;

    public bool Dismissed { get; init; }
}

public sealed class ResidualCleanupResult
{
    public bool Cleaned { get; init; }

    public string Message { get; init; } = string.Empty;

    public bool UndoReady { get; init; }
}

public sealed class RecoveryFinding
{
    public string BatchId { get; init; } = string.Empty;

    public string JournalPath { get; init; } = string.Empty;

    public string ItemId { get; init; } = string.Empty;

    public string Source { get; init; } = string.Empty;

    public string Target { get; init; } = string.Empty;

    public string Staging { get; init; } = string.Empty;

    public string Stage { get; init; } = string.Empty;

    public string ContentHash { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public RecoveryKind Kind { get; init; }

    public bool SourceExists { get; init; }

    public bool CanDeleteStaging { get; init; }

    public bool Dismissed { get; init; }
}

public sealed class HistoryEntry
{
    public string Id { get; init; } = string.Empty;

    public string FilePath { get; init; } = string.Empty;

    public DateTime Time { get; init; }

    public string Mode { get; init; } = string.Empty;

    public bool CanUndo { get; init; }

    public string UndoBlockReason { get; init; } = string.Empty;

    public int SuccessCount { get; init; }

    public int FailedCount { get; init; }

    public int PartialCount { get; init; }

    public int CancelledCount { get; init; }

    public bool CountsKnown { get; init; } = true;

    public string Summary { get; init; } = string.Empty;

    public bool IsLegacy { get; init; }

    public string State { get; init; } = string.Empty;
}

public sealed class UndoItemOutcome
{
    public string Name { get; init; } = string.Empty;

    public string SourcePath { get; init; } = string.Empty;

    public string TargetPath { get; init; } = string.Empty;

    public ItemStatus Status { get; init; }

    public string Message { get; init; } = string.Empty;
}

public sealed class UndoResult
{
    public bool Started { get; init; }

    public string Message { get; init; } = string.Empty;

    public string BatchId { get; init; } = string.Empty;

    public List<UndoItemOutcome> Items { get; init; } = new();
}

public sealed class AppLaunchOptions
{
    public string? ConfigDirectory { get; init; }

    public string? LogsDirectory { get; init; }

    public string? SourceRoot { get; init; }

    public string? MutexName { get; init; }

    public bool ProbeInstance { get; init; }

    public int ProbeHoldMilliseconds { get; init; }

    public bool DumpUi { get; init; }

    public string? DumpUiDirectory { get; init; }

    public bool Automation { get; init; }

    public string? DataDirectory { get; init; }

    public string? CrashStage { get; init; }

    public string? CrashFile { get; init; }

    public bool ExerciseUi { get; init; }

    public string? ExerciseDirectory { get; init; }

    public string? ListenAckFile { get; init; }

    public int StayMilliseconds { get; init; }

    public bool ExitDuringClean { get; init; }

    public bool DeclineConfirm { get; init; }

    public string? AutoOnceFile { get; init; }

    public string? DumpSettingsFile { get; init; }

    public bool ExerciseSave { get; init; }

    public string IsolationError { get; init; } = string.Empty;

    public bool UsesIsolatedData =>
        !string.IsNullOrWhiteSpace(DataDirectory)
        || !string.IsNullOrWhiteSpace(ConfigDirectory)
        || !string.IsNullOrWhiteSpace(LogsDirectory);

    public static AppLaunchOptions Production { get; } = new();
}
