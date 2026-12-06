using System.Globalization;
using DesktopFileOrganizer.Forms;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DesktopFileOrganizer.Tests;

public class ResourceCompletenessTests
{
    [Fact]
    public void Both_languages_share_keys_and_placeholders()
    {
        var english = Load("Strings.resx");
        var chinese = Load("Strings.zh-Hans.resx");
        Assert.Equal(english.Keys.OrderBy(x => x), chinese.Keys.OrderBy(x => x));
        foreach (var key in english.Keys)
        {
            var left = PlaceholderIndexes(english[key]);
            var right = PlaceholderIndexes(chinese[key]);
            Assert.Equal(left, right);
        }

        foreach (var status in Enum.GetValues<ItemStatus>())
            Require(english, chinese, "Status." + status, allowEmpty: false);
        foreach (var kind in Enum.GetValues<ItemKind>())
            Require(english, chinese, "Kind." + kind, allowEmpty: false);
        foreach (var key in CategoryKey.All)
        {
            Require(english, chinese, "Category." + key, allowEmpty: false);
            Require(english, chinese, "Segment." + key, allowEmpty: false);
        }
        foreach (var rule in Enum.GetValues<ProtectionRule>())
            Require(english, chinese, "Rule." + rule, allowEmpty: rule == ProtectionRule.None);
        foreach (var stage in Enum.GetValues<MoveStage>())
            Require(english, chinese, "Stage." + stage, allowEmpty: false);
        foreach (var phase in Enum.GetValues<ScanPhase>())
            Require(english, chinese, "Phase." + phase, allowEmpty: false);
        foreach (var field in typeof(CleanupCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var code = (string)field.GetValue(null)!;
            Require(english, chinese, "Cleanup." + code, allowEmpty: false);
        }
        foreach (var state in BatchStates.All)
            Require(english, chinese, "Batch." + state, allowEmpty: false);
    }

    private static void Require(Dictionary<string, string> english, Dictionary<string, string> chinese, string key, bool allowEmpty)
    {
        Assert.True(english.ContainsKey(key), key);
        Assert.True(chinese.ContainsKey(key), key);
        if (!allowEmpty)
        {
            Assert.False(string.IsNullOrEmpty(english[key]), key);
            Assert.False(string.IsNullOrEmpty(chinese[key]), key);
        }
    }

    internal static Dictionary<string, string> Load(string name)
    {
        var path = Path.Combine(RepoRoot(), "DesktopFileOrganizer", "Strings", name);
        var document = XDocument.Load(path);
        return document.Root!.Elements("data").ToDictionary(x => (string)x.Attribute("name")!, x => (string)x.Element("value")!);
    }

    private static string PlaceholderIndexes(string value)
        => string.Join(",", Regex.Matches(value, @"\{(\d+)").Select(x => x.Groups[1].Value));

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DesktopFileOrganizer.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("repository root was not found");
    }
}

public class NoCjkInSourceTests
{
    [Fact]
    public void Product_source_has_no_cjk_outside_legacy_tokens()
    {
        var root = Path.Combine(ResourceCompletenessTests.RepoRoot(), "DesktopFileOrganizer");
        var pattern = new Regex("[\u3400-\u9FFF\uF900-\uFAFF\u3000-\u303F\uFF00-\uFFEF]");
        var hits = new List<string>();
        foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Replace('\\', '/').EndsWith("Models/LegacyHistoryTokens.cs", StringComparison.Ordinal))
                continue;
            var text = File.ReadAllText(file);
            if (pattern.IsMatch(text))
                hits.Add(Path.GetRelativePath(root, file));
        }

        Assert.Empty(hits);
    }

    [Fact]
    public void Resource_names_are_readable_and_sentences_are_not_glued()
    {
        var english = ResourceCompletenessTests.Load("Strings.resx");
        Assert.DoesNotContain(english.Keys, key => Regex.IsMatch(key, "^Z[0-9a-f]{10}$"));
        var glue = new Regex(@"L\.(Get|Format)\s*\([^;\n]*\)\s*\+|\+\s*L\.(Get|Format)\s*\(");
        var root = ResourceCompletenessTests.RepoRoot();
        var hits = new List<string>();
        foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") || relative.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                continue;
            if (glue.IsMatch(File.ReadAllText(file)))
                hits.Add(relative);
        }

        Assert.Empty(hits);
    }

    [Fact]
    public void Resource_names_are_distinct_and_do_not_start_with_a_separator()
    {
        var english = ResourceCompletenessTests.Load("Strings.resx");
        var chinese = ResourceCompletenessTests.Load("Strings.zh-Hans.resx");
        Assert.DoesNotContain(english.Keys, key => key is "Phrase.Phrase" or "Phrase.S" || key.StartsWith("Phrase.Phrase", StringComparison.Ordinal));
        Assert.DoesNotContain(english.Keys, key => key.StartsWith("Phrase.", StringComparison.Ordinal) && char.IsDigit(key[^1]) && !key.Contains("Win32", StringComparison.Ordinal));
        foreach (var pair in english)
        {
            Assert.False(string.IsNullOrEmpty(pair.Value) && string.IsNullOrEmpty(chinese[pair.Key]));
            if (pair.Value.Length == 0)
                continue;
            var first = pair.Value[0];
            Assert.False(char.IsWhiteSpace(first) || first is '|' or ',' or '(', pair.Key + " " + pair.Value);
        }

        var prefixes = new[] { "Status.", "Kind.", "Category.", "Segment.", "Rule.", "Stage.", "Phase.", "Cleanup.", "Batch.", "Mode." };
        foreach (var group in english.GroupBy(pair => pair.Value))
        {
            var sameChinese = group.GroupBy(pair => chinese[pair.Key]);
            foreach (var bucket in sameChinese)
            {
                var free = bucket.Select(pair => pair.Key).Where(key => !prefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal))).ToList();
                var coded = bucket.Select(pair => pair.Key).Where(key => prefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal))).ToList();
                if (coded.Count > 0)
                    Assert.Empty(free);
                else
                    Assert.True(free.Count <= 1, string.Join(", ", free));
            }
        }

        Assert.True(english.ContainsKey("Filter.NoneOfStatusOne"));
        Assert.True(english.ContainsKey("Phrase.TheRemainingItemIsNotExpanded"));
        Assert.True(english.ContainsKey("Phrase.AboutToOrganizeOneItemOneFolder"));
        Assert.True(english.ContainsKey("Phrase.AboutToOrganizeOneItemFolders"));
        Assert.True(english.ContainsKey("Phrase.AboutToOrganizeItemsOneFolder"));
    }

    [Fact]
    public void A_formatted_sentence_is_not_matched_by_its_opening_words_alone()
    {
        var template = L.Get("Scan.PreviewDone");
        var brace = template.IndexOf('{');
        Assert.True(brace > 0);
        Assert.False(LegacyDisplay.Shows(template[..brace] + "not-the-rest", "Scan.PreviewDone"));
        Assert.True(LegacyDisplay.Shows(L.Format("Scan.PreviewDone", 2, 1, 0, 0, 0, "1.0"), "Scan.PreviewDone"));
    }

    [Fact]
    public void The_verification_culture_is_applied_when_it_is_set()
    {
        var name = Environment.GetEnvironmentVariable("DFO_TEST_CULTURE");
        if (string.IsNullOrWhiteSpace(name))
            return;
        Assert.Equal(CultureInfo.GetCultureInfo(name).Name, CultureInfo.CurrentUICulture.Name);
    }

    [Fact]
    public void An_empty_saved_language_follows_the_verification_culture_in_the_test_build()
    {
        var previousUi = CultureInfo.CurrentUICulture;
        var previousDefault = CultureInfo.DefaultThreadCurrentUICulture;
        var previous = Environment.GetEnvironmentVariable("DFO_TEST_CULTURE");
        var directory = Path.Combine(Path.GetTempPath(), "dfo-lang-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "settings.json"), "{}");
            Environment.SetEnvironmentVariable("DFO_TEST_CULTURE", "zh-Hans");
            UiLanguageBoot.Apply(new[] { "--config-dir=" + directory, "--logs-dir=" + directory, "--automation" });
            Assert.Equal("zh-Hans", CultureInfo.CurrentUICulture.Name);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DFO_TEST_CULTURE", previous);
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.DefaultThreadCurrentUICulture = previousDefault;
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }
}

public class SegmentTests
{
    [Fact]
    public void Both_languages_pass_the_segment_validator()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var name in new[] { "en", "zh-Hans" })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var key in CategoryKey.All)
                {
                    var raw = ReadRaw(key);
                    Assert.True(SegmentValidator.IsValid(raw), name + " " + key + " " + raw);
                    Assert.True(seen.Add(raw), name + " duplicate " + raw);
                    Assert.Equal(raw, L.Segment(key));
                }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Chinese_segments_match_1_1_11_tokens()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hans");
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Images), L.Segment(CategoryKey.Images));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Documents), L.Segment(CategoryKey.Documents));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Spreadsheets), L.Segment(CategoryKey.Spreadsheets));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Pdf), L.Segment(CategoryKey.Pdf));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Presentations), L.Segment(CategoryKey.Presentations));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Archives), L.Segment(CategoryKey.Archives));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Applications), L.Segment(CategoryKey.Applications));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Installers), L.Segment(CategoryKey.Installers));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Videos), L.Segment(CategoryKey.Videos));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Audio), L.Segment(CategoryKey.Audio));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Code), L.Segment(CategoryKey.Code));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Other), L.Segment(CategoryKey.Other));
            Assert.Equal(LegacyHistoryTokens.EncodeCategory(CategoryKey.Folders), L.Segment(CategoryKey.Folders));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void English_preview_uses_ascii_segments_and_language_changes_the_signature()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "note.txt", "hello");
            Directory.CreateDirectory(Path.Combine(area.Source, "Album"));
            WorkArea.WriteFile(Path.Combine(area.Source, "Album"), "a.txt", "a");
            area.Setting.UiLanguage = "en";
            var preview = area.Preview();
            Assert.True(preview.Success, preview.Error);
            var file = preview.Items.Single(x => x.Name == "note.txt");
            var folder = preview.Items.Single(x => x.Name == "Album");
            Assert.Matches("^[A-Za-z0-9]+$", file.ArchiveSegment);
            Assert.Equal(L.Segment(CategoryKey.Folders), folder.ArchiveSegment);
            Assert.DoesNotMatch(@"[^\u0000-\u007F]", file.ArchiveSegment);
            Assert.DoesNotMatch(@"[^\u0000-\u007F]", folder.ArchiveSegment);
            var before = PreviewSignature.Compute(area.Setting, area.Source);
            area.Setting.UiLanguage = "zh-Hans";
            var after = PreviewSignature.Compute(area.Setting, area.Source);
            Assert.NotEqual(before, after);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static string ReadRaw(string key)
    {
        var manager = new System.Resources.ResourceManager("DesktopFileOrganizer.Strings.Strings", typeof(L).Assembly);
        return manager.GetString("Segment." + key, CultureInfo.CurrentUICulture) ?? string.Empty;
    }
}

public class LegacyHistoryTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("zh-Hans")]
    public void Legacy_batches_stay_undoable_and_count_without_code_fields(string culture)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            using var area = WorkArea.Create();
            var file = WriteLegacy(area, "file-one", LegacyHistoryTokens.EncodeKind(ItemKind.File), LegacyHistoryTokens.EncodeStatus(ItemStatus.Success), true);
            var folder = WriteLegacy(area, "folder-one", LegacyHistoryTokens.EncodeKind(ItemKind.Directory), LegacyHistoryTokens.EncodeStatus(ItemStatus.Success), true);
            var partial = WriteLegacy(area, "partial-one", LegacyHistoryTokens.EncodeKind(ItemKind.Directory), LegacyHistoryTokens.EncodeStatus(ItemStatus.PartialComplete), true);
            Save(area, "b_legacy", file, folder, partial);
            var unknown = WriteLegacy(area, "mystery", "not-a-kind", LegacyHistoryTokens.EncodeStatus(ItemStatus.Success), true);
            Save(area, "b_unknown", unknown);
            WriteLegacySummary(area);

            var entries = area.History.List();
            var legacy = entries.Single(x => x.Id == "b_legacy");
            Assert.True(legacy.CanUndo, legacy.UndoBlockReason);
            Assert.Equal(2, legacy.SuccessCount);
            Assert.Equal(1, legacy.PartialCount);
            var mystery = entries.Single(x => x.Id == "b_unknown");
            Assert.False(mystery.CanUndo);
            var old = entries.Single(x => x.IsLegacy);
            Assert.Equal(2, old.SuccessCount);
            Assert.Equal(1, old.FailedCount);
            Assert.Equal(1, old.PartialCount);
            Assert.Equal(1, old.CancelledCount);

            var residuals = area.History.InspectResidualDirectories();
            Assert.Contains(residuals, x => x.Source.EndsWith("partial-one", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static CleanBatchItemRecord WriteLegacy(WorkArea area, string name, string kind, string status, bool deleted)
    {
        var source = Path.Combine(area.Source, name);
        var target = Path.Combine(area.Archive, name);
        Directory.CreateDirectory(area.Archive);
        if (kind == LegacyHistoryTokens.EncodeKind(ItemKind.Directory))
        {
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "inside.txt"), "x");
        }
        else
        {
            File.WriteAllText(target, "x");
        }

        return new CleanBatchItemRecord
        {
            ItemId = name,
            Name = name,
            Kind = kind,
            Status = status,
            SourcePath = source,
            ActualTargetPath = target,
            PlannedTargetPath = target,
            ContentHash = "abc",
            SourceDeleted = deleted
        };
    }

    private static void Save(WorkArea area, string id, params CleanBatchItemRecord[] items)
    {
        var dir = Path.Combine(area.Logs, "batches");
        Directory.CreateDirectory(dir);
        var record = new CleanBatchRecord
        {
            SchemaVersion = 2,
            BatchId = id,
            Mode = "Manual",
            State = "Completed",
            StartedAt = DateTime.Now,
            SourceRoot = area.Source,
            ArchiveRoot = area.Archive,
            Items = items.ToList()
        };
        File.WriteAllText(Path.Combine(dir, id + ".json"), JsonHelper.Serialize(record));
    }

    private static void WriteLegacySummary(WorkArea area)
    {
        var items = new[]
        {
            new CleanLogItem { Status = LegacyHistoryTokens.EncodeStatus(ItemStatus.Success), ItemType = LegacyHistoryTokens.EncodeKind(ItemKind.File) },
            new CleanLogItem { Status = LegacyHistoryTokens.EncodeStatus(ItemStatus.Success), ItemType = LegacyHistoryTokens.EncodeKind(ItemKind.Directory) },
            new CleanLogItem { Status = LegacyHistoryTokens.EncodeStatus(ItemStatus.Failed), ItemType = LegacyHistoryTokens.EncodeKind(ItemKind.File) },
            new CleanLogItem { Status = "部分完成", ItemType = LegacyHistoryTokens.EncodeKind(ItemKind.Directory) },
            new CleanLogItem { Status = "Cancelled", ItemType = LegacyHistoryTokens.EncodeKind(ItemKind.File) }
        };
        File.WriteAllText(Path.Combine(area.Logs, "clean_old.json"), JsonHelper.Serialize(items));
    }
}

public class NewRecordTests
{
    [Fact]
    public void New_batches_write_codes_and_legacy_tokens()
    {
        using var area = WorkArea.Create();
        WorkArea.WriteFile(area.Source, "note.txt", "hello");
        var preview = area.Preview();
        Assert.True(preview.Success, preview.Error);
        var result = area.Execute(preview);
        Assert.True(result.Started, result.BlockReason);
        var record = area.History.LoadBatch(result.BatchFilePath);
        Assert.NotNull(record);
        Assert.Equal(3, record!.SchemaVersion);
        var item = record.Items.Single(x => x.Name == "note.txt");
        Assert.Equal(ItemStatus.Success.ToString(), item.StatusCode);
        Assert.Equal(ItemKind.File.ToString(), item.KindCode);
        Assert.Equal(LegacyHistoryTokens.EncodeStatus(ItemStatus.Success), item.Status);
        Assert.Equal(LegacyHistoryTokens.EncodeKind(ItemKind.File), item.Kind);
        Assert.False(string.IsNullOrWhiteSpace(item.CategoryKey));
        Assert.Equal(LegacyHistoryTokens.EncodeStatus(ItemStatus.Success), item.Status);
        Assert.Equal(LegacyHistoryTokens.EncodeKind(ItemKind.File), item.Kind);
    }
}

public class UndoRetryTest
{
    [Fact]
    public void Retry_after_verified_journal_keeps_the_forward_archive_path()
    {
        using var area = WorkArea.Create();
        WorkArea.WriteFile(area.Source, "undo-me.txt", "body");
        var preview = area.Preview();
        var result = area.Execute(preview);
        var before = area.History.LoadBatch(result.BatchFilePath)!;
        var forward = before.Items.Single();
        var archive = forward.ActualTargetPath;
        var stage = forward.Stage;
        var hash = forward.ContentHash;
        var staging = forward.StagingPath;
        var thrown = false;
        area.History.UndoJournalFault = moveStage =>
        {
            if (!thrown && moveStage == MoveStages.Verified)
            {
                thrown = true;
                throw new IOException("injected");
            }
        };
        var first = area.History.Undo(result.BatchFilePath, null, CancellationToken.None);
        Assert.Contains(first.Items, x => x.Status != ItemStatus.Success);
        var mid = area.History.LoadBatch(result.BatchFilePath)!;
        var midItem = mid.Items.Single();
        Assert.Equal(archive, midItem.ActualTargetPath);
        Assert.Equal(stage, midItem.Stage);
        Assert.Equal(hash, midItem.ContentHash);
        Assert.Equal(staging, midItem.StagingPath);
        area.History.UndoJournalFault = null;
        var second = area.History.Undo(result.BatchFilePath, null, CancellationToken.None);
        Assert.Contains(second.Items, x => x.Status == ItemStatus.Success);
        var after = area.History.LoadBatch(result.BatchFilePath)!;
        var afterItem = after.Items.Single();
        Assert.Equal(archive, afterItem.ActualTargetPath);
        Assert.Equal(stage, afterItem.Stage);
        Assert.Equal(hash, afterItem.ContentHash);
        Assert.True(File.Exists(forward.SourcePath));
    }
}

public class UndoCrashTest
{
    [Fact]
    public void The_batch_is_saved_after_each_undo_item()
    {
        using var area = WorkArea.Create();
        WorkArea.WriteFile(area.Source, "one.txt", "1");
        WorkArea.WriteFile(area.Source, "two.txt", "2");
        var result = area.Execute(area.Preview());
        var saved = 0;
        area.History.AfterUndoItemSaved = count =>
        {
            saved = count;
            if (count == 1)
                throw new IOException("stop");
        };
        Assert.ThrowsAny<IOException>(() => area.History.Undo(result.BatchFilePath, null, CancellationToken.None));
        var mid = area.History.LoadBatch(result.BatchFilePath)!;
        Assert.Equal(1, mid.Items.Count(x => x.UndoCompleted));
        Assert.Equal(1, mid.Items.Count(x => !x.UndoCompleted && x.SourceDeleted));
        area.History.AfterUndoItemSaved = null;
        var retry = area.History.Undo(result.BatchFilePath, null, CancellationToken.None);
        Assert.Contains(retry.Items, x => x.Status == ItemStatus.Success);
        Assert.Equal(1, saved);
    }
}

public class ExecutePersistFailureTest
{
    [Fact]
    public void A_history_write_failure_does_not_move_later_items()
    {
        using var area = WorkArea.Create();
        var first = WorkArea.WriteFile(area.Source, "first.txt", "1");
        var second = WorkArea.WriteFile(area.Source, "second.txt", "2");
        var preview = area.Preview();
        var locked = false;
        var result = area.Service.Execute(new ExecuteRequest
        {
            Items = preview.Items.Select(x => x.Clone()).ToList(),
            Setting = area.Setting.Clone(),
            SourceRoot = area.Source,
            PreviewSignature = preview.Signature,
            PreviewValid = true,
            Mode = CleanMode.Manual,
            OnItemFinished = item =>
            {
                if (locked || item.StatusCode != ItemStatus.Success)
                    return;
                locked = true;
                var batch = Directory.GetFiles(Path.Combine(area.Logs, "batches"), "b_*.json").Single();
                File.SetAttributes(batch, FileAttributes.ReadOnly);
            }
        });
        Assert.True(result.Started, result.BlockReason);
        var moved = result.Items.Single(x => x.Name == "first.txt");
        var held = result.Items.Single(x => x.Name == "second.txt");
        Assert.Equal(ItemStatus.Success, moved.StatusCode);
        Assert.NotEqual(ItemStatus.Success, held.StatusCode);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(second));
        foreach (var batch in Directory.GetFiles(Path.Combine(area.Logs, "batches"), "b_*.json"))
            File.SetAttributes(batch, FileAttributes.Normal);
        var record = area.History.LoadBatch(result.BatchFilePath);
        if (record != null)
        {
            Assert.Contains(record.Items, x => x.Name == "first.txt" && x.StatusCode == ItemStatus.Success.ToString());
            Assert.True(record.State is "CompletedWithErrors" or "Running" or "PartialComplete");
        }
        else
        {
            var entries = area.History.List();
            Assert.Contains(entries, x => x.State is "Running" or "CompletedWithErrors");
        }
    }
}

public class FallbackTest
{
    [Fact]
    public void Copy_fallback_uses_the_not_same_device_code()
    {
        var cross = new IOException("The file is on another volume", unchecked((int)0x80070011));
        Assert.True(SafeMoveService.ShouldFallbackToCopy(cross));
        var messageOnly = new IOException("different volume");
        Assert.False(SafeMoveService.ShouldFallbackToCopy(messageOnly));
        Assert.False(SafeMoveService.ShouldFallbackToCopy(new IOException("access denied", 5)));
        Assert.False(SafeMoveService.ShouldFallbackToCopy(new IOException("low 16 bits only", 17)));
        Assert.False(SafeMoveService.ShouldFallbackToCopy(new IOException("other facility", unchecked((int)0x80040011))));
    }
}

public class CultureTest
{
    [Fact]
    public void Date_folder_and_batch_id_use_the_gregorian_year()
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            var thai = CultureInfo.GetCultureInfo("th-TH");
            CultureInfo.CurrentCulture = thai;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "year.txt", "y");
            var preview = area.Preview();
            Assert.True(preview.Success, preview.Error);
            var item = preview.Items.Single(x => x.Name == "year.txt");
            var gregorian = DateTime.Now.ToString("yyyy", CultureInfo.InvariantCulture);
            Assert.Contains(gregorian, item.TargetPath);
            Assert.DoesNotContain((int.Parse(gregorian, CultureInfo.InvariantCulture) + 543).ToString(CultureInfo.InvariantCulture), item.TargetPath);
            var session = area.History.Begin("Manual", area.Source, area.Archive);
            Assert.Contains(gregorian, session.Record.BatchId);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }
}

public class SingleFilePublishTest
{
    [Fact]
    public void Publish_profile_yields_one_runnable_exe()
    {
        var root = ResourceCompletenessTests.RepoRoot();
        var publish = Path.Combine(root, "DesktopFileOrganizer", "bin", "Publish", "v1.2.0-single");
        if (Directory.Exists(publish))
            Directory.Delete(publish, true);
        var project = Path.Combine(root, "DesktopFileOrganizer", "DesktopFileOrganizer.csproj");
        var start = new System.Diagnostics.ProcessStartInfo("dotnet", "publish \"" + project + "\" -p:PublishProfile=SingleFile-win-x64 -p:EnableWindowsTargeting=true")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var process = System.Diagnostics.Process.Start(start);
        Assert.NotNull(process);
        var output = process!.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(180000), output);
        Assert.Equal(0, process.ExitCode);
        var files = Directory.GetFiles(publish);
        Assert.Single(files);
        Assert.EndsWith(".exe", files[0], StringComparison.OrdinalIgnoreCase);
        using var icon = typeof(WindowChrome).Assembly.GetManifestResourceStream("DesktopFileOrganizer.app.ico");
        Assert.NotNull(icon);
        Assert.True(icon!.Length > 0);

        if (!OperatingSystem.IsWindows())
            return;

        var data = Path.Combine(Path.GetTempPath(), "dfo-probe-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(data, "desktop");
        Directory.CreateDirectory(source);
        var probe = new System.Diagnostics.ProcessStartInfo(files[0], "--automation --probe-instance --data-dir=\"" + data + "\" --source=\"" + source + "\" --mutex-name=dfo-probe-" + Guid.NewGuid().ToString("N"))
        {
            UseShellExecute = false
        };
        using var exe = System.Diagnostics.Process.Start(probe);
        Assert.NotNull(exe);
        Assert.True(exe!.WaitForExit(20000));
        Assert.Equal(0, exe.ExitCode);

        var bundle = new System.Diagnostics.ProcessStartInfo(files[0], "--probe-bundle")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var check = System.Diagnostics.Process.Start(bundle);
        Assert.NotNull(check);
        var bundleOutput = check!.StandardOutput.ReadToEnd() + check.StandardError.ReadToEnd();
        Assert.True(check.WaitForExit(20000), bundleOutput);
        Assert.True(check.ExitCode == 0, bundleOutput);
        Assert.Contains("resources=zh-Hans", bundleOutput, StringComparison.Ordinal);
        Assert.Contains("icon=", bundleOutput, StringComparison.Ordinal);
    }
}

public class VerificationFollowUpTests
{
    [Fact]
    public void Undo_ui_does_not_block_the_calling_thread()
    {
        var root = ResourceCompletenessTests.RepoRoot();
        var history = File.ReadAllText(Path.Combine(root, "DesktopFileOrganizer", "Forms", "FrmHistory.cs"));
        var main = File.ReadAllText(Path.Combine(root, "DesktopFileOrganizer", "Forms", "FrmMain.cs"));
        Assert.DoesNotContain("GetAwaiter().GetResult()", history, StringComparison.Ordinal);
        Assert.DoesNotContain("GetAwaiter().GetResult()", main, StringComparison.Ordinal);
        Assert.Contains("var scanToken = _runCts.Token", main, StringComparison.Ordinal);
        Assert.Contains("scanToken", main, StringComparison.Ordinal);
    }

    [Fact]
    public void A_history_write_failure_on_cancel_still_returns()
    {
        using var area = WorkArea.Create();
        WorkArea.WriteFile(area.Source, "first.txt", "1");
        var second = WorkArea.WriteFile(area.Source, "second.txt", "2");
        var preview = area.Preview();
        using var cancel = new CancellationTokenSource();
        var result = area.Service.Execute(new ExecuteRequest
        {
            Items = preview.Items.Select(x => x.Clone()).ToList(),
            Setting = area.Setting.Clone(),
            SourceRoot = area.Source,
            PreviewSignature = preview.Signature,
            PreviewValid = true,
            Mode = CleanMode.Manual,
            OnItemFinished = item =>
            {
                if (item.StatusCode != ItemStatus.Success)
                    return;
                cancel.Cancel();
                var batch = Directory.GetFiles(Path.Combine(area.Logs, "batches"), "b_*.json").Single();
                File.Delete(batch);
                Directory.CreateDirectory(batch);
            }
        }, null, cancel.Token);
        Assert.True(result.Started, result.BlockReason);
        Assert.False(string.IsNullOrWhiteSpace(result.SecondaryError));
        var cancelledItem = Assert.Single(result.Items, x => x.StatusCode == ItemStatus.Cancelled);
        Assert.True(File.Exists(cancelledItem.SourcePath));
        _ = second;
    }

    [Fact]
    public void Acknowledged_temporary_copy_stays_listed()
    {
        using var area = WorkArea.Create();
        var batches = Path.Combine(area.Logs, "batches");
        Directory.CreateDirectory(batches);
        var staging = Path.Combine(area.Archive, "kept.txt");
        Directory.CreateDirectory(area.Archive);
        File.WriteAllText(staging, "kept");
        var source = WorkArea.WriteFile(area.Source, "kept.txt", "kept");
        var line = new JournalLine
        {
            Time = DateTime.Now,
            ItemId = "kept",
            Stage = MoveStages.Acknowledged,
            Source = source,
            Target = Path.Combine(area.Archive, "final.txt"),
            Staging = staging
        };
        File.WriteAllText(Path.Combine(batches, "kept.journal.jsonl"), JsonHelper.Serialize(line) + Environment.NewLine);
        var found = area.History.InspectRecovery();
        Assert.Contains(found, x => string.Equals(x.Staging, staging, StringComparison.OrdinalIgnoreCase));

        File.Delete(staging);
        var hidden = area.History.InspectRecovery();
        Assert.DoesNotContain(hidden, x => string.Equals(x.Staging, staging, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Acknowledged_leftover_folder_stays_listed()
    {
        using var area = WorkArea.Create();
        WorkArea.WriteFile(area.Source, "note.txt", "hello");
        var result = area.Execute(area.Preview());
        Assert.True(result.Started, result.BlockReason);
        var record = area.History.LoadBatch(result.BatchFilePath);
        Assert.NotNull(record);
        var item = record!.Items.Single(x => x.Name == "note.txt");
        var folder = Directory.CreateDirectory(Path.Combine(area.Source, "left-folder")).FullName;
        item.Name = "left-folder";
        item.KindCode = nameof(ItemKind.Directory);
        item.Kind = LegacyHistoryTokens.EncodeKind(ItemKind.Directory);
        item.StatusCode = nameof(ItemStatus.PartialComplete);
        item.Status = LegacyHistoryTokens.EncodeStatus(ItemStatus.PartialComplete);
        item.Stage = MoveStages.Acknowledged;
        item.ResidualCleaned = false;
        item.SourcePath = folder;
        File.WriteAllText(result.BatchFilePath, JsonHelper.Serialize(record));
        var findings = area.History.InspectResidualDirectories(null);
        Assert.Contains(findings, x => string.Equals(x.Source, folder, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Changed_file_undo_confirm_runs_on_the_caller_thread()
    {
        Exception? error = null;
        var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                using var area = WorkArea.Create();
                WorkArea.WriteFile(area.Source, "changed.txt", "old");
                var result = area.Execute(area.Preview());
                Assert.True(result.Started, result.BlockReason);
                var record = area.History.LoadBatch(result.BatchFilePath);
                Assert.NotNull(record);
                var target = record!.Items.Single().ActualTargetPath;
                File.WriteAllText(target, "edited");
                var asked = 0;
                var outcome = area.History.Undo(result.BatchFilePath, _ =>
                {
                    asked++;
                    Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
                    return false;
                }, CancellationToken.None);
                Assert.Equal(1, asked);
                Assert.Equal(ItemStatus.Skipped, Assert.Single(outcome.Items).Status);
                Assert.Equal("edited", File.ReadAllText(target));
                Assert.False(File.Exists(record.Items.Single().SourcePath));
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "STA undo did not finish");
        Assert.True(error == null, error?.ToString());
    }

    [Fact]
    public void Journal_reader_shares_the_file_with_a_writer()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dfo-journal-share-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var journal = Path.Combine(dir, "kept.journal.jsonl");
        File.WriteAllText(journal, string.Empty);
        MigrationIndex.HoldPath = journal;
        MigrationIndex.WhileOpen = () => BatchSession.Append(journal, new JournalLine
        {
            Time = DateTime.Now,
            ItemId = "kept",
            Stage = MoveStages.Planned
        });
        try
        {
            MigrationIndex.ReadLastLines(journal);
            Assert.Contains("\"kept\"", File.ReadAllText(journal), StringComparison.Ordinal);
        }
        finally
        {
            MigrationIndex.WhileOpen = null;
            MigrationIndex.HoldPath = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Batch_reader_shares_the_file_with_a_replace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dfo-batch-share-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var batch = Path.Combine(dir, "kept.json");
        File.WriteAllText(batch, "{\"before\":true}");
        AtomicFile.HoldPath = batch;
        AtomicFile.WhileFileOpen = () => AtomicFile.WriteAllText(batch, "{\"after\":true}");
        try
        {
            var text = AtomicFile.ReadAllText(batch);
            Assert.Contains("before", text, StringComparison.Ordinal);
            Assert.Contains("after", File.ReadAllText(batch), StringComparison.Ordinal);
        }
        finally
        {
            AtomicFile.WhileFileOpen = null;
            AtomicFile.HoldPath = null;
            Directory.Delete(dir, true);
        }
    }
}
