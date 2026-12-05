using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

/// <summary>
/// 整理预览与执行。预览不创建目录、不移动文件。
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

        var reporter = progress == null ? null : new ScanReporter(progress) { Phase = "正在扫描桌面" };
        reporter?.Report("正在枚举桌面", sourceRoot, 0, 0, force: true);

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
            return PreviewResult.Fail("扫描已取消");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return PreviewResult.Fail("扫描失败：" + ex.Message);
        }

        var items = new List<FileMoveItem>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dateFolder = DateTime.Now.ToString("yyyy-MM-dd");
        var entries = new List<(string Path, bool Directory)>(files.Length + directories.Length);
        foreach (var file in files)
            entries.Add((file, false));
        foreach (var directory in directories)
            entries.Add((directory, true));
        if (reporter != null)
        {
            reporter.Phase = "正在预览扫描";
            reporter.Total = entries.Count;
            reporter.TotalKnown = true;
            reporter.Report("正在检查", string.Empty, 0, 0, force: true);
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
            reporter.Report("正在检查", name, 0, 0, force: false);
        }

        items.Add(BuildItem(entry.Path, entry.Directory, setting, validation.NormalizedArchive, dateFolder, mode, reserved, cancellationToken, reporter));
        if (reporter != null)
        {
            reporter.Completed = index + 1;
            reporter.ScopeName = name;
            reporter.Report("正在检查", name, 0, 0, force: index == entries.Count - 1);
        }
            }
        }
        catch (OperationCanceledException)
        {
            return PreviewResult.Fail("扫描已取消");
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
            return new ExecuteResult { BlockReason = "预览已失效，请重新预览" };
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
                BlockReason = "无法读取历史日志，已停止整理，没有移动任何项目：" + guard.UnreadableDetail,
                Items = request.Items
            };
        }

        ReportMove(progress, "正在执行安全复核", string.Empty, 0, selected.Count, 0, 0);
        var session = _history.Begin(request.Mode.ToString(), request.SourceRoot, validation.NormalizedArchive);
        guard = _history.EnsureIndex(session.Record.BatchId);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<FileMoveItem>();
        var cancelled = false;
        var index = 0;

        foreach (var item in request.Items)
        {
            if (!SelectionPolicy.IsExecutableSelection(item))
            {
                results.Add(item);
                continue;
            }

            if (guard.IsStale(session.Record.BatchId))
                guard = _history.EnsureIndex(session.Record.BatchId);
            if (guard.Unreadable)
            {
                Mark(item, ItemStatus.Skipped, "无法读取历史日志，本次未移动：" + guard.UnreadableDetail, guard.UnreadableDetail);
                item.IsSelected = false;
                results.Add(item);
                request.OnItemFinished?.Invoke(item);
                continue;
            }

            var open = guard.Find(item.SourcePath);
            if (open.Unreadable)
            {
                Mark(item, ItemStatus.Skipped, "无法读取历史日志，本次未移动：" + open.Detail, open.Detail);
                item.IsSelected = false;
                results.Add(item);
                request.OnItemFinished?.Invoke(item);
                continue;
            }

            if (open.IsOpen)
            {
                var actual = open.Target;
                var staging = open.Staging;
                var shown = string.IsNullOrWhiteSpace(actual) ? "历史中尚未记录实际目标" : actual;
                if (!string.IsNullOrWhiteSpace(actual))
                    item.TargetPath = actual;
                var text = "已有未完成迁移，请先在历史记录中恢复或人工处理，本次不会再次复制。";
                text += string.IsNullOrWhiteSpace(staging)
                    ? "实际目标：" + shown
                    : "临时副本：" + staging + "。请打开位置后人工处理，程序不会自动删除。";
                Mark(item, ItemStatus.Protected, text, text);
                item.IsSelected = false;
                results.Add(item);
                Persist(session, item);
                request.OnItemFinished?.Invoke(item);
                continue;
            }

            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                Mark(item, ItemStatus.Cancelled, "已取消", "用户取消，未移动");
                results.Add(item);
                Persist(session, item);
                request.OnItemFinished?.Invoke(item);
                continue;
            }

            try
            {
                ProcessItem(item, request, validation.NormalizedArchive, session, reserved, progress, cancellationToken, hooks, index, selected.Count);
                if (item.StatusCode == ItemStatus.Cancelled)
                    cancelled = true;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                if (item.StatusCode == ItemStatus.PendingMove || item.StatusCode == ItemStatus.PendingConfirm)
                    Mark(item, ItemStatus.Cancelled, "已取消", "用户取消，未移动。源数据状态未确认，请查看历史");
                Persist(session, item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Mark(item, ItemStatus.Failed, ex.Message, ex.Message);
                Persist(session, item);
            }

            results.Add(item);
            request.OnItemFinished?.Invoke(item);
            index++;
        }

        var successCount = results.Count(x => x.StatusCode == ItemStatus.Success);
        var failedCount = results.Count(x => x.StatusCode == ItemStatus.Failed);
        var partialCount = results.Count(x => x.StatusCode == ItemStatus.PartialComplete);
        var cancelCount = results.Count(x => x.StatusCode == ItemStatus.Cancelled);
        var state = partialCount > 0
            ? "PartialComplete"
            : cancelCount > 0 && successCount > 0
                ? "CancelledPartial"
                : cancelCount > 0 || cancelled
                    ? "Cancelled"
                    : failedCount > 0
                        ? "CompletedWithErrors"
                        : "Completed";
        ReportMove(progress, "正在保存整理记录", string.Empty, selected.Count, selected.Count, 0, 0);
        session.Finish(state);
        var summary = _history.WriteSummary(session);
        ReportMove(progress, "整理完成", string.Empty, selected.Count, selected.Count, 0, 0);
        return new ExecuteResult
        {
            Started = true,
            BatchId = session.Record.BatchId,
            BatchFilePath = session.BatchFilePath,
            SummaryLogPath = summary,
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
            Mark(item, ItemStatus.Failed, isDirectory ? "源文件夹不存在" : "源文件不存在", isDirectory ? "源文件夹不存在" : "源文件不存在");
            Persist(session, item);
            return;
        }

        if (File.GetAttributes(item.SourcePath).HasFlag(FileAttributes.Directory) != isDirectory)
        {
            Mark(item, ItemStatus.Failed, "预览后类型已变化", "预览后类型已变化");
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
            item.Remark = "待确认项目未确认，已跳过";
            Persist(session, item);
            return;
        }

        if (decision.Disposition == ProtectionDisposition.ScanRequired || item.StatusCode == ItemStatus.NeedsFullScan)
        {
            ApplyDecision(item, decision);
            Mark(item, ItemStatus.NeedsFullScan, "需要完整安全扫描", "需要完整安全扫描后才能整理。自动整理不会移动尚未完成完整扫描的普通文件夹");
            item.IsSelected = false;
            Persist(session, item);
            return;
        }

        if (!SameFingerprint(item, decision))
        {
            Mark(item, ItemStatus.Skipped, "预览后内容已变化，请重新预览", "预览后内容已变化，请重新预览");
            item.IsSelected = false;
            Persist(session, item);
            return;
        }

        var desired = string.IsNullOrWhiteSpace(item.PlannedTargetPath) ? item.TargetPath : item.PlannedTargetPath;
        if (string.IsNullOrWhiteSpace(desired))
        {
            Mark(item, ItemStatus.Failed, "目标路径为空", "目标路径为空");
            Persist(session, item);
            return;
        }

        var record = ToRecord(item);
        record.Stage = MoveStages.Planned;
        session.Upsert(record);
        session.Journal(item.Id, MoveStages.Planned, item.SourcePath, desired, string.Empty, item.FingerprintHash, "开始移动");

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
            ? result.Remark + "。实际目标：" + item.TargetPath
            : result.Remark;
        if (result.Status == ItemStatus.PartialComplete && !item.Remark.Contains(item.TargetPath, StringComparison.OrdinalIgnoreCase))
            item.Remark += "。实际目标：" + item.TargetPath + "。请在整理历史中恢复或人工处理";
        if (result.Status is ItemStatus.Success or ItemStatus.PartialComplete or ItemStatus.Failed or ItemStatus.Cancelled)
            item.IsSelected = false;
        Persist(session, item);
    }

    public void ApplyFullScan(FileMoveItem item, AppSetting setting, CancellationToken cancellationToken, IProgress<int>? progress, ScanReporter? reporter = null)
    {
        if (reporter != null)
        {
            reporter.Phase = "正在完整扫描";
            reporter.ScopeName = item.Name;
            reporter.TotalKnown = false;
            reporter.Completed = 0;
            reporter.Total = 0;
            reporter.Report("正在检查", item.Name, 0, 0, force: true);
        }

        var decision = _protection.Evaluate(item.SourcePath, item.Kind == ItemKind.Directory, setting, _context, InspectionLimits.Full, cancellationToken, progress, reporter);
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
            item.Remark = "完整安全扫描通过";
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
            CategoryName = kind == ItemKind.Shortcut
                ? "快捷方式"
                : isDirectory ? "文件夹" : _categories.GetCategoryName(extension)
        };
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
            item.Remark = "自动整理未包含普通文件夹";
            return item;
        }

        item.StatusCode = ItemStatus.PendingMove;
        item.IsSelected = true;
        AssignTarget(item, archiveRoot, dateFolder, reserved);
        return item;
    }

    private static void AssignTarget(FileMoveItem item, string archiveRoot, string dateFolder, ISet<string> reserved)
    {
        var category = item.Kind == ItemKind.Directory ? "文件夹" : item.CategoryName;
        var desired = Path.Combine(archiveRoot, dateFolder, category, item.Name);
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
        var record = ToRecord(item);
        session.Upsert(record);
    }

    private static CleanBatchItemRecord ToRecord(FileMoveItem item) => new()
    {
        ItemId = item.Id,
        Name = item.Name,
        Kind = ItemStatusText.KindText(item.Kind),
        CategoryName = item.CategoryName,
        SourcePath = item.SourcePath,
        PlannedTargetPath = item.PlannedTargetPath,
        ActualTargetPath = item.TargetPath,
        Status = item.StatusText,
        Stage = string.IsNullOrWhiteSpace(item.Stage) ? item.StatusText : item.Stage,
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

    private static void ReportMove(IProgress<MoveProgressInfo>? progress, string stage, string name, int index, int count, long done, long total)
    {
        progress?.Report(new MoveProgressInfo
        {
            Stage = stage,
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
                CurrentFile = info.CurrentFile,
                BytesDone = info.BytesDone,
                BytesTotal = info.BytesTotal,
                ItemIndex = _index,
                ItemCount = _total
            });
        }
    }
}
