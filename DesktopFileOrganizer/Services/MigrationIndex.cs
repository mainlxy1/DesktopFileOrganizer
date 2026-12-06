using System.Text;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public readonly struct OpenMigrationHit
{
    public bool Unreadable { get; init; }

    public bool IsOpen { get; init; }

    public string Detail { get; init; }

    public string Target { get; init; }

    public string Staging { get; init; }

    public static OpenMigrationHit None { get; } = new()
    {
        Detail = string.Empty,
        Target = string.Empty,
        Staging = string.Empty
    };

    public static OpenMigrationHit Blocked(string detail) => new()
    {
        Unreadable = true,
        Detail = detail,
        Target = string.Empty,
        Staging = string.Empty
    };
}

/// <summary>
///  journal
///  journal “”
/// </summary>
public sealed class MigrationIndex
{
    private readonly Dictionary<string, JournalLine> _open;
    private readonly string _logsDirectory;
    private readonly string _fingerprint;

    private MigrationIndex(string logsDirectory, Dictionary<string, JournalLine> open, string? unreadable, int reads, string fingerprint)
    {
        _logsDirectory = logsDirectory;
        _open = open;
        _fingerprint = fingerprint;
        UnreadableDetail = unreadable ?? string.Empty;
        Unreadable = unreadable != null;
        JournalReads = reads;
    }

    public bool Unreadable { get; }

    public string UnreadableDetail { get; }

    public int JournalReads { get; }

    public int OpenCount => _open.Count;

    public IReadOnlyList<JournalLine> SnapshotOpen() => _open.Values.ToList();

    public static MigrationIndex Load(string logsDirectory)
    {
        var open = new Dictionary<string, JournalLine>(StringComparer.OrdinalIgnoreCase);
        var dir = Path.Combine(logsDirectory, "batches");
        if (!Directory.Exists(dir))
            return new MigrationIndex(logsDirectory, open, null, 0, string.Empty);

        var journals = Directory.GetFiles(dir, "*.journal.jsonl");
        Array.Sort(journals, StringComparer.OrdinalIgnoreCase);
        var reads = 0;
        foreach (var journal in journals)
        {
            reads++;
            Dictionary<string, JournalLine> lines;
            try
            {
                lines = ReadLastLines(journal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return new MigrationIndex(logsDirectory, new Dictionary<string, JournalLine>(StringComparer.OrdinalIgnoreCase), ex.Message, reads, Fingerprint(dir, null));
            }

            foreach (var line in lines.Values)
            {
                if (!CleanHistoryService.IsOpenMigrationStage(line))
                    continue;
                if (!TryKey(line.Source, out var key))
                    continue;
                if (!open.ContainsKey(key))
                    open[key] = line;
            }
        }

        return new MigrationIndex(logsDirectory, open, null, reads, Fingerprint(dir, null));
    }

    public bool IsStale(string? ignoreBatchId)
    {
        if (Unreadable)
            return true;
        var dir = Path.Combine(_logsDirectory, "batches");
        return !string.Equals(_fingerprint, Fingerprint(dir, ignoreBatchId), StringComparison.Ordinal);
    }

    public OpenMigrationHit Find(string source)
    {
        if (Unreadable)
            return OpenMigrationHit.Blocked(UnreadableDetail);
        if (string.IsNullOrWhiteSpace(source) || (!File.Exists(source) && !Directory.Exists(source)))
            return OpenMigrationHit.None;
        if (!TryKey(source, out var key) || !_open.TryGetValue(key, out var line))
            return OpenMigrationHit.None;
        var target = string.IsNullOrWhiteSpace(line.Target) ? string.Empty : line.Target;
        var staging = !string.IsNullOrWhiteSpace(line.Staging) && (File.Exists(line.Staging) || Directory.Exists(line.Staging))
            ? line.Staging
            : string.Empty;
        return new OpenMigrationHit
        {
            IsOpen = true,
            Detail = line.Detail ?? string.Empty,
            Target = target,
            Staging = staging
        };
    }

    private static bool TryKey(string? source, out string key)
    {
        key = string.Empty;
        if (string.IsNullOrWhiteSpace(source))
            return false;
        try
        {
            key = PathValidationService.Normalize(source);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            key = source;
            return true;
        }
    }

    internal static string? HoldPath { get; set; }

    internal static Action? WhileOpen { get; set; }

    internal static Dictionary<string, JournalLine> ReadLastLines(string journalPath)
    {
        var map = new Dictionary<string, JournalLine>(StringComparer.Ordinal);
        if (!File.Exists(journalPath))
            return map;

        var pending = new StringBuilder();
        var depth = 0;
        var inString = false;
        var escape = false;
        // Share the journal with a writer. File.ReadLines uses FileShare.Read and makes an organize or undo append fail.
        using var stream = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        if (WhileOpen != null && string.Equals(journalPath, HoldPath, StringComparison.OrdinalIgnoreCase))
            WhileOpen();
        while (reader.ReadLine() is { } raw)
        {
            if (pending.Length == 0 && string.IsNullOrWhiteSpace(raw))
                continue;
            if (pending.Length > 0)
                pending.Append('\n');
            pending.Append(raw);
            foreach (var ch in raw)
            {
                if (inString)
                {
                    if (escape)
                        escape = false;
                    else if (ch == '\\')
                        escape = true;
                    else if (ch == '"')
                        inString = false;
                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                    continue;
                }

                if (ch is '{' or '[')
                    depth++;
                else if (ch is '}' or ']')
                    depth--;
            }

            if (depth < 0)
                throw new System.Text.Json.JsonException(L.Get("Phrase.TheHistoryLogHasUnbalancedBrackets"));
            if (depth != 0)
                continue;

            var line = Helpers.JsonHelper.Deserialize<JournalLine>(pending.ToString());
            pending.Clear();
            if (line == null || string.IsNullOrWhiteSpace(line.ItemId))
                continue;
            map[line.ItemId] = line;
        }

        if (pending.Length > 0 || inString)
            throw new System.Text.Json.JsonException(L.Get("Phrase.TheHistoryLogDoesNotEnd"));

        return map;
    }

    private static string Fingerprint(string directory, string? ignoreBatchId)
    {
        if (!Directory.Exists(directory))
            return string.Empty;
        var ignore = string.IsNullOrWhiteSpace(ignoreBatchId) ? null : ignoreBatchId + ".journal.jsonl";
        var parts = new List<string>();
        foreach (var journal in Directory.GetFiles(directory, "*.journal.jsonl").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (ignore != null && journal.EndsWith(ignore, StringComparison.OrdinalIgnoreCase))
                continue;
            var info = new FileInfo(journal);
            parts.Add(info.Name + ":" + info.Length + ":" + info.LastWriteTimeUtc.Ticks);
        }

        return string.Join("|", parts);
    }
}
