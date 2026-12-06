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
            Append(_journalPath, line);
    }

    public static void Append(string journalPath, JournalLine line)
    {
        var directory = Path.GetDirectoryName(journalPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        using var stream = new FileStream(journalPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
        writer.WriteLine(System.Text.Json.JsonSerializer.Serialize(line, JsonHelper.CompactOptions));
        writer.Flush();
        stream.Flush(true);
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

    public string? ActiveBatchId { get; private set; }

    public Action<string>? UndoJournalFault { get; set; }

    public Action<int>? AfterUndoItemSaved { get; set; }

    public Action? BeforeUndoWork { get; set; }

    internal const string DismissedDetail = "dismissed";

    internal const string UnreadableItemId = "#unreadable";

    private static string UnreadableKey(string path)
        => "unreadable:" + Path.GetFileName(path) + "|" + UnreadableItemId;

    private static RecoveryFinding UnreadableRecovery(string path, string error) => new()
    {
        BatchId = "unreadable:" + Path.GetFileName(path),
        ItemId = UnreadableItemId,
        JournalPath = path,
        Source = Path.GetDirectoryName(path) ?? string.Empty,
        Title = L.Get("Attention.UnreadableName"),
        Message = L.Format("Attention.Unreadable", error)
    };

    private static ResidualDirectoryFinding UnreadableResidual(string path, string error) => new()
    {
        BatchFile = path,
        BatchId = "unreadable:" + Path.GetFileName(path),
        ItemId = UnreadableItemId,
        Name = L.Get("Attention.UnreadableName"),
        Source = Path.GetDirectoryName(path) ?? string.Empty,
        CanClean = false,
        Reason = L.Format("Attention.Unreadable", error)
    };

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
            throw new IOException(L.Format("Phrase.CouldNotReadHistorySoAn2", hit.Detail));
        return hit.IsOpen;
    }

    public string OpenMigrationTarget(string source)
    {
        var hit = LookupOpenMigration(source);
        if (hit.Unreadable)
            throw new IOException(L.Format("Phrase.CouldNotReadHistorySoAn", hit.Detail));
        return hit.Target;
    }

    public int AcknowledgeBatch(string batchFile) => Acknowledge(batchFile, null);

    public int AcknowledgeItem(string batchFile, string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
            return 0;
        var count = Acknowledge(batchFile, itemId);
        if (count > 0)
            return count;
        return AppendAcknowledged(batchFile, itemId);
    }

    public int DismissItem(string batchFile, string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
            return 0;
        CleanBatchRecord? record;
        try
        {
            record = LoadBatch(batchFile);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new IOException(ex.Message, ex);
        }

        if (record == null || string.IsNullOrWhiteSpace(record.BatchId))
            return 0;
        var undo = itemId.EndsWith("#undo", StringComparison.Ordinal);
        var item = undo
            ? null
            : record.Items.FirstOrDefault(x => string.Equals(x.ItemId, itemId, StringComparison.Ordinal));
        if (!undo && item == null)
            return 0;
        var journal = Path.Combine(_logsDirectory, "batches", record.BatchId + ".journal.jsonl");
        JournalLine? existing = null;
        if (File.Exists(journal))
        {
            var last = ReadLastLines(journal);
            if (last.TryGetValue(itemId, out var line))
            {
                if (IsDismissed(line))
                    return -1;
                existing = line;
            }
        }

        if (undo && existing == null)
            return 0;

        BatchSession.Append(journal, new JournalLine
        {
            Time = DateTime.Now,
            ItemId = itemId,
            Stage = MoveStages.Acknowledged,
            Source = undo ? existing!.Source : item!.SourcePath,
            Target = undo ? existing!.Target : item!.ActualTargetPath,
            Staging = undo ? existing!.Staging : item!.StagingPath,
            ContentHash = undo ? existing!.ContentHash : item!.ContentHash,
            Detail = DismissedDetail
        });
        InvalidateIndex();
        return 1;
    }

    private int AppendAcknowledged(string batchFile, string itemId)
    {
        CleanBatchRecord? record;
        try
        {
            record = LoadBatch(batchFile);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new IOException(ex.Message, ex);
        }

        if (record == null || string.IsNullOrWhiteSpace(record.BatchId))
            return 0;
        var item = record.Items.FirstOrDefault(x => string.Equals(x.ItemId, itemId, StringComparison.Ordinal));
        if (item == null || string.Equals(item.Stage, MoveStages.Acknowledged, StringComparison.Ordinal))
            return 0;
        var journal = Path.Combine(_logsDirectory, "batches", record.BatchId + ".journal.jsonl");
        BatchSession.Append(journal, new JournalLine
        {
            Time = DateTime.Now,
            ItemId = itemId,
            Stage = MoveStages.Acknowledged,
            Source = item.SourcePath,
            Target = item.ActualTargetPath,
            Staging = item.StagingPath,
            ContentHash = item.ContentHash,
            Detail = "acknowledged"
        });
        InvalidateIndex();
        return 1;
    }

    private int Acknowledge(string batchFile, string? itemId)
    {
        CleanBatchRecord? record;
        try
        {
            record = LoadBatch(batchFile);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new IOException(ex.Message, ex);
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
            if (itemId != null && !string.Equals(line.ItemId, itemId, StringComparison.Ordinal))
                continue;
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
                Detail = "acknowledged"
            };
            BatchSession.Append(journal, ack);
            count++;
        }

        InvalidateIndex();
        return count;
    }

    public int CountNeedsAttention(IEnumerable<string>? whitelist, CancellationToken cancellationToken = default)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectRecoveryKeys(seen, includeDismissed: false, cancellationToken);
        CollectResidualKeys(seen, whitelist, includeDismissed: false, cancellationToken);
        return seen.Count;
    }

    public int CountUndoCandidates(string batchFile)
    {
        var record = LoadBatch(batchFile);
        if (record == null)
            return 0;
        return record.Items.Count(UndoCandidate);
    }

    public IReadOnlyList<ResidualDirectoryFinding> InspectResidualDirectories(IEnumerable<string>? whitelist = null, CancellationToken cancellationToken = default, bool includeDismissed = false)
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
                findings.Add(UnreadableResidual(file, ex.Message));
                continue;
            }

            if (record == null)
                continue;
            var journal = Path.Combine(batchDir, record.BatchId + ".journal.jsonl");
            Dictionary<string, JournalLine> last = new(StringComparer.Ordinal);
            if (File.Exists(journal))
            {
                try
                {
                    last = ReadLastLines(journal);
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    _ = ex.Message;
                }
            }

            foreach (var item in record.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                last.TryGetValue(item.ItemId, out var line);
                var dismissed = IsDismissed(line);
                if (!IncludeResidual(item, dismissed, includeDismissed))
                    continue;
                var finding = DescribeResidual(file, record, item, names, cancellationToken);
                findings.Add(new ResidualDirectoryFinding
                {
                    BatchFile = finding.BatchFile,
                    BatchId = finding.BatchId,
                    ItemId = finding.ItemId,
                    Name = finding.Name,
                    Source = finding.Source,
                    Target = finding.Target,
                    OriginalFailure = finding.OriginalFailure,
                    FailureCode = finding.FailureCode,
                    CanClean = finding.CanClean,
                    Reason = finding.Reason,
                    Dismissed = dismissed
                });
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
            Message = L.Get("Phrase.LeftoverFoldersAreInspectedOnlyThe")
        };
    }

    private static HashSet<string> WhiteNames(IEnumerable<string>? whitelist)
        => new(whitelist ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

    private static bool IsDirectoryItem(CleanBatchItemRecord item)
        => HistoryCodes.Kind(item) == ItemKind.Directory;

    private ResidualDirectoryFinding DescribeResidual(string file, CleanBatchRecord record, CleanBatchItemRecord item, ISet<string> whitelist, CancellationToken cancellationToken)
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
        var can = ResidualEligible(item, whitelist, cancellationToken, out reason);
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

    private bool ResidualEligible(CleanBatchItemRecord item, ISet<string> whitelist, CancellationToken cancellationToken, out string reason)
    {
        reason = string.Empty;
        if (item.ResidualCleaned)
        {
            reason = L.Get("Phrase.TheLeftoverFolderHasAlreadyBeen");
            return false;
        }

        if (!IsDirectoryItem(item) || HistoryCodes.Status(item) != ItemStatus.PartialComplete)
        {
            reason = L.Get("Phrase.ThisIsNotAPartiallyComplete");
            return false;
        }

        if (string.IsNullOrWhiteSpace(item.SourcePath) || string.IsNullOrWhiteSpace(item.ActualTargetPath) || string.IsNullOrWhiteSpace(item.ContentHash))
        {
            reason = L.Get("Phrase.TheOldLogLacksAReliable2");
            return false;
        }

        if (item.SourceVolumeSerial == 0 || item.SourceFileIndex == 0)
        {
            reason = L.Get("Phrase.TheOldLogLacksAReliable");
            return false;
        }

        if (!Directory.Exists(item.SourcePath))
        {
            reason = L.Get("Phrase.TheOriginalFolderNoLongerExists");
            return false;
        }

        if (NativeFileSystem.IsReparsePoint(item.SourcePath))
        {
            reason = L.Get("Phrase.TheOriginalFolderIsAReparse");
            return false;
        }

        var identity = NativeFileSystem.TryGetIdentity(item.SourcePath);
        if (identity == null || identity.Value.VolumeSerial != item.SourceVolumeSerial || identity.Value.FileIndex != item.SourceFileIndex)
        {
            reason = L.Get("Phrase.TheSameNamedFolderIsNot");
            return false;
        }

        if (BlockedLocation(item.SourcePath, whitelist, out reason))
            return false;
        try
        {
            if (Directory.EnumerateFileSystemEntries(item.SourcePath).Any())
            {
                reason = L.Get("Phrase.TheOriginalFolderIsNotEmpty");
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason =L.Format("Phrase.CouldNotConfirmTheOriginalFolder", ex.Message);
            return false;
        }

        var streams = NativeFileSystem.QueryStreams(item.SourcePath);
        if (!streams.Readable)
        {
            reason =L.Format("Phrase.CouldNotReadTheFolderS", streams.Reason);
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

            reason = L.Get("Phrase.TheOriginalFolderHasAnUnknown");
            return false;
        }

        if (string.IsNullOrWhiteSpace(item.ZoneToken))
        {
            if (zone)
            {
                reason = L.Get("Phrase.HistoryHasNoDownloadMarkSo");
                return false;
            }
        }
        else if (!string.Equals(NativeFileSystem.ZoneToken(item.SourcePath), item.ZoneToken, StringComparison.Ordinal))
        {
            reason = L.Get("Phrase.TheFolderDownloadMarkDoesNot");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(item.AclDigest))
        {
            var acl = NativeFileSystem.GetDaclDigest(item.SourcePath);
            if (!string.Equals(acl, item.AclDigest, StringComparison.Ordinal))
            {
                reason = L.Get("Phrase.TheFolderPermissionsDoNotMatch");
                return false;
            }
        }

        if (!Directory.Exists(item.ActualTargetPath))
        {
            reason = L.Get("Phrase.TheArchiveFolderDoesNotExist2");
            return false;
        }

        if (NativeFileSystem.IsReparsePoint(item.ActualTargetPath))
        {
            reason = L.Get("Phrase.TheArchiveFolderIsAReparse");
            return false;
        }

        string hash;
        try
        {
            hash = _move.ComputeContentHash(item.ActualTargetPath, true, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            reason =L.Format("Phrase.CouldNotRecheckTheArchiveContent", ex.Message);
            return false;
        }

        if (!string.Equals(hash, item.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            reason = L.Get("Phrase.TheArchiveContentDoesNotMatch");
            return false;
        }

        reason = L.Get("Phrase.TheArchiveContentMatchesTheHistory");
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
            reason = L.Get("Phrase.ThePathIsNotValid");
            return true;
        }

        var name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (whitelist.Contains(name) || FileProtectionService.ProjectDirectoryNames.Contains(name))
        {
            reason = L.Get("Phrase.TheFolderIsOnTheWhitelist");
            return true;
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programs86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (IsUnder(full, windows) || IsUnder(full, programs) || IsUnder(full, programs86) || IsUnder(full, AppContext.BaseDirectory))
        {
            reason = L.Get("Phrase.TheFolderIsUnderASystem");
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
        var stage = EffectiveStage(line);
        if (stage is MoveStages.Completed or MoveStages.Acknowledged or MoveStages.ResidualCleaned)
            return false;
        var staging = Exists(line.Staging);
        var target = Exists(line.Target);
        if (stage == MoveStages.Failed)
            return staging;
        if (stage == MoveStages.Cancelled)
            return staging;
        if (stage is MoveStages.Partial or MoveStages.Committed or MoveStages.SourceDeleting or MoveStages.Verified)
            return true;
        if (stage is MoveStages.Copying or MoveStages.Planned)
            return staging || target;
        return staging || target;
    }

    private static string EffectiveStage(JournalLine line)
    {
        if (!string.IsNullOrEmpty(line.Stage)
            && line.Stage.StartsWith("Undo", StringComparison.Ordinal)
            && line.Stage.Length > 4
            && !line.ItemId.EndsWith("#undo", StringComparison.Ordinal))
            return line.Stage[4..];
        return line.Stage ?? string.Empty;
    }

    private static bool IsUndoLine(JournalLine line)
        => line.ItemId.EndsWith("#undo", StringComparison.Ordinal)
           || (!string.IsNullOrEmpty(line.Stage) && line.Stage.StartsWith("Undo", StringComparison.Ordinal));

    private static bool Exists(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path));
    }

    public BatchSession Begin(string mode, string sourceRoot, string archiveRoot)
    {
        Directory.CreateDirectory(Path.Combine(_logsDirectory, "batches"));
        var id = "b_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N")[..8];
        var record = new CleanBatchRecord
        {
            SchemaVersion = 3,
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
        ActiveBatchId = id;
        InvalidateIndex();
        return new BatchSession(record, batchPath, journalPath);
    }

    public void NoteBatchFinished(string? batchId)
    {
        if (string.Equals(ActiveBatchId, batchId, StringComparison.Ordinal))
            ActiveBatchId = null;
    }

    public IReadOnlyList<JournalLine> ListOpenStages()
    {
        var index = EnsureIndex();
        if (index.Unreadable)
            return Array.Empty<JournalLine>();
        return index.SnapshotOpen();
    }

    public string WriteSummary(BatchSession session)
    {
        Directory.CreateDirectory(_logsDirectory);
        var items = session.Record.Items.Select(item => new CleanLogItem
        {
            SchemaVersion = 3,
            BatchId = session.Record.BatchId,
            Mode = session.Record.Mode,
            Name = item.Name,
            ItemType = item.Kind,
            KindCode = item.KindCode,
            CategoryName = item.CategoryName,
            CategoryKey = item.CategoryKey,
            ArchiveSegment = item.ArchiveSegment,
            SourcePath = item.SourcePath,
            TargetPath = item.PlannedTargetPath,
            ActualTargetPath = item.ActualTargetPath,
            Status = item.Status,
            StatusCode = item.StatusCode,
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
                    var record = JsonHelper.Deserialize<CleanBatchRecord>(AtomicFile.ReadAllText(file));
                    if (record == null || record.SchemaVersion < 2)
                    {
                        result.Add(Unreadable(file, L.Get("Phrase.ThisOrganizeRunLacksReliableRecovery")));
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
                        SuccessCount = record.Items.Count(x => HistoryCodes.Status(x) == ItemStatus.Success),
                        FailedCount = record.Items.Count(x => HistoryCodes.Status(x) == ItemStatus.Failed),
                        PartialCount = record.Items.Count(x => HistoryCodes.Status(x) == ItemStatus.PartialComplete),
                        CancelledCount = record.Items.Count(x => HistoryCodes.Status(x) == ItemStatus.Cancelled),
                        Summary = record.State,
                        State = record.State
                    });
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    result.Add(Unreadable(file,L.Format("Phrase.CouldNotReadThisOrganizeRun2", ex.Message)));
                }
            }
        }

        if (Directory.Exists(_logsDirectory))
        {
            foreach (var file in Directory.GetFiles(_logsDirectory, "clean_*.json"))
            {
                try
                {
                    var text = AtomicFile.ReadAllText(file);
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
                        Mode = "Legacy",
                        CanUndo = false,
                        UndoBlockReason = L.Get("History.LegacyUndoBlocked"),
                        SuccessCount = items.Count(x => HistoryCodes.Status(x) == ItemStatus.Success),
                        FailedCount = items.Count(x => HistoryCodes.Status(x) == ItemStatus.Failed),
                        PartialCount = items.Count(x => HistoryCodes.Status(x) == ItemStatus.PartialComplete),
                        CancelledCount = items.Count(x => HistoryCodes.Status(x) == ItemStatus.Cancelled),
                        Summary = L.Get("Phrase.LegacyLog"),
                        IsLegacy = true,
                        State = "Legacy"
                    });
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    result.Add(Unreadable(file,L.Format("Phrase.CouldNotReadTheHistoryLog", ex.Message)));
                }
            }
        }

        return result.OrderByDescending(x => x.Time).ToList();
    }

    public CleanBatchRecord? LoadBatch(string path)
    {
        var record = JsonHelper.Deserialize<CleanBatchRecord>(AtomicFile.ReadAllText(path));
        if (record == null)
            return null;
        OverlayJournal(record, Path.ChangeExtension(path, ".journal.jsonl"));
        return record;
    }

    public string ReadDetail(HistoryEntry entry)
    {
        return AtomicFile.ReadAllText(entry.FilePath);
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
            return new UndoResult { Message =L.Format("Phrase.CouldNotReadThisOrganizeRun", ex.Message)};
        }

        if (record == null || record.SchemaVersion < 2)
            return new UndoResult { Message = L.Get("Phrase.TheOldLogLacksReliableRecovery") };

        var isolation = AppRuntime.DescribeIsolation(record.SourceRoot, record.ArchiveRoot);
        if (isolation != null)
            return new UndoResult { Message = isolation };

        var outcomes = new List<UndoItemOutcome>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        BeforeUndoWork?.Invoke();
        foreach (var item in record.Items.Where(UndoCandidate).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(UndoOne(record, item, reserved, confirmModified, cancellationToken));
            AtomicFile.WriteAllText(batchFilePath, JsonHelper.Serialize(record));
            AfterUndoItemSaved?.Invoke(outcomes.Count);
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
                ? L.Get("Phrase.ThereIsNoCompletedItemThat")
                : L.Format(restored == 1 ? "Undo.FinishedOne" : "Undo.Finished", restored, failed)
        };
    }

    public IReadOnlyList<RecoveryFinding> InspectRecovery(CancellationToken cancellationToken = default, bool includeDismissed = false)
    {
        var findings = new List<RecoveryFinding>();
        var batchDir = Path.Combine(_logsDirectory, "batches");
        if (!Directory.Exists(batchDir))
            return findings;

        foreach (var journal in Directory.GetFiles(batchDir, "*.journal.jsonl"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<string, JournalLine> last;
            try
            {
                last = ReadLastLines(journal);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                findings.Add(UnreadableRecovery(journal, ex.Message));
                continue;
            }

            foreach (var line in last.Values)
            {
                var sourceExists = !string.IsNullOrWhiteSpace(line.Source) && (File.Exists(line.Source) || Directory.Exists(line.Source));
                var stagingExists = !string.IsNullOrWhiteSpace(line.Staging) && (File.Exists(line.Staging) || Directory.Exists(line.Staging));
                var targetExists = !string.IsNullOrWhiteSpace(line.Target) && (File.Exists(line.Target) || Directory.Exists(line.Target));
                if (!IncludeRecovery(line, sourceExists, stagingExists, includeDismissed))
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
                var sourceHashMatches = hasHash && sourceExists && ContentHashMatches(line.Source, line.ContentHash, cancellationToken);
                var stagingHashMatches = hasHash && stagingExists && !samePath && ContentHashMatches(line.Staging, line.ContentHash, cancellationToken);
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
                    Dismissed = IsDismissed(line),
                    SourceExists = sourceExists,
                    CanDeleteStaging = canDelete,
                    Kind = ClassifyRecovery(line.Stage, sourceExists, stagingExists),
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
        if (HistoryCodes.Kind(item) == null)
            return Outcome(item, ItemStatus.Skipped, L.Get("History.UnknownKind"));

        if (string.IsNullOrWhiteSpace(item.ContentHash) || string.IsNullOrWhiteSpace(item.ActualTargetPath))
        {
            return Outcome(item, ItemStatus.Skipped, L.Get("Phrase.MissingAChecksumOrTheActual"));
        }

        var targetExists = File.Exists(item.ActualTargetPath) || Directory.Exists(item.ActualTargetPath);
        if (!targetExists)
            return Outcome(item, ItemStatus.Failed, L.Get("Phrase.TheArchiveLocationNoLongerExists"));

        if (File.Exists(item.SourcePath) || Directory.Exists(item.SourcePath))
            return Outcome(item, ItemStatus.Failed, L.Get("Phrase.AnItemWithTheSameName"));

        var isDirectory = HistoryCodes.Kind(item) == ItemKind.Directory;
        string hash;
        try
        {
            hash = _move.ComputeContentHash(item.ActualTargetPath, isDirectory, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Outcome(item, ItemStatus.Failed,L.Format("Phrase.CouldNotVerifyTheArchiveContent", ex.Message));
        }

        if (!string.Equals(hash, item.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            var accepted = confirmModified != null && confirmModified(item);
            if (!accepted)
                return Outcome(item, ItemStatus.Skipped, L.Get("Phrase.TheContentChangedAfterArchivingSo"));
        }

        var parent = Path.GetDirectoryName(item.SourcePath);
        if (string.IsNullOrWhiteSpace(parent))
            return Outcome(item, ItemStatus.Failed, L.Get("Phrase.CouldNotResolveTheOriginalLocation"));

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
                item.UndoStage = stage;
                item.UndoTarget = target;
                session.Journal(item.ItemId + "#undo", stage, source, target, staging, contentHash, detail);
                UndoJournalFault?.Invoke(stage);
            },
            itemName: item.Name);

        if (result.Status == ItemStatus.Success && string.Equals(result.ActualTargetPath, item.SourcePath, StringComparison.OrdinalIgnoreCase))
        {
            item.UndoCompleted = true;
            item.Remark = L.Get("Phrase.Undone");
            return Outcome(item, ItemStatus.Success, L.Get("Phrase.RestoredToTheOriginalLocation"));
        }

        if (result.Status == ItemStatus.Success)
        {
            item.UndoCompleted = true;
            item.UndoError =L.Format("Phrase.TheRestoredPathDiffersFromThe", result.ActualTargetPath);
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
            if (last.TryGetValue(item.ItemId + "#undo", out var undo))
            {
                item.UndoStage = EffectiveStage(undo);
                item.UndoTarget = undo.Target ?? string.Empty;
            }

            if (!last.TryGetValue(item.ItemId, out var line))
                continue;
            if (IsUndoLine(line))
            {
                if (string.IsNullOrWhiteSpace(item.UndoStage))
                    item.UndoStage = EffectiveStage(line);
                if (string.IsNullOrWhiteSpace(item.UndoTarget))
                    item.UndoTarget = line.Target ?? string.Empty;
                continue;
            }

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
        if (HistoryCodes.Kind(item) == null)
            return false;
        var status = HistoryCodes.Status(item);
        if (status == null)
            return false;
        if (status == ItemStatus.Success)
            return true;
        return item.ResidualCleaned && item.ResidualUndoReady && status == ItemStatus.PartialComplete;
    }

    private static bool CanUndo(CleanBatchRecord record, out string reason)
    {
        if (record.SchemaVersion < 2)
        {
            reason = L.Get("Phrase.TheOldLogCannotBeUndone");
            return false;
        }

        var candidates = record.Items.Where(UndoCandidate).ToList();
        if (candidates.Count == 0)
        {
            reason = L.Get("Phrase.ThereIsNoSuccessfulItemThat");
            return false;
        }

        if (!candidates.Any(x => !string.IsNullOrWhiteSpace(x.ContentHash) && !string.IsNullOrWhiteSpace(x.ActualTargetPath)))
        {
            reason = L.Get("Phrase.ASuccessfulItemIsMissingA");
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private string NextSummaryPath()
    {
        var baseName = "clean_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.Combine(_logsDirectory, baseName + ".json");
        if (!File.Exists(path))
            return path;
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(_logsDirectory, baseName + "_" + i + ".json");
            if (!File.Exists(candidate))
                return candidate;
        }

        throw new IOException(L.Get("Phrase.CouldNotAllocateALogFile"));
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

    private static bool IsDismissed(JournalLine? line)
        => line != null && string.Equals(line.Detail, DismissedDetail, StringComparison.Ordinal);

    private static bool IncludeRecovery(JournalLine line, bool sourceExists, bool stagingExists, bool includeDismissed)
    {
        if (line.Stage == MoveStages.Completed)
            return false;
        if (IsDismissed(line))
            return includeDismissed && (sourceExists || stagingExists);
        if (line.Stage is MoveStages.Partial or MoveStages.Committed)
            return sourceExists || stagingExists;
        var unfinished = line.Stage is MoveStages.Verified or MoveStages.Copying or MoveStages.Planned or MoveStages.SourceDeleting;
        return unfinished || stagingExists;
    }

    private static bool IncludeResidual(CleanBatchItemRecord item, bool dismissed, bool includeDismissed)
    {
        if (dismissed && !includeDismissed)
            return false;
        if (!IsDirectoryItem(item) || HistoryCodes.Status(item) != ItemStatus.PartialComplete || item.ResidualCleaned)
            return false;
        return !string.IsNullOrWhiteSpace(item.SourcePath) && Directory.Exists(item.SourcePath);
    }

    private void CollectRecoveryKeys(HashSet<string> seen, bool includeDismissed, CancellationToken cancellationToken)
    {
        var batchDir = Path.Combine(_logsDirectory, "batches");
        if (!Directory.Exists(batchDir))
            return;
        foreach (var journal in Directory.GetFiles(batchDir, "*.journal.jsonl"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<string, JournalLine> last;
            try
            {
                last = ReadLastLines(journal);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                _ = ex.Message;
                seen.Add(UnreadableKey(journal));
                continue;
            }

            var batchId = Path.GetFileNameWithoutExtension(journal).Replace(".journal", string.Empty, StringComparison.Ordinal);
            foreach (var line in last.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourceExists = !string.IsNullOrWhiteSpace(line.Source) && (File.Exists(line.Source) || Directory.Exists(line.Source));
                var stagingExists = !string.IsNullOrWhiteSpace(line.Staging) && (File.Exists(line.Staging) || Directory.Exists(line.Staging));
                if (!IncludeRecovery(line, sourceExists, stagingExists, includeDismissed))
                    continue;
                seen.Add(batchId + "|" + line.ItemId);
            }
        }
    }

    private void CollectResidualKeys(HashSet<string> seen, IEnumerable<string>? whitelist, bool includeDismissed, CancellationToken cancellationToken)
    {
        _ = whitelist;
        var batchDir = Path.Combine(_logsDirectory, "batches");
        if (!Directory.Exists(batchDir))
            return;
        foreach (var file in Directory.GetFiles(batchDir, "*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.EndsWith(".journal.jsonl", StringComparison.OrdinalIgnoreCase))
                continue;
            CleanBatchRecord? record;
            try
            {
                record = LoadBatch(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                _ = ex.Message;
                seen.Add(UnreadableKey(file));
                continue;
            }

            if (record == null)
                continue;
            Dictionary<string, JournalLine> last = new(StringComparer.Ordinal);
            var journal = Path.Combine(batchDir, record.BatchId + ".journal.jsonl");
            if (File.Exists(journal))
            {
                try
                {
                    last = ReadLastLines(journal);
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    _ = ex.Message;
                }
            }

            foreach (var item in record.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                last.TryGetValue(item.ItemId, out var line);
                if (!IncludeResidual(item, IsDismissed(line), includeDismissed))
                    continue;
                seen.Add(record.BatchId + "|" + item.ItemId);
            }
        }
    }

    private bool ContentHashMatches(string path, string expectedHash, CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                return false;
            var isDirectory = Directory.Exists(path);
            var actual = _move.ComputeContentHash(path, isDirectory, cancellationToken);
            return string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    private static RecoveryKind ClassifyRecovery(string stage, bool sourceExists, bool stagingExists)
    {
        if (stage is MoveStages.Committed or MoveStages.Partial)
            return sourceExists ? RecoveryKind.CommittedSourceRemains : RecoveryKind.CommittedSourceGone;
        if (stage == MoveStages.SourceDeleting)
            return RecoveryKind.SourceDeleting;
        if (stage == MoveStages.Verified)
            return sourceExists ? RecoveryKind.VerifiedBothExist : RecoveryKind.VerifiedSourceGone;
        if (stagingExists)
            return RecoveryKind.StagingRetained;
        if (stage is MoveStages.Copying or MoveStages.Planned)
            return RecoveryKind.Unfinished;
        return RecoveryKind.Unknown;
    }

    private static string DescribeFinding(string stage, string staging, bool sourceExists, bool stagingExists, bool targetExists, bool sourceHashMatches, bool stagingHashMatches)
    {
        if (stage == MoveStages.Committed || stage == MoveStages.Partial)
            return sourceExists
                ? L.Get("Phrase.TheDestinationWasCommittedButThe")
                : L.Get("Phrase.TheLogSaysTheItemWas");
        if (stage == MoveStages.SourceDeleting)
            return sourceExists
                ? L.Get("Phrase.OnlyPartOfTheSourceWas")
                : L.Get("Phrase.TheSourceWasDeletedButThe");
        if (stage == MoveStages.Verified && !sourceExists && targetExists)
            return L.Get("Phrase.TheSourceIsGoneAndThe");
        if (stage == MoveStages.Verified && sourceExists && targetExists)
            return L.Get("Phrase.TheSourceAndDestinationBothExist");
        if (stagingExists && sourceExists && !targetExists && sourceHashMatches && stagingHashMatches && !string.IsNullOrWhiteSpace(staging) && Directory.Exists(staging) && !File.Exists(staging))
            return L.Get("Phrase.TheTemporaryFolderCannotBeShown");
        if (stagingExists && sourceExists && !targetExists && sourceHashMatches && stagingHashMatches)
            return L.Format("Attention.CopyKept", staging);
        if (stagingExists && sourceExists && !sourceHashMatches)
            return L.Get("Phrase.TheSourceDoesNotMatchThe2");
        if (stagingExists && sourceExists && !stagingHashMatches)
            return L.Get("Phrase.TheCopyThatWasLeftDoes");
        if (stagingExists && !sourceExists)
            return L.Get("Phrase.TheTemporaryFolderExistsButThe");
        if (targetExists && sourceExists)
            return L.Get("Phrase.TheSourceAndDestinationBothExist2");
        return L.Get("Attention.NeedsReview");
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
