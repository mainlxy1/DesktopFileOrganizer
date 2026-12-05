using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public sealed class BatchSession
{
    private readonly object _gate = new();
    private readonly string _journalPath;

    public BatchSession(CleanBatchRecord record, string batchFilePath, string journalPath)
    {
        Record = record;
        BatchFilePath = batchFilePath;
        _journalPath = journalPath;
    }

    public CleanBatchRecord Record { get; }

    public string BatchFilePath { get; }

    public void Journal(string itemId, string stage, string source, string target, string staging, string contentHash, string detail)
    {
        var line = new JournalLine
        {
            Time = DateTime.Now,
            ItemId = itemId,
            Stage = stage,
            Source = source,
            Target = target,
            Staging = staging,
            Detail = detail,
            ContentHash = contentHash
        };

        lock (_gate)
        {
            var directory = Path.GetDirectoryName(_journalPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            using var stream = new FileStream(_journalPath, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
            writer.WriteLine(System.Text.Json.JsonSerializer.Serialize(line, JsonHelper.CompactOptions));
            writer.Flush();
            stream.Flush(true);
        }
    }

    public void Upsert(CleanBatchItemRecord item)
    {
        lock (_gate)
        {
            var index = Record.Items.FindIndex(x => x.ItemId == item.ItemId);
            if (index >= 0)
                Record.Items[index] = item;
            else
                Record.Items.Add(item);
            AtomicFile.WriteAllText(BatchFilePath, JsonHelper.Serialize(Record));
        }
    }

    public void Finish(string state)
    {
        lock (_gate)
        {
            Record.State = state;
            Record.FinishedAt = DateTime.Now;
            AtomicFile.WriteAllText(BatchFilePath, JsonHelper.Serialize(Record));
        }
    }
}

public sealed class CleanHistoryService
{
    private readonly string _logsDirectory;
    private readonly SafeMoveService _move;
    private readonly object _indexGate = new();
    private MigrationIndex? _index;

    public CleanHistoryService(string? logsDirectory = null, SafeMoveService? move = null)
    {
        _logsDirectory = logsDirectory ?? PathHelper.LogsDirectory;
        _move = move ?? new SafeMoveService();
    }

    public string LogsDirectory => _logsDirectory;

    public int LastIndexReads { get; private set; }

    public void InvalidateIndex()
    {
        lock (_indexGate)
            _index = null;
    }

    public MigrationIndex EnsureIndex() => EnsureIndex(null);

    public MigrationIndex EnsureIndex(string? ignoreBatchId)
    {
        lock (_indexGate)
        {
            if (_index != null && !_index.IsStale(ignoreBatchId))
                return _index;
        }

        var loaded = MigrationIndex.Load(_logsDirectory);
        lock (_indexGate)
        {
            _index = loaded;
            LastIndexReads = loaded.JournalReads;
            return _index;
        }
    }

    public OpenMigrationHit LookupOpenMigration(string source) => EnsureIndex().Find(source);

    public bool HasOpenMigration(string source)
    {
        var hit = LookupOpenMigration(source);
        if (hit.Unreadable)
            throw new IOException("无法读取历史日志，不能把未完成迁移当成不存在：" + hit.Detail);
        return hit.IsOpen;
    }

    public string OpenMigrationTarget(string source)
    {
        var hit = LookupOpenMigration(source);
        if (hit.Unreadable)
            throw new IOException("无法读取历史日志，不能把未完成迁移当成不存在：" + hit.Detail);
        return hit.Target;
    }

    public string OpenMigrationStaging(string source)
    {
        var hit = LookupOpenMigration(source);
        if (hit.Unreadable)
            throw new IOException("无法读取历史日志，不能把未完成迁移当成不存在：" + hit.Detail);
        return hit.Staging;
    }

    public JournalLine? FindOpenMigration(string source)
    {
        var hit = LookupOpenMigration(source);
        if (hit.Unreadable)
            throw new IOException("无法读取历史日志，不能把未完成迁移当成不存在：" + hit.Detail);
        if (!hit.IsOpen)
            return null;
        return new JournalLine
        {
            Source = source,
            Target = hit.Target,
            Staging = hit.Staging,
            Detail = hit.Detail,
            Stage = MoveStages.Partial
        };
    }

    public int AcknowledgeBatch(string batchFile)
    {
        CleanBatchRecord? record;
        try
        {
            record = LoadBatch(batchFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _ = ex.Message;
            return 0;
        }

        if (record == null || string.IsNullOrWhiteSpace(record.BatchId))
            return 0;
        InvalidateIndex();
        var journal = Path.Combine(_logsDirectory, "batches", record.BatchId + ".journal.jsonl");
        if (!File.Exists(journal))
            return 0;
        var last = ReadLastLines(journal);
        var count = 0;
        foreach (var line in last.Values)
        {
            if (!IsOpenMigration(line))
                continue;
            var ack = new JournalLine
            {
                Time = DateTime.Now,
                ItemId = line.ItemId,
                Stage = MoveStages.Acknowledged,
                Source = line.Source,
                Target = line.Target,
                Staging = line.Staging,
                ContentHash = line.ContentHash,
                Detail = "用户确认已人工处理。未删除源文件和目标文件"
            };
            File.AppendAllText(journal, System.Text.Json.JsonSerializer.Serialize(ack, JsonHelper.CompactOptions) + Environment.NewLine);
            count++;
        }

        InvalidateIndex();
        return count;
    }

    public IReadOnlyList<ResidualDirectoryFinding> InspectResidualDirectories(IEnumerable<string>? whitelist = null)
    {
        var names = WhiteNames(whitelist);
        var findings = new List<ResidualDirectoryFinding>();
        var batchDir = Path.Combine(_logsDirectory, "batches");
        if (!Directory.Exists(batchDir))
            return findings;
        foreach (var file in Directory.GetFiles(batchDir, "*.json"))
        {
            CleanBatchRecord? record;
            try
            {
                record = LoadBatch(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                findings.Add(new ResidualDirectoryFinding { BatchFile = file, CanClean = false, Reason = "无法读取历史记录：" + ex.Message });
                continue;
            }

            if (record == null)
                continue;
            foreach (var item in record.Items)
            {
                if (!IsDirectoryItem(item) || item.Status != ItemStatusText.ToText(ItemStatus.PartialComplete) || item.ResidualCleaned)
                    continue;
                findings.Add(DescribeResidual(file, record, item, names));
            }
        }

        return findings;
    }

    public ResidualCleanupResult CleanResidualDirectory(string batchFile, string itemId, bool confirmed, IEnumerable<string>? whitelist, CancellationToken cancellationToken)
    {
        _ = batchFile;
        _ = itemId;
        _ = confirmed;
        _ = whitelist;
        _ = cancellationToken;
        return new ResidualCleanupResult
        {
            Cleaned = false,
            UndoReady = false,
            Message = "残留目录只提供核对，程序不自动删除。请人工确认原目录和归档目录后再处理。"
        };
    }

    private static HashSet<string> WhiteNames(IEnumerable<string>? whitelist)
        => new(whitelist ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

    private static bool IsDirectoryItem(CleanBatchItemRecord item)
        => item.Kind == ItemStatusText.KindText(ItemKind.Directory);

    private ResidualDirectoryFinding DescribeResidual(string file, CleanBatchRecord record, CleanBatchItemRecord item, ISet<string> whitelist)
    {
        var finding = new ResidualDirectoryFinding
        {
            BatchFile = file,
            BatchId = record.BatchId,
            ItemId = item.ItemId,
            Name = item.Name,
            Source = item.SourcePath,
            Target = item.ActualTargetPath,
            OriginalFailure = string.IsNullOrWhiteSpace(item.Remark) ? item.Error : item.Remark,
            FailureCode = item.FailureCode
        };
        string reason;
        var can = ResidualEligible(item, whitelist, out reason);
        return new ResidualDirectoryFinding
        {
            BatchFile = finding.BatchFile,
            BatchId = finding.BatchId,
            ItemId = finding.ItemId,
            Name = finding.Name,
            Source = finding.Source,
            Target = finding.Target,
            OriginalFailure = finding.OriginalFailure,
            FailureCode = finding.FailureCode,
            CanClean = can,
            Reason = reason
        };
    }

    private bool ResidualEligible(CleanBatchItemRecord item, ISet<string> whitelist, out string reason)
    {
        reason = string.Empty;
        if (item.ResidualCleaned)
        {
            reason = "残留目录已经清理";
            return false;
        }

        if (!IsDirectoryItem(item) || item.Status != ItemStatusText.ToText(ItemStatus.PartialComplete))
        {
            reason = "不是部分完成的文件夹记录";
            return false;
        }

        if (string.IsNullOrWhiteSpace(item.SourcePath) || string.IsNullOrWhiteSpace(item.ActualTargetPath) || string.IsNullOrWhiteSpace(item.ContentHash))
        {
            reason = "旧日志缺少可靠校验信息，不能自动清理";
            return false;
        }

        if (item.SourceVolumeSerial == 0 || item.SourceFileIndex == 0)
        {
            reason = "旧日志缺少可靠目录身份，不能自动清理。请人工核对原目录和归档目录";
            return false;
        }

        if (!Directory.Exists(item.SourcePath))
        {
            reason = "原目录已经不存在";
            return false;
        }

        if (NativeFileSystem.IsReparsePoint(item.SourcePath))
        {
            reason = "原目录是重解析点";
            return false;
        }

        var identity = NativeFileSystem.TryGetIdentity(item.SourcePath);
        if (identity == null || identity.Value.VolumeSerial != item.SourceVolumeSerial || identity.Value.FileIndex != item.SourceFileIndex)
        {
            reason = "同名目录已不是当初迁移留下的目录";
            return false;
        }

        if (BlockedLocation(item.SourcePath, whitelist, out reason))
            return false;
        try
        {
            if (Directory.EnumerateFileSystemEntries(item.SourcePath).Any())
            {
                reason = "原目录不是空目录";
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = "无法确认原目录为空：" + ex.Message;
            return false;
        }

        var streams = NativeFileSystem.QueryStreams(item.SourcePath);
        if (!streams.Readable)
        {
            reason = "无法读取目录备用数据流：" + streams.Reason;
            return false;
        }

        var zone = false;
        foreach (var name in streams.Names)
        {
            if (name.Equals("::$DATA", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.Equals(":Zone.Identifier:$DATA", StringComparison.OrdinalIgnoreCase))
            {
                zone = true;
                continue;
            }

            reason = "原目录存在未知备用数据流";
            return false;
        }

        if (string.IsNullOrWhiteSpace(item.ZoneToken))
        {
            if (zone)
            {
                reason = "历史没有记录下载标记，不能确认当前目录";
                return false;
            }
        }
        else if (!string.Equals(NativeFileSystem.ZoneToken(item.SourcePath), item.ZoneToken, StringComparison.Ordinal))
        {
            reason = "目录下载标记与历史记录不一致";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(item.AclDigest))
        {
            var acl = NativeFileSystem.GetDaclDigest(item.SourcePath);
            if (!string.Equals(acl, item.AclDigest, StringComparison.Ordinal))
            {
                reason = "目录权限与历史记录不一致";
                return false;
            }
        }

        if (!Directory.Exists(item.ActualTargetPath))
        {
            reason = "归档目录不存在";
            return false;
        }

        if (NativeFileSystem.IsReparsePoint(item.ActualTargetPath))
        {
            reason = "归档目录是重解析点";
            return false;
        }

        string hash;
        try
        {
            hash = _move.ComputeContentHash(item.ActualTargetPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            reason = "无法重新核对归档内容：" + ex.Message;
            return false;
        }

        if (!string.Equals(hash, item.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            reason = "归档内容与历史校验不一致";
            return false;
        }

        reason = "归档正文与历史校验一致。程序不自动删除残留目录，请人工核对原目录和归档目录。";
        return false;
    }

    private static bool BlockedLocation(string path, ISet<string> whitelist, out string reason)
    {
        reason = string.Empty;
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "路径不合法";
            return true;
        }

        var name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (whitelist.Contains(name) || FileProtectionService.ProjectDirectoryNames.Contains(name))
        {
            reason = "目录属于白名单或开发项目";
            return true;
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programs86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (IsUnder(full, windows) || IsUnder(full, programs) || IsUnder(full, programs86) || IsUnder(full, AppContext.BaseDirectory))
        {
            reason = "目录位于系统、程序或本程序目录";
            return true;
        }

        return false;
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return false;
        var fullRoot = Path.GetFullPath(root);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
            fullRoot += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), fullRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsOpenMigrationStage(JournalLine line) => IsOpenMigration(line);

    private static bool IsOpenMigration(JournalLine line)
    {
        if (line.Stage is MoveStages.Completed or MoveStages.Acknowledged or MoveStages.ResidualCleaned)
            return false;
        var staging = Exists(line.Staging);
        var target = Exists(line.Target);
        if (line.Stage == MoveStages.Failed)
            return staging;
        if (line.Stage == MoveStages.Cancelled)
            return staging;
        if (line.Stage is MoveStages.Partial or MoveStages.Committed or MoveStages.SourceDeleting or MoveStages.Verified)
            return true;
        if (line.Stage is MoveStages.Copying or MoveStages.Planned)
            return staging || target;
        return staging || target;
    }

    private static bool Exists(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path));
    }

    public BatchSession Begin(string mode, string sourceRoot, string archiveRoot)
    {
        Directory.CreateDirectory(Path.Combine(_logsDirectory, "batches"));
        var id = "b_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..8];
        var record = new CleanBatchRecord
        {
            SchemaVersion = 2,
            BatchId = id,
            Mode = mode,
            StartedAt = DateTime.Now,
            SourceRoot = sourceRoot,
            ArchiveRoot = archiveRoot,
            State = "Running"
        };
        var batchPath = Path.Combine(_logsDirectory, "batches", id + ".json");
        var journalPath = Path.Combine(_logsDirectory, "batches", id + ".journal.jsonl");
        AtomicFile.WriteAllText(batchPath, JsonHelper.Serialize(record));
        InvalidateIndex();
        return new BatchSession(record, batchPath, journalPath);
    }

    public string WriteSummary(BatchSession session)
    {
        Directory.CreateDirectory(_logsDirectory);
        var items = session.Record.Items.Select(item => new CleanLogItem
        {
            SchemaVersion = 2,
            BatchId = session.Record.BatchId,
            Mode = session.Record.Mode,
            Name = item.Name,
            ItemType = item.Kind,
            CategoryName = item.CategoryName,
            SourcePath = item.SourcePath,
            TargetPath = item.PlannedTargetPath,
            ActualTargetPath = item.ActualTargetPath,
            Status = item.Status,
            Stage = item.Stage,
            MoveMethod = item.MoveMethod,
            ErrorMessage = item.Error,
            Remark = item.Remark,
            ContentHash = item.ContentHash,
            FileCount = item.FileCount,
            TotalBytes = item.TotalBytes,
            SourceDeleted = item.SourceDeleted,
            CleanTime = item.CompletedAt ?? DateTime.Now
        }).ToList();

        var path = NextSummaryPath();
        AtomicFile.WriteAllText(path, JsonHelper.Serialize(items));
        return path;
    }

    public IReadOnlyList<HistoryEntry> List()
    {
        var result = new List<HistoryEntry>();
        var batchDir = Path.Combine(_logsDirectory, "batches");
        if (Directory.Exists(batchDir))
        {
            foreach (var file in Directory.GetFiles(batchDir, "b_*.json"))
            {
                try
                {
                    var record = JsonHelper.Deserialize<CleanBatchRecord>(File.ReadAllText(file));
                    if (record == null || record.SchemaVersion < 2)
                    {
                        result.Add(Unreadable(file, "批次文件缺少可靠恢复信息"));
                        continue;
                    }

                    result.Add(new HistoryEntry
                    {
                        Id = record.BatchId,
                        FilePath = file,
                        Time = record.StartedAt,
                        Mode = record.Mode,
                        CanUndo = CanUndo(record, out var reason),
                        UndoBlockReason = reason,
                        SuccessCount = record.Items.Count(x => x.Status == ItemStatusText.ToText(ItemStatus.Success)),
                        FailedCount = record.Items.Count(x => x.Status == ItemStatusText.ToText(ItemStatus.Failed)),
                        PartialCount = record.Items.Count(x => x.Status == ItemStatusText.ToText(ItemStatus.PartialComplete)),
                        CancelledCount = record.Items.Count(x => x.Status == ItemStatusText.ToText(ItemStatus.Cancelled)),
                        Summary = record.State,
                        State = record.State
                    });
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    result.Add(Unreadable(file, "无法读取批次：" + ex.Message));
                }
            }
        }

        if (Directory.Exists(_logsDirectory))
        {
            foreach (var file in Directory.GetFiles(_logsDirectory, "clean_*.json"))
            {
                try
                {
                    var text = File.ReadAllText(file);
                    if (!text.TrimStart().StartsWith('['))
                        continue;
                    var items = JsonHelper.Deserialize<List<CleanLogItem>>(text) ?? new List<CleanLogItem>();
                    if (items.Count > 0 && items[0].SchemaVersion >= 2 && !string.IsNullOrWhiteSpace(items[0].BatchId))
                        continue;

                    result.Add(new HistoryEntry
                    {
                        Id = Path.GetFileNameWithoutExtension(file),
                        FilePath = file,
                        Time = items.FirstOrDefault()?.CleanTime ?? File.GetLastWriteTime(file),
                        Mode = "历史",
                        CanUndo = false,
                        UndoBlockReason = "旧版本日志缺少校验、阶段和实际目标信息，不能自动撤销",
                        SuccessCount = items.Count(x => x.Status == "成功"),
                        FailedCount = items.Count(x => x.Status == "失败"),
                        PartialCount = items.Count(x => x.Status is "部分完成" or "PartialComplete"),
                        CancelledCount = items.Count(x => x.Status is "已取消" or "Cancelled"),
                        Summary = "旧版日志",
                        IsLegacy = true,
                        State = "Legacy"
                    });
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    result.Add(Unreadable(file, "无法读取历史日志：" + ex.Message));
                }
            }
        }

        return result.OrderByDescending(x => x.Time).ToList();
    }

    public CleanBatchRecord? LoadBatch(string path)
    {
        var record = JsonHelper.Deserialize<CleanBatchRecord>(File.ReadAllText(path));
        if (record == null)
            return null;
        OverlayJournal(record, Path.ChangeExtension(path, ".journal.jsonl"));
        return record;
    }

    public string ReadDetail(HistoryEntry entry)
    {
        return File.ReadAllText(entry.FilePath);
    }

    public UndoResult Undo(string batchFilePath, Func<CleanBatchItemRecord, bool>? confirmModified, CancellationToken cancellationToken)
    {
        CleanBatchRecord? record;
        try
        {
            record = LoadBatch(batchFilePath);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return new UndoResult { Message = "无法读取批次：" + ex.Message };
        }

        if (record == null || record.SchemaVersion < 2)
            return new UndoResult { Message = "旧版本日志缺少可靠恢复信息，不能自动撤销" };

        var isolation = AppRuntime.DescribeIsolation(record.SourceRoot, record.ArchiveRoot);
        if (isolation != null)
            return new UndoResult { Message = isolation };

        var outcomes = new List<UndoItemOutcome>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in record.Items.Where(UndoCandidate))
        {
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(UndoOne(record, item, reserved, confirmModified, cancellationToken));
        }

        record.State = outcomes.All(x => x.Status == ItemStatus.Success) && outcomes.Count > 0
            ? "Undone"
            : outcomes.Any(x => x.Status == ItemStatus.Success) ? "PartiallyUndone" : record.State;
        AtomicFile.WriteAllText(batchFilePath, JsonHelper.Serialize(record));
        InvalidateIndex();

        var restored = outcomes.Count(x => x.Status == ItemStatus.Success);
        var failed = outcomes.Count(x => x.Status is ItemStatus.Failed or ItemStatus.Skipped or ItemStatus.PartialComplete);
        return new UndoResult
        {
            Started = true,
            BatchId = record.BatchId,
            Items = outcomes,
            Message = outcomes.Count == 0
                ? "没有可撤销的已完成项目"
                : "撤销完成：恢复 " + restored + "，未恢复 " + failed
        };
    }

    public IReadOnlyList<RecoveryFinding> InspectRecovery()
    {
        var findings = new List<RecoveryFinding>();
        var batchDir = Path.Combine(_logsDirectory, "batches");
        if (!Directory.Exists(batchDir))
            return findings;

        foreach (var journal in Directory.GetFiles(batchDir, "*.journal.jsonl"))
        {
            Dictionary<string, JournalLine> last;
            try
            {
                last = ReadLastLines(journal);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                findings.Add(new RecoveryFinding
                {
                    JournalPath = journal,
                    Message = "无法读取恢复日志：" + ex.Message
                });
                continue;
            }

            foreach (var line in last.Values)
            {
                var sourceExists = !string.IsNullOrWhiteSpace(line.Source) && (File.Exists(line.Source) || Directory.Exists(line.Source));
                var stagingExists = !string.IsNullOrWhiteSpace(line.Staging) && (File.Exists(line.Staging) || Directory.Exists(line.Staging));
                var targetExists = !string.IsNullOrWhiteSpace(line.Target) && (File.Exists(line.Target) || Directory.Exists(line.Target));
                var unfinished = line.Stage is MoveStages.Verified or MoveStages.Copying or MoveStages.Planned or MoveStages.SourceDeleting or MoveStages.Partial or MoveStages.Committed;
                if (line.Stage == MoveStages.Completed)
                    continue;
                if (!unfinished && !stagingExists)
                    continue;

                var samePath = false;
                if (stagingExists && !string.IsNullOrWhiteSpace(line.Target))
                {
                    try
                    {
                        samePath = string.Equals(PathValidationService.Normalize(line.Staging), PathValidationService.Normalize(line.Target), StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
                    {
                        samePath = true;
                    }
                }

                var hasHash = !string.IsNullOrWhiteSpace(line.ContentHash);
                var sourceHashMatches = hasHash && sourceExists && ContentHashMatches(line.Source, line.ContentHash);
                var stagingHashMatches = hasHash && stagingExists && !samePath && ContentHashMatches(line.Staging, line.ContentHash);
                var canDelete = false;

                findings.Add(new RecoveryFinding
                {
                    BatchId = Path.GetFileNameWithoutExtension(journal).Replace(".journal", string.Empty),
                    JournalPath = journal,
                    ItemId = line.ItemId,
                    Source = line.Source,
                    Target = line.Target,
                    Staging = line.Staging,
                    Stage = line.Stage,
                    ContentHash = line.ContentHash,
                    SourceExists = sourceExists,
                    CanDeleteStaging = canDelete,
                    Message = DescribeFinding(line.Stage, line.Staging, sourceExists, stagingExists, targetExists, sourceHashMatches, stagingHashMatches)
                });
            }
        }

        return findings;
    }

    public int CleanupUncommittedStaging(IEnumerable<RecoveryFinding> findings)
    {
        _ = findings;
        return 0;
    }

    private UndoItemOutcome UndoOne(
        CleanBatchRecord record,
        CleanBatchItemRecord item,
        ISet<string> reserved,
        Func<CleanBatchItemRecord, bool>? confirmModified,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.ContentHash) || string.IsNullOrWhiteSpace(item.ActualTargetPath))
        {
            return Outcome(item, ItemStatus.Skipped, "缺少校验或实际目标路径，不能自动撤销");
        }

        var targetExists = File.Exists(item.ActualTargetPath) || Directory.Exists(item.ActualTargetPath);
        if (!targetExists)
            return Outcome(item, ItemStatus.Failed, "归档位置已不存在，不能撤销");

        if (File.Exists(item.SourcePath) || Directory.Exists(item.SourcePath))
            return Outcome(item, ItemStatus.Failed, "原位置已存在同名项目，未覆盖");

        var isDirectory = item.Kind == ItemStatusText.KindText(ItemKind.Directory);
        string hash;
        try
        {
            hash = _move.ComputeContentHash(item.ActualTargetPath, isDirectory, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Outcome(item, ItemStatus.Failed, "无法校验归档内容：" + ex.Message);
        }

        if (!string.Equals(hash, item.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            var accepted = confirmModified != null && confirmModified(item);
            if (!accepted)
                return Outcome(item, ItemStatus.Skipped, "归档后内容已被修改，未撤销");
        }

        var parent = Path.GetDirectoryName(item.SourcePath);
        if (string.IsNullOrWhiteSpace(parent))
            return Outcome(item, ItemStatus.Failed, "无法解析原位置");

        var result = _move.Move(
            item.ActualTargetPath,
            item.SourcePath,
            isDirectory,
            parent,
            record.BatchId + "_undo",
            reserved,
            progress: null,
            cancellationToken,
            journal: (stage, source, target, staging, contentHash, detail) =>
            {
                var sessionPath = Path.Combine(_logsDirectory, "batches", record.BatchId + ".journal.jsonl");
                var session = new BatchSession(record, Path.Combine(_logsDirectory, "batches", record.BatchId + ".json"), sessionPath);
                session.Journal(item.ItemId, "Undo" + stage, source, target, staging, contentHash, detail);
            },
            itemName: item.Name);

        if (result.Status == ItemStatus.Success && string.Equals(result.ActualTargetPath, item.SourcePath, StringComparison.OrdinalIgnoreCase))
        {
            item.UndoCompleted = true;
            item.Remark = "已撤销";
            return Outcome(item, ItemStatus.Success, "已恢复到原位置");
        }

        if (result.Status == ItemStatus.Success)
        {
            item.UndoCompleted = true;
            item.UndoError = "实际恢复路径与原路径不同：" + result.ActualTargetPath;
            return Outcome(item, ItemStatus.PartialComplete, item.UndoError);
        }

        item.UndoError = result.Error;
        return Outcome(item, result.Status == ItemStatus.PartialComplete ? ItemStatus.PartialComplete : ItemStatus.Failed,
            string.IsNullOrWhiteSpace(result.Remark) ? result.Error : result.Remark);
    }

    private static void OverlayJournal(CleanBatchRecord record, string journalPath)
    {
        if (!File.Exists(journalPath))
            return;
        var last = ReadLastLines(journalPath);
        foreach (var item in record.Items)
        {
            if (!last.TryGetValue(item.ItemId, out var line))
                continue;
            if (line.Stage == MoveStages.ResidualCleaned)
            {
                item.ResidualCleaned = true;
                item.SourceDeleted = true;
                if (!string.IsNullOrWhiteSpace(line.Detail))
                    item.ResidualDetail = line.Detail;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(line.Stage))
                item.Stage = line.Stage;
            if (!string.IsNullOrWhiteSpace(line.Target))
                item.ActualTargetPath = line.Target;
            if (!string.IsNullOrWhiteSpace(line.ContentHash))
                item.ContentHash = line.ContentHash;
            if (!string.IsNullOrWhiteSpace(line.Staging))
                item.StagingPath = line.Staging;
        }
    }

    private static Dictionary<string, JournalLine> ReadLastLines(string journalPath)
    {
        return MigrationIndex.ReadLastLines(journalPath);
    }

    private static bool UndoCandidate(CleanBatchItemRecord item)
    {
        if (!item.SourceDeleted || item.UndoCompleted)
            return false;
        if (item.Status == ItemStatusText.ToText(ItemStatus.Success))
            return true;
        return item.ResidualCleaned && item.ResidualUndoReady && item.Status == ItemStatusText.ToText(ItemStatus.PartialComplete);
    }

    private static bool CanUndo(CleanBatchRecord record, out string reason)
    {
        if (record.SchemaVersion < 2)
        {
            reason = "旧版本日志不能自动撤销";
            return false;
        }

        var candidates = record.Items.Where(UndoCandidate).ToList();
        if (candidates.Count == 0)
        {
            reason = "没有可撤销的成功项目";
            return false;
        }

        if (!candidates.Any(x => !string.IsNullOrWhiteSpace(x.ContentHash) && !string.IsNullOrWhiteSpace(x.ActualTargetPath)))
        {
            reason = "成功项目缺少校验或实际目标路径，不能自动撤销";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private string NextSummaryPath()
    {
        var baseName = "clean_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var path = Path.Combine(_logsDirectory, baseName + ".json");
        if (!File.Exists(path))
            return path;
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(_logsDirectory, baseName + "_" + i + ".json");
            if (!File.Exists(candidate))
                return candidate;
        }

        throw new IOException("无法分配日志文件名");
    }

    private static HistoryEntry Unreadable(string file, string reason) => new()
    {
        Id = Path.GetFileNameWithoutExtension(file),
        FilePath = file,
        Time = File.Exists(file) ? File.GetLastWriteTime(file) : DateTime.Now,
        CanUndo = false,
        UndoBlockReason = reason,
        Summary = reason,
        IsLegacy = true,
        CountsKnown = false
    };

    private bool ContentHashMatches(string path, string expectedHash)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                return false;
            var isDirectory = Directory.Exists(path);
            var actual = _move.ComputeContentHash(path, isDirectory);
            return string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string DescribeFinding(string stage, string staging, bool sourceExists, bool stagingExists, bool targetExists, bool sourceHashMatches, bool stagingHashMatches)
    {
        if (stage == MoveStages.Committed || stage == MoveStages.Partial)
            return sourceExists
                ? "目标已提交，但源文件仍在。状态：已复制，源未完全清理"
                : "日志显示已提交。请人工确认源和目标，程序不会自动删除";
        if (stage == MoveStages.SourceDeleting)
            return sourceExists
                ? "源文件只清理了一部分。已停止自动删除，请人工确认"
                : "源文件已删除，但完成状态尚未写入。已保留目标，请人工确认";
        if (stage == MoveStages.Verified && !sourceExists && targetExists)
            return "源已不在且目标存在，日志未记完成，已保留目标，请人工确认";
        if (stage == MoveStages.Verified && sourceExists && targetExists)
            return "源和目标同时存在，状态不确定，已保留双方";
        if (stagingExists && sourceExists && !targetExists && sourceHashMatches && stagingHashMatches && !string.IsNullOrWhiteSpace(staging) && Directory.Exists(staging) && !File.Exists(staging))
            return "临时目录无法证明只包含本次迁移的文件，已保留，请在历史记录中人工处理";
        if (stagingExists && sourceExists && !targetExists && sourceHashMatches && stagingHashMatches)
            return "临时副本正文与记录一致，但无法在删除期间证明另一份副本和全部元数据仍然完整，已保留。请打开位置后人工处理。位置：" + staging;
        if (stagingExists && sourceExists && !sourceHashMatches)
            return "源内容与记录不一致，临时副本可能仍有唯一数据，已保留，请人工确认";
        if (stagingExists && sourceExists && !stagingHashMatches)
            return "临时副本与记录的校验不一致，已保留源文件和临时副本";
        if (stagingExists && !sourceExists)
            return "临时目录存在但源文件不在，已禁止自动删除";
        if (targetExists && sourceExists)
            return "源和目标同时存在，需要人工确认";
        return "发现未完成阶段：" + stage + "。状态不确定，已保留现有数据";
    }

    private static UndoItemOutcome Outcome(CleanBatchItemRecord item, ItemStatus status, string message) => new()
    {
        Name = item.Name,
        SourcePath = item.SourcePath,
        TargetPath = item.ActualTargetPath,
        Status = status,
        Message = message
    };
}
