using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

/// <summary>
/// 
/// </summary>
public sealed class DesktopCleanService
{
    private readonly FileProtectionService _protection;
    private readonly FileCategoryService _categories;
    private readonly PathValidationService _paths;
    private readonly SafeMoveService _move;
    private readonly CleanHistoryService _history;
    private readonly ProtectionContext _context;

    public DesktopCleanService(
        FileProtectionService? protection = null,
        FileCategoryService? categories = null,
        PathValidationService? paths = null,
        SafeMoveService? move = null,
        CleanHistoryService? history = null,
        ProtectionContext? context = null)
    {
        _paths = paths ?? new PathValidationService();
        _protection = protection ?? new FileProtectionService();
        _categories = categories ?? new FileCategoryService();
        _move = move ?? new SafeMoveService(_paths);
        _history = history ?? new CleanHistoryService(move: _move);
        _context = context ?? new ProtectionContext();
    }

    public PreviewResult Preview(AppSetting setting, string sourceRoot, CleanMode mode, CancellationToken cancellationToken = default, IProgress<ScanProgressInfo>? progress = null)
    {
        if (setting == null)
            throw new ArgumentNullException(nameof(setting));

        var isolation = AppRuntime.DescribeIsolation(sourceRoot, setting.ArchiveRootPath);
        if (isolation != null)
            return PreviewResult.Fail(isolation);

        var validation = _paths.ValidateArchiveRoot(setting.ArchiveRootPath, sourceRoot, _context.ApplicationDirectory);
        if (!validation.IsValid)
            return PreviewResult.Fail(validation.Message);

        if (SameRoot(_context.ApplicationDirectory, sourceRoot))
            return PreviewResult.Fail(L.Get("Preview.AppOnSource"));

        var reporter = progress == null ? null : new ScanReporter(progress) { PhaseCode = ScanPhase.Enumerating };
        reporter?.Report(L.Get("Phrase.EnumeratingTheDesktop"), sourceRoot, 0, 0, force: true);

        string[] files;
        string[] directories;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            files = Directory.GetFiles(sourceRoot);
            directories = Directory.GetDirectories(sourceRoot);
        }
        catch (OperationCanceledException)
        {
            return PreviewResult.Cancel(L.Get("Scan.Cancelled"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return PreviewResult.Fail(L.Format("Phrase.ScanFailed", ex.Message));
        }

        var items = new List<FileMoveItem>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dateFolder = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var entries = new List<(string Path, bool Directory)>(files.Length + directories.Length);
        foreach (var file in files)
            entries.Add((file, false));
        foreach (var directory in directories)
            entries.Add((directory, true));
        if (reporter != null)
        {
            reporter.PhaseCode = ScanPhase.Previewing;
            reporter.Total = entries.Count;
            reporter.TotalKnown = true;
            reporter.Report(L.Get("Phrase.Checking"), string.Empty, 0, 0, force: true);
        }

        try
        {
            for (var index = 0; index < entries.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[index];
                var name = Path.GetFileName(entry.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (reporter != null)
        {
            reporter.Completed = index;
            reporter.ScopeName = name;
            reporter.Report(L.Get("Phrase.Checking"), name, 0, 0, force: false);
        }

        items.Add(BuildItem(entry.Path, entry.Directory, setting, validation.NormalizedArchive, dateFolder, mode, reserved, cancellationToken, reporter));
        if (reporter != null)
        {
            reporter.Completed = index + 1;
            reporter.ScopeName = name;
            reporter.Report(L.Get("Phrase.Checking"), name, 0, 0, force: index == entries.Count - 1);
        }
            }
        }
        catch (OperationCanceledException)
        {
            return PreviewResult.Cancel(L.Get("Scan.Cancelled"));
        }

        return PreviewResult.Ok(items, PreviewSignature.Compute(setting, sourceRoot));
    }

    public ExecuteResult Execute(
        ExecuteRequest request,
        IProgress<MoveProgressInfo>? progress = null,
        CancellationToken cancellationToken = default,
        SafeMoveHooks? hooks = null)
    {
        if (request == null)
            throw new ArgumentNullException(nameof(request));

        var signature = PreviewSignature.Compute(request.Setting, request.SourceRoot);
        if (!request.PreviewValid || !string.Equals(signature, request.PreviewSignature, StringComparison.Ordinal))
        {
            return new ExecuteResult { BlockReason = L.Get("Phrase.ThePreviewIsStalePreviewAgain") };
        }

        var isolation = AppRuntime.DescribeIsolation(request.SourceRoot, request.Setting.ArchiveRootPath);
        if (isolation != null)
            return new ExecuteResult { BlockReason = isolation };

        var validation = _paths.ValidateArchiveRoot(request.Setting.ArchiveRootPath, request.SourceRoot, _context.ApplicationDirectory);
        if (!validation.IsValid)
            return new ExecuteResult { BlockReason = validation.Message };

        var selected = request.Items.Where(SelectionPolicy.IsExecutableSelection).ToList();
        if (selected.Count == 0)
        {
            return new ExecuteResult
            {
                Started = true,
                Items = request.Items,
                BlockReason = string.Empty
            };
        }

        _history.InvalidateIndex();
        var guard = _history.EnsureIndex();
        if (guard.Unreadable)
        {
            return new ExecuteResult
            {
                Started = false,
                BlockReason =L.Format("Phrase.CouldNotReadHistoryOrganizingStopped", guard.UnreadableDetail),
                Items = request.Items
            };
        }

        ReportMove(progress, MoveStage.Rechecking, string.Empty, 0, selected.Count, 0, 0);
        var session = _history.Begin(request.Mode.ToString(), request.SourceRoot, validation.NormalizedArchive);
        guard = _history.EnsureIndex(session.Record.BatchId);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<FileMoveItem>();
        var cancelled = false;
        var historyBroken = false;
        var index = 0;

        foreach (var item in request.Items)
        {
            if (historyBroken)
            {
                if (SelectionPolicy.IsExecutableSelection(item) && IsUnresolved(item))
                    Mark(item, ItemStatus.Skipped, L.Get("Execute.HistoryNotWritten"), L.Get("Execute.HistoryNotWritten"));
                results.Add(item);
                continue;
            }

            if (!SelectionPolicy.IsExecutableSelection(item))
            {
                results.Add(item);
                continue;
            }

            if (guard.IsStale(session.Record.BatchId))
                guard = _history.EnsureIndex(session.Record.BatchId);
            if (guard.Unreadable)
            {
                Mark(item, ItemStatus.Skipped,L.Format("Phrase.CouldNotReadHistoryNothingWas2", guard.UnreadableDetail), guard.UnreadableDetail);
                item.IsSelected = false;
                results.Add(item);
                request.OnItemFinished?.Invoke(item);
                continue;
            }

            var open = guard.Find(item.SourcePath);
            if (open.Unreadable)
            {
                Mark(item, ItemStatus.Skipped,L.Format("Phrase.CouldNotReadHistoryNothingWas", open.Detail), open.Detail);
                item.IsSelected = false;
                results.Add(item);
                request.OnItemFinished?.Invoke(item);
                continue;
            }

            if (open.IsOpen)
            {
                var actual = open.Target;
                var staging = open.Staging;
                var shown = string.IsNullOrWhiteSpace(actual) ? L.Get("Phrase.HistoryDoesNotYetRecordThe") : actual;
                if (!string.IsNullOrWhiteSpace(actual))
                    item.TargetPath = actual;
                var text = string.IsNullOrWhiteSpace(staging)
                    ? L.Format("Organize.StillOpenTarget", shown)
                    : L.Format("Organize.StillOpenCopy", staging);
                Mark(item, ItemStatus.Protected, text, text);
                item.IsSelected = false;
                if (!TryPersist(session, item))
                    historyBroken = true;
                results.Add(item);
                request.OnItemFinished?.Invoke(item);
                continue;
            }

            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                Mark(item, ItemStatus.Cancelled, L.Get("Phrase.Cancelled2"), L.Get("Phrase.CancelledByYouNotMoved"));
                if (!TryPersist(session, item))
                    historyBroken = true;
                results.Add(item);
                request.OnItemFinished?.Invoke(item);
                continue;
            }

            try
            {
                ProcessItem(item, request, validation.NormalizedArchive, session, reserved, progress, cancellationToken, hooks, index, selected.Count);
                if (item.StatusCode == ItemStatus.Cancelled)
                    cancelled = true;
            }
            catch (HistoryWriteException)
            {
                historyBroken = true;
                if (IsUnresolved(item))
                    Mark(item, ItemStatus.Skipped, L.Get("Execute.HistoryNotWritten"), L.Get("Execute.HistoryNotWritten"));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                if (IsUnresolved(item))
                    Mark(item, ItemStatus.Cancelled, L.Get("Execute.Cancelled"), L.Get("Execute.CancelledUnconfirmed"));
                try
                {
                    Persist(session, item);
                }
                catch (HistoryWriteException)
                {
                    historyBroken = true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (IsUnresolved(item))
                    Mark(item, ItemStatus.Failed, ex.Message, ex.Message);
                try
                {
                    Persist(session, item);
                }
                catch (HistoryWriteException)
                {
                    historyBroken = true;
                }
            }

            results.Add(item);
            request.OnItemFinished?.Invoke(item);
            index++;
        }

        var successCount = results.Count(x => x.StatusCode == ItemStatus.Success);
        var failedCount = results.Count(x => x.StatusCode == ItemStatus.Failed);
        var partialCount = results.Count(x => x.StatusCode == ItemStatus.PartialComplete);
        var cancelCount = results.Count(x => x.StatusCode == ItemStatus.Cancelled);
        var state = historyBroken || failedCount > 0
            ? "CompletedWithErrors"
            : partialCount > 0
            ? "PartialComplete"
            : cancelCount > 0 && successCount > 0
                ? "CancelledPartial"
                : cancelCount > 0 || cancelled
                    ? "Cancelled"
                    : "Completed";
        ReportMove(progress, MoveStage.SavingRecord, string.Empty, selected.Count, selected.Count, 0, 0);
        string summary = string.Empty;
        string secondary = string.Empty;
        try
        {
            session.Finish(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            secondary = ex.Message;
        }

        try
        {
            summary = _history.WriteSummary(session);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            secondary = string.IsNullOrEmpty(secondary) ? ex.Message : secondary + " " + ex.Message;
        }

        _history.NoteBatchFinished(session.Record.BatchId);
        ReportMove(progress, MoveStage.Done, string.Empty, selected.Count, selected.Count, 0, 0);
        return new ExecuteResult
        {
            Started = true,
            BatchId = session.Record.BatchId,
            BatchFilePath = session.BatchFilePath,
            SummaryLogPath = summary,
            SecondaryError = secondary,
            Items = results
        };
    }

    private void ProcessItem(
        FileMoveItem item,
        ExecuteRequest request,
        string archiveRoot,
        BatchSession session,
        ISet<string> reserved,
        IProgress<MoveProgressInfo>? progress,
        CancellationToken cancellationToken,
        SafeMoveHooks? hooks,
        int index,
        int total)
    {
        var isDirectory = item.Kind == ItemKind.Directory;
        var exists = isDirectory ? Directory.Exists(item.SourcePath) : File.Exists(item.SourcePath);
        if (!exists)
        {
            Mark(item, ItemStatus.Failed, isDirectory ? L.Get("Phrase.TheSourceFolderDoesNotExist") : L.Get("Phrase.TheSourceFileDoesNotExist"), isDirectory ? L.Get("Phrase.TheSourceFolderDoesNotExist") : L.Get("Phrase.TheSourceFileDoesNotExist"));
            Persist(session, item);
            return;
        }

        if (File.GetAttributes(item.SourcePath).HasFlag(FileAttributes.Directory) != isDirectory)
        {
            Mark(item, ItemStatus.Failed, L.Get("Phrase.TheTypeChangedAfterPreview"), L.Get("Phrase.TheTypeChangedAfterPreview"));
            Persist(session, item);
            return;
        }

        var limits = item.FullScanAccepted ? InspectionLimits.Full : InspectionLimits.Quick;
        var decision = _protection.Evaluate(item.SourcePath, isDirectory, request.Setting, _context, limits, cancellationToken);
        if (decision.Disposition == ProtectionDisposition.Protect)
        {
            ApplyDecision(item, decision);
            item.StatusCode = ItemStatus.Protected;
            item.IsSelected = false;
            Persist(session, item);
            return;
        }

        if (decision.Disposition == ProtectionDisposition.Confirm && !item.UserConfirmed)
        {
            ApplyDecision(item, decision);
            item.StatusCode = ItemStatus.Skipped;
            item.IsSelected = false;
            item.Remark = L.Get("Phrase.UnconfirmedItemsWereSkipped");
            Persist(session, item);
            return;
        }

        if (decision.Disposition == ProtectionDisposition.ScanRequired || item.StatusCode == ItemStatus.NeedsFullScan)
        {
            ApplyDecision(item, decision);
            Mark(item, ItemStatus.NeedsFullScan, L.Get("Phrase.ThisLargeFolderHasNotBeen2"), L.Get("Phrase.AnItemCanBeOrganizedOnly"));
            item.IsSelected = false;
            Persist(session, item);
            return;
        }

        if (!SameFingerprint(item, decision))
        {
            Mark(item, ItemStatus.Skipped, L.Get("Phrase.TheContentChangedAfterPreviewPreview"), L.Get("Phrase.TheContentChangedAfterPreviewPreview"));
            item.IsSelected = false;
            Persist(session, item);
            return;
        }

        var desired = string.IsNullOrWhiteSpace(item.PlannedTargetPath) ? item.TargetPath : item.PlannedTargetPath;
        if (string.IsNullOrWhiteSpace(desired))
        {
            Mark(item, ItemStatus.Failed, L.Get("Phrase.TheDestinationPathIsEmpty"), L.Get("Phrase.TheDestinationPathIsEmpty"));
            Persist(session, item);
            return;
        }

        var record = ToRecord(item);
        record.Stage = MoveStages.Planned;
        try
        {
            session.Upsert(record);
            session.Journal(item.Id, MoveStages.Planned, item.SourcePath, desired, string.Empty, item.FingerprintHash, "begin");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new HistoryWriteException(ex.Message, ex);
        }

            var result = _move.Move(
            item.SourcePath,
            desired,
            isDirectory,
            archiveRoot,
            session.Record.BatchId,
            reserved,
            progress == null ? null : new RelayProgress(progress, item.Name, index, total),
            cancellationToken,
            hooks,
            (stage, source, target, staging, hash, detail) =>
            {
                record.Stage = stage;
                record.ActualTargetPath = target;
                record.StagingPath = staging;
                record.ContentHash = hash;
                session.Journal(item.Id, stage, source, target, staging, hash, detail);
                session.Upsert(record);
            },
            item.Name);

        item.StatusCode = result.Status;
        item.MoveMethod = result.Method;
        item.Stage = result.Stage;
        item.TargetPath = string.IsNullOrWhiteSpace(result.ActualTargetPath) ? item.TargetPath : result.ActualTargetPath;
        item.ContentHash = result.ContentHash;
        item.FileCount = result.FileCount == 0 ? item.FileCount : result.FileCount;
        item.SizeBytes = result.TotalBytes == 0 ? item.SizeBytes : result.TotalBytes;
        item.SourceDeleted = result.SourceDeleted;
        item.SourceIntact = result.SourceIntact;
        item.ErrorMessage = result.Error;
        item.FailureCode = result.FailureCode;
        item.FailureDetail = result.FailureDetail;
        item.SourceVolumeSerial = result.SourceVolumeSerial;
        item.SourceFileIndex = result.SourceFileIndex;
        item.ZoneToken = result.ZoneToken;
        item.AclDigest = result.AclDigest;
        item.Remark = result.Status == ItemStatus.Success && !string.Equals(item.PlannedTargetPath, item.TargetPath, StringComparison.OrdinalIgnoreCase)
            ?L.Format("Phrase.ActualDestination", result.Remark, item.TargetPath): result.Remark;
        if (result.Status == ItemStatus.PartialComplete && !item.Remark.Contains(item.TargetPath, StringComparison.OrdinalIgnoreCase))
            item.Remark = L.Format("Phrase.ActualDestinationRecoverItOrHandle", item.Remark, item.TargetPath);
        if (result.Status is ItemStatus.Success or ItemStatus.PartialComplete or ItemStatus.Failed or ItemStatus.Cancelled)
            item.IsSelected = false;
        Persist(session, item);
    }

    public ProtectionDecision EvaluateFullScan(FileMoveItem item, AppSetting setting, CancellationToken cancellationToken, IProgress<int>? progress, ScanReporter? reporter = null)
    {
        if (reporter != null)
        {
            reporter.PhaseCode = ScanPhase.FullScan;
            reporter.ScopeName = item.Name;
            reporter.TotalKnown = false;
            reporter.Completed = 0;
            reporter.Total = 0;
            reporter.Report(L.Get("Phrase.Checking"), item.Name, 0, 0, force: true);
        }

        return _protection.Evaluate(item.SourcePath, item.Kind == ItemKind.Directory, setting, _context, InspectionLimits.Full, cancellationToken, progress, reporter);
    }

    public void ApplyFullScanDecision(FileMoveItem item, ProtectionDecision decision)
    {
        ApplyDecision(item, decision);
        item.FullScanAccepted = decision.Disposition == ProtectionDisposition.Allow;
        item.IsSelected = item.FullScanAccepted;
        item.StatusCode = decision.Disposition switch
        {
            ProtectionDisposition.Allow => ItemStatus.PendingMove,
            ProtectionDisposition.Confirm => ItemStatus.PendingConfirm,
            ProtectionDisposition.Protect => ItemStatus.Protected,
            _ => ItemStatus.NeedsFullScan
        };
        if (decision.Disposition == ProtectionDisposition.Allow && string.IsNullOrWhiteSpace(item.Remark))
            item.Remark = L.Get("Phrase.ThisLargeFolderHasBeenChecked");
    }

    public void ApplyFullScan(FileMoveItem item, AppSetting setting, CancellationToken cancellationToken, IProgress<int>? progress, ScanReporter? reporter = null)
    {
        ApplyFullScanDecision(item, EvaluateFullScan(item, setting, cancellationToken, progress, reporter));
    }

    private FileMoveItem BuildItem(
        string path,
        bool isDirectory,
        AppSetting setting,
        string archiveRoot,
        string dateFolder,
        CleanMode mode,
        ISet<string> reserved,
        CancellationToken cancellationToken,
        ScanReporter? reporter = null)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var extension = isDirectory ? string.Empty : Path.GetExtension(name);
        var decision = _protection.Evaluate(path, isDirectory, setting, _context, InspectionLimits.Quick, cancellationToken, null, reporter);
        var kind = !isDirectory && FileProtectionService.ForcedExtensions.Contains(extension)
            ? ItemKind.Shortcut
            : isDirectory ? ItemKind.Directory : ItemKind.File;

        var item = new FileMoveItem
        {
            Name = name,
            Kind = kind,
            Extension = extension,
            SourcePath = path,
            CategoryKey = kind == ItemKind.Shortcut
                ? CategoryKey.Shortcuts
                : isDirectory ? CategoryKey.Folders : _categories.GetCategoryName(extension)
        };
        item.ArchiveSegment = L.Segment(item.CategoryKey);
        item.CategoryName = L.Category(item.CategoryKey);
        ApplyDecision(item, decision);

        if (decision.Disposition == ProtectionDisposition.Protect)
        {
            item.StatusCode = ItemStatus.Protected;
            item.IsSelected = false;
            return item;
        }

        if (decision.Disposition == ProtectionDisposition.Confirm)
        {
            item.StatusCode = ItemStatus.PendingConfirm;
            item.IsSelected = false;
            AssignTarget(item, archiveRoot, dateFolder, reserved);
            return item;
        }

        if (decision.Disposition == ProtectionDisposition.ScanRequired)
        {
            item.StatusCode = ItemStatus.NeedsFullScan;
            item.IsSelected = false;
            item.FullScanAccepted = false;
            AssignTarget(item, archiveRoot, dateFolder, reserved);
            return item;
        }

        if (isDirectory && mode == CleanMode.Auto && !setting.EnableAutoCleanFolders)
        {
            item.StatusCode = ItemStatus.Skipped;
            item.IsSelected = false;
            item.Remark = L.Get("Phrase.AutoCleanDoesNotIncludeOrdinary");
            return item;
        }

        item.StatusCode = ItemStatus.PendingMove;
        item.IsSelected = true;
        AssignTarget(item, archiveRoot, dateFolder, reserved);
        return item;
    }

    private static void AssignTarget(FileMoveItem item, string archiveRoot, string dateFolder, ISet<string> reserved)
    {
        if (item.Kind == ItemKind.Shortcut)
            return;
        if (string.IsNullOrWhiteSpace(item.ArchiveSegment))
            item.ArchiveSegment = L.Segment(item.CategoryKey);
        var desired = Path.Combine(archiveRoot, dateFolder, item.ArchiveSegment, item.Name);
        item.TargetPath = SafeMoveService.AllocateUniquePath(desired, reserved, item.Kind == ItemKind.Directory);
        item.PlannedTargetPath = item.TargetPath;
    }

    private static void ApplyDecision(FileMoveItem item, ProtectionDecision decision)
    {
        item.Disposition = decision.Disposition;
        item.Rule = decision.Rule;
        item.Remark = decision.Reason;
        item.SizeBytes = decision.SizeBytes;
        item.ModifiedAtUtc = decision.ModifiedAtUtc;
        item.FileCount = decision.FileCount;
        item.FingerprintHash = decision.FingerprintHash;
        item.FingerprintLength = decision.FingerprintLength;
        item.FingerprintTicks = decision.FingerprintTicks;
        item.FingerprintEntries = decision.FingerprintEntries;
        item.FingerprintTotalBytes = decision.FingerprintTotalBytes;
    }

    private static bool SameFingerprint(FileMoveItem item, ProtectionDecision decision)
    {
        return item.FingerprintLength == decision.FingerprintLength
               && item.FingerprintTicks == decision.FingerprintTicks
               && item.FingerprintEntries == decision.FingerprintEntries
               && item.FingerprintTotalBytes == decision.FingerprintTotalBytes
               && string.Equals(item.FingerprintHash, decision.FingerprintHash, StringComparison.OrdinalIgnoreCase);
    }

    private static void Mark(FileMoveItem item, ItemStatus status, string remark, string error)
    {
        item.StatusCode = status;
        item.Remark = remark;
        item.ErrorMessage = error;
        item.Stage = status.ToString();
    }

    private static void Persist(BatchSession session, FileMoveItem item)
    {
        try
        {
            session.Upsert(ToRecord(item));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new HistoryWriteException(ex.Message, ex);
        }
    }

    private static bool TryPersist(BatchSession session, FileMoveItem item)
    {
        try
        {
            Persist(session, item);
            return true;
        }
        catch (HistoryWriteException)
        {
            return false;
        }
    }

    private static bool IsUnresolved(FileMoveItem item)
        => item.StatusCode is ItemStatus.PendingMove or ItemStatus.PendingConfirm;

    private static bool SameRoot(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        try
        {
            var a = Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var b = Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }

    private sealed class HistoryWriteException : IOException
    {
        public HistoryWriteException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    private static CleanBatchItemRecord ToRecord(FileMoveItem item) => new()
    {
        ItemId = item.Id,
        Name = item.Name,
        Kind = LegacyHistoryTokens.EncodeKind(item.Kind),
        KindCode = item.Kind.ToString(),
        CategoryName = LegacyHistoryTokens.EncodeCategory(item.CategoryKey),
        CategoryKey = item.CategoryKey,
        ArchiveSegment = item.ArchiveSegment,
        SourcePath = item.SourcePath,
        PlannedTargetPath = item.PlannedTargetPath,
        ActualTargetPath = item.TargetPath,
        Status = LegacyHistoryTokens.EncodeStatus(item.StatusCode),
        StatusCode = item.StatusCode.ToString(),
        Stage = string.IsNullOrWhiteSpace(item.Stage) ? item.StatusCode.ToString() : item.Stage,
        MoveMethod = item.MoveMethod.ToString(),
        FileCount = item.FileCount,
        TotalBytes = item.SizeBytes < 0 ? 0 : item.SizeBytes,
        ContentHash = item.ContentHash,
        FailureCode = item.FailureCode,
        FailureDetail = item.FailureDetail,
        SourceVolumeSerial = item.SourceVolumeSerial,
        SourceFileIndex = item.SourceFileIndex,
        ZoneToken = item.ZoneToken,
        AclDigest = item.AclDigest,
        ProtectionReason = item.Remark,
        Error = item.ErrorMessage,
        Remark = item.Remark,
        SourceDeleted = item.SourceDeleted,
        CompletedAt = DateTime.Now
    };

    private static void ReportMove(IProgress<MoveProgressInfo>? progress, MoveStage stage, string name, int index, int count, long done, long total)
    {
        progress?.Report(new MoveProgressInfo
        {
            Stage = stage.ToString(),
            StageCode = stage,
            ItemName = name,
            ItemIndex = index,
            ItemCount = count,
            BytesDone = done,
            BytesTotal = total
        });
    }

    private sealed class RelayProgress : IProgress<MoveProgressInfo>
    {
        private readonly IProgress<MoveProgressInfo> _inner;
        private readonly string _name;
        private readonly int _index;
        private readonly int _total;

        public RelayProgress(IProgress<MoveProgressInfo> inner, string name, int index, int total)
        {
            _inner = inner;
            _name = name;
            _index = index;
            _total = total;
        }

        public void Report(MoveProgressInfo info)
        {
            _inner.Report(new MoveProgressInfo
            {
                ItemName = _name,
                Stage = info.Stage,
                StageCode = info.StageCode,
                CurrentFile = info.CurrentFile,
                BytesDone = info.BytesDone,
                BytesTotal = info.BytesTotal,
                ItemIndex = _index,
                ItemCount = _total
            });
        }
    }
}
