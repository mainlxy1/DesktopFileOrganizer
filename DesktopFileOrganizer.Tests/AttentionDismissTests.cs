using System.Reflection;
using System.Windows.Forms;
using DesktopFileOrganizer.Forms;

namespace DesktopFileOrganizer.Tests;

public class AttentionDismissTests
{
    [Fact]
    public void Dismiss_hides_a_copy_and_a_second_dismiss_is_already_done()
    {
        using var area = WorkArea.Create();
        var staging = SeedCopy(area);
        Assert.Contains(area.History.InspectRecovery(), x => Same(x.Staging, staging));
        Assert.Equal(Listed(area.History), area.History.CountNeedsAttention(null));

        var batch = Path.Combine(area.Logs, "batches", "kept.json");
        Assert.Equal(1, area.History.DismissItem(batch, "kept"));
        Assert.DoesNotContain(area.History.InspectRecovery(), x => Same(x.Staging, staging));
        Assert.Contains(area.History.InspectRecovery(default, true), x => Same(x.Staging, staging));
        Assert.Equal(0, area.History.CountNeedsAttention(null));
        Assert.Equal(-1, area.History.DismissItem(batch, "kept"));
    }

    [Fact]
    public void Acknowledged_leftover_stays_until_dismiss_or_the_folder_is_gone()
    {
        using var area = WorkArea.Create();
        var folder = SeedLeftover(area, "note.txt");
        File.WriteAllText(Path.Combine(folder, "still.txt"), "still");
        Assert.Contains(area.History.InspectResidualDirectories(), x => Same(x.Source, folder));
        Assert.Equal(Listed(area.History), area.History.CountNeedsAttention(null));

        var batch = Directory.GetFiles(Path.Combine(area.Logs, "batches"), "b_*.json").Single();
        Assert.Equal(1, area.History.DismissItem(batch, area.History.LoadBatch(batch)!.Items.Single().ItemId));
        Assert.DoesNotContain(area.History.InspectResidualDirectories(), x => Same(x.Source, folder));
        Assert.Contains(area.History.InspectResidualDirectories(null, default, true), x => Same(x.Source, folder));
        Assert.Equal(0, area.History.CountNeedsAttention(null));
        Assert.Equal(Listed(area.History), area.History.CountNeedsAttention(null));
    }

    [Fact]
    public void A_deleted_leftover_folder_leaves_the_count()
    {
        using var area = WorkArea.Create();
        var folder = SeedLeftover(area, "note.txt");
        Directory.Delete(folder, true);
        Assert.DoesNotContain(area.History.InspectResidualDirectories(null, default, true), x => Same(x.Source, folder));
        Assert.Equal(0, area.History.CountNeedsAttention(null));
        Assert.Equal(Listed(area.History), area.History.CountNeedsAttention(null));
    }

    [Fact]
    public void A_partial_folder_drops_out_after_the_original_folder_is_removed()
    {
        using var area = WorkArea.Create();
        var folder = Directory.CreateDirectory(Path.Combine(area.Source, "left-folder")).FullName;
        var batches = Path.Combine(area.Logs, "batches");
        Directory.CreateDirectory(batches);
        var record = new CleanBatchRecord
        {
            SchemaVersion = 3,
            BatchId = "partial-folder",
            State = "Finished",
            SourceRoot = area.Source,
            ArchiveRoot = area.Archive,
            Items =
            {
                new CleanBatchItemRecord
                {
                    ItemId = "partial-folder",
                    Name = "left-folder",
                    KindCode = nameof(ItemKind.Directory),
                    Kind = LegacyHistoryTokens.EncodeKind(ItemKind.Directory),
                    StatusCode = nameof(ItemStatus.PartialComplete),
                    Status = LegacyHistoryTokens.EncodeStatus(ItemStatus.PartialComplete),
                    SourcePath = folder,
                    ActualTargetPath = Path.Combine(area.Archive, "left-folder")
                }
            }
        };
        File.WriteAllText(Path.Combine(batches, "partial-folder.json"), JsonHelper.Serialize(record));
        File.WriteAllText(Path.Combine(batches, "partial-folder.journal.jsonl"), JsonHelper.Serialize(new JournalLine
        {
            Time = DateTime.Now,
            ItemId = "partial-folder",
            Stage = MoveStages.Partial,
            Source = folder,
            Target = record.Items[0].ActualTargetPath
        }) + Environment.NewLine);
        Assert.Equal(1, area.History.CountNeedsAttention(null));
        Assert.Equal(Listed(area.History), area.History.CountNeedsAttention(null));
        Directory.Delete(folder);
        Assert.Equal(0, area.History.CountNeedsAttention(null));
        Assert.DoesNotContain(area.History.InspectResidualDirectories(null, default, true), x => Same(x.Source, folder));
        Assert.DoesNotContain(area.History.InspectRecovery(default, true), x => Same(x.Source, folder));
    }

    [Fact]
    public void A_failed_undo_line_can_be_dismissed()
    {
        using var area = WorkArea.Create();
        var source = Path.Combine(area.Source, "kept.txt");
        var target = Path.Combine(area.Archive, "kept.txt");
        Directory.CreateDirectory(area.Archive);
        File.WriteAllText(source, "kept");
        File.WriteAllText(target, "archived");
        var batches = Path.Combine(area.Logs, "batches");
        Directory.CreateDirectory(batches);
        var record = new CleanBatchRecord
        {
            SchemaVersion = 3,
            BatchId = "undo-kept",
            State = "Finished",
            SourceRoot = area.Source,
            ArchiveRoot = area.Archive,
            Items =
            {
                new CleanBatchItemRecord
                {
                    ItemId = "kept",
                    Name = "kept.txt",
                    StatusCode = nameof(ItemStatus.Success),
                    Status = LegacyHistoryTokens.EncodeStatus(ItemStatus.Success),
                    SourcePath = source,
                    ActualTargetPath = target
                }
            }
        };
        var batch = Path.Combine(batches, "undo-kept.json");
        File.WriteAllText(batch, JsonHelper.Serialize(record));
        File.WriteAllText(Path.Combine(batches, "undo-kept.journal.jsonl"), JsonHelper.Serialize(new JournalLine
        {
            Time = DateTime.Now,
            ItemId = "kept#undo",
            Stage = MoveStages.Verified,
            Source = target,
            Target = source
        }) + Environment.NewLine);

        Assert.Contains(area.History.InspectRecovery(), x => x.ItemId == "kept#undo");
        Assert.Equal(1, area.History.CountNeedsAttention(null));
        Assert.Equal(Listed(area.History), area.History.CountNeedsAttention(null));
        Assert.Equal(0, area.History.DismissItem(batch, "missing#undo"));
        Assert.Equal(1, area.History.DismissItem(batch, "kept#undo"));
        Assert.DoesNotContain(area.History.InspectRecovery(), x => x.ItemId == "kept#undo");
        Assert.Equal(0, area.History.CountNeedsAttention(null));
        Assert.Equal(-1, area.History.DismissItem(batch, "kept#undo"));
        Assert.Contains(area.History.InspectRecovery(default, true), x => x.ItemId == "kept#undo" && x.Dismissed);
    }

    [Fact]
    public void Unreadable_records_are_listed_and_counted_together()
    {
        using var area = WorkArea.Create();
        var batches = Path.Combine(area.Logs, "batches");
        Directory.CreateDirectory(batches);
        File.WriteAllText(Path.Combine(batches, "bad.journal.jsonl"), "{");
        File.WriteAllText(Path.Combine(batches, "bad-batch.json"), "{");
        var count = area.History.CountNeedsAttention(null);
        Assert.Equal(Listed(area.History), count);
        Assert.Equal(2, count);
        var recovery = Assert.Single(area.History.InspectRecovery());
        Assert.Equal(CleanHistoryService.UnreadableItemId, recovery.ItemId);
        Assert.Equal(L.Get("Attention.UnreadableName"), recovery.Title);
        Assert.True(Directory.Exists(recovery.Source));
        var residual = Assert.Single(area.History.InspectResidualDirectories());
        Assert.Equal(CleanHistoryService.UnreadableItemId, residual.ItemId);
        Assert.Equal(L.Get("Attention.UnreadableName"), residual.Name);
        Assert.True(Directory.Exists(residual.Source));
    }

    [Fact]
    public void An_undo_row_names_the_desktop_as_the_original()
    {
        RunSta(() =>
        {
            using var area = WorkArea.Create();
            var desktopFile = Path.Combine(area.Source, "kept.txt");
            var archiveFile = Path.Combine(area.Archive, "kept.txt");
            Directory.CreateDirectory(area.Archive);
            File.WriteAllText(desktopFile, "kept");
            File.WriteAllText(archiveFile, "archived");
            var batches = Path.Combine(area.Logs, "batches");
            Directory.CreateDirectory(batches);
            File.WriteAllText(Path.Combine(batches, "undo-kept.json"), JsonHelper.Serialize(new CleanBatchRecord
            {
                SchemaVersion = 3,
                BatchId = "undo-kept",
                State = "Finished",
                SourceRoot = area.Source,
                ArchiveRoot = area.Archive,
                Items =
                {
                    new CleanBatchItemRecord
                    {
                        ItemId = "kept",
                        Name = "kept.txt",
                        StatusCode = nameof(ItemStatus.Success),
                        Status = LegacyHistoryTokens.EncodeStatus(ItemStatus.Success),
                        SourcePath = desktopFile,
                        ActualTargetPath = archiveFile
                    }
                }
            }));
            File.WriteAllText(Path.Combine(batches, "undo-kept.journal.jsonl"), JsonHelper.Serialize(new JournalLine
            {
                Time = DateTime.Now,
                ItemId = "kept#undo",
                Stage = MoveStages.Verified,
                Source = archiveFile,
                Target = desktopFile
            }) + Environment.NewLine);
            FrmAttention.AutomateDialogs = true;
            FrmAttention.AutomatedAnswer = DialogResult.No;
            FrmAttention.Dialogs.Clear();
            using var form = new FrmAttention(area.History, new CleanExecutionHost(), null);
            try
            {
                form.Show();
                Application.DoEvents();
                var list = Find<ListView>(form, "");
                PumpUntil(() => list.Items.Count == 1, 20000);
                list.Items[0].Selected = true;
                Find<Button>(form, "dismiss").PerformClick();
                var text = Assert.Single(FrmAttention.Dialogs);
                var originalAt = text.IndexOf(area.Source, StringComparison.OrdinalIgnoreCase);
                var archiveAt = text.IndexOf(area.Archive, StringComparison.OrdinalIgnoreCase);
                Assert.True(originalAt >= 0 && archiveAt > originalAt, text);
            }
            finally
            {
                FrmAttention.AutomateDialogs = false;
                FrmAttention.AutomatedAnswer = DialogResult.Yes;
                FrmAttention.Dialogs.Clear();
            }
        });
    }

    [Fact]
    public void An_unreadable_row_cannot_be_dismissed_and_opens_history()
    {
        RunSta(() =>
        {
            using var area = WorkArea.Create();
            var batches = Path.Combine(area.Logs, "batches");
            Directory.CreateDirectory(batches);
            File.WriteAllText(Path.Combine(batches, "bad.journal.jsonl"), "{");
            using var form = new FrmAttention(area.History, new CleanExecutionHost(), null);
            form.Show();
            Application.DoEvents();
            var list = Find<ListView>(form, "");
            PumpUntil(() => list.Items.Count == 1, 20000);
            var dismiss = Find<Button>(form, "dismiss");
            var original = Find<Button>(form, "openOriginal");
            Assert.Equal(L.Get("Attention.OpenOriginal"), original.Text);
            list.Items[0].Selected = true;
            Application.DoEvents();
            Assert.False(dismiss.Enabled);
            Assert.Equal(L.Get("Attention.OpenHistory"), original.Text);
            FrmAttention.AutomateDialogs = true;
            FrmAttention.Dialogs.Clear();
            try
            {
                dismiss.PerformClick();
                Assert.Empty(FrmAttention.Dialogs);
            }
            finally
            {
                FrmAttention.AutomateDialogs = false;
                FrmAttention.Dialogs.Clear();
            }
        });
    }

    [Fact]
    public void Attention_count_does_not_hash_an_empty_leftover_folder()
    {
        using var area = WorkArea.Create();
        var source = Directory.CreateDirectory(Path.Combine(area.Source, "left-empty")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(area.Archive, "left-empty")).FullName;
        File.WriteAllText(Path.Combine(target, "inside.txt"), "inside");
        var identity = NativeFileSystem.TryGetIdentity(source);
        var batches = Path.Combine(area.Logs, "batches");
        Directory.CreateDirectory(batches);
        var record = new CleanBatchRecord
        {
            SchemaVersion = 3,
            BatchId = "empty-left",
            State = "Finished",
            SourceRoot = area.Source,
            ArchiveRoot = area.Archive,
            Items =
            {
                new CleanBatchItemRecord
                {
                    ItemId = "empty-left",
                    Name = "left-empty",
                    KindCode = nameof(ItemKind.Directory),
                    Kind = LegacyHistoryTokens.EncodeKind(ItemKind.Directory),
                    StatusCode = nameof(ItemStatus.PartialComplete),
                    Status = LegacyHistoryTokens.EncodeStatus(ItemStatus.PartialComplete),
                    SourcePath = source,
                    ActualTargetPath = target,
                    ContentHash = "not-read-by-the-count",
                    SourceVolumeSerial = identity?.VolumeSerial ?? 1,
                    SourceFileIndex = identity?.FileIndex ?? 1
                }
            }
        };
        File.WriteAllText(Path.Combine(batches, "empty-left.json"), JsonHelper.Serialize(record));
        SafeMoveService.ResetContentHashCalls();
        var count = area.History.CountNeedsAttention(null);
        Assert.Equal(0, SafeMoveService.ContentHashCalls);
        Assert.Equal(1, count);
        Assert.Equal(Listed(area.History), count);

        if (identity != null && OperatingSystem.IsWindows())
        {
            SafeMoveService.ResetContentHashCalls();
            _ = area.History.InspectResidualDirectories(null);
            Assert.True(SafeMoveService.ContentHashCalls > 0, "the open window did not hash this leftover, so the count check did not prove it skipped hashing");
        }
    }

    [Fact]
    public void History_refuses_close_and_escape_during_undo_and_restores_the_scheduler()
    {
        RunSta(() =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "one.txt", "one");
            var result = area.Execute(area.Preview());
            Assert.True(result.Started, result.BlockReason);
            var started = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            area.History.BeforeUndoWork = () =>
            {
                started.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(20)), "undo stayed blocked");
            };

            var configDir = Path.Combine(Path.GetTempPath(), "dfo-sched-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(configDir);
            using var scheduler = new AutoCleanScheduler(new SettingService(Path.Combine(configDir, "settings.json")), (_, _) => Task.FromResult(AutoRunResult.Skip("idle")), null, Path.Combine(configDir, "scheduler-state.json"));
            scheduler.SetActivity(AppActivity.ViewingPreview);
            using var form = new FrmHistory(area.History, new CleanExecutionHost(), scheduler, null, stillOpen =>
            {
                if (stillOpen)
                    scheduler.SetActivity(AppActivity.UserPrompt);
                else if (scheduler.Activity is AppActivity.RecoveryOrUndo or AppActivity.UserPrompt)
                    scheduler.SetActivity(AppActivity.ViewingPreview);
            });
            form.Show();
            Application.DoEvents();
            var task = form.UndoForTestAsync(result.BatchFilePath);
            try
            {
                PumpUntil(() => started.IsSet, 20000);
                var close = Find<Button>(form, "closeHistory");
                Assert.False(close.Enabled);
                form.Close();
                Application.DoEvents();
                Assert.True(form.Visible);
                var processDialogKey = typeof(Form).GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(processDialogKey);
                processDialogKey!.Invoke(form, new object[] { Keys.Escape });
                Application.DoEvents();
                Assert.True(form.Visible);

                var args = new FormClosingEventArgs(CloseReason.FormOwnerClosing, false);
                var onClosing = typeof(Form).GetMethod("OnFormClosing", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(onClosing);
                onClosing!.Invoke(form, new object[] { args });
                Assert.False(args.Cancel);
                form.Hide();
                release.Set();
                PumpUntil(() => task.IsCompleted, 20000);
                Assert.False(task.IsFaulted, task.Exception?.ToString());
                Assert.Equal(AppActivity.ViewingPreview, scheduler.Activity);
            }
            finally
            {
                release.Set();
                if (!task.IsCompleted)
                    PumpUntil(() => task.IsCompleted, 20000);
            }
        });
    }

    [Fact]
    public void Dismiss_is_refused_while_the_gate_is_busy()
    {
        RunSta(() =>
        {
            using var area = WorkArea.Create();
            SeedCopy(area);
            var host = new CleanExecutionHost();
            Assert.True(host.TryBegin(CleanTrigger.Manual));
            FrmAttention.AutomateDialogs = true;
            FrmAttention.Dialogs.Clear();
            using var form = new FrmAttention(area.History, host, null);
            try
            {
                form.Show();
                Application.DoEvents();
                var list = Find<ListView>(form, "");
                PumpUntil(() => list.Items.Count > 0, 20000);
                list.Items[0].Selected = true;
                Find<Button>(form, "dismiss").PerformClick();
                Assert.Contains(FrmAttention.Dialogs, text => text.Contains(L.Get("Phrase.OrganizeTaskAlreadyRunning"), StringComparison.Ordinal));
                Assert.Contains(area.History.InspectRecovery(), x => x.ItemId == "kept");
                var batch = Path.Combine(area.Logs, "batches", "kept.json");
                Assert.Equal(1, area.History.DismissItem(batch, "kept"));
                Assert.Equal(-1, area.History.DismissItem(batch, "kept"));
            }
            finally
            {
                host.End();
                FrmAttention.AutomateDialogs = false;
                FrmAttention.AutomatedAnswer = DialogResult.Yes;
                FrmAttention.Dialogs.Clear();
            }
        });
    }

    [Fact]
    public void Escape_in_the_search_box_clears_only_the_search()
    {
        RunMain(form =>
        {
            var preview = Find<Button>(form, "preview");
            preview.PerformClick();
            PumpUntil(() => preview.Enabled && preview.Text == L.Get("Phrase.ScanDesktop"), 20000);
            var grid = Find<DataGridView>(form, "");
            var before = grid.Rows.Count;
            Assert.True(before > 0);
            var search = Find<TextBox>(form, "search");
            search.Text = "zzz";
            Application.DoEvents();
            var onKeyDown = typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(onKeyDown);
            onKeyDown!.Invoke(search, new object[] { new KeyEventArgs(Keys.Escape) });
            Application.DoEvents();
            Assert.Equal(string.Empty, search.Text);
            Assert.Equal(before, grid.Rows.Count);
            return search.Text;
        });
    }

    [Fact]
    public void Clear_list_is_ignored_while_busy()
    {
        RunMain(form =>
        {
            var preview = Find<Button>(form, "preview");
            preview.PerformClick();
            PumpUntil(() => preview.Enabled && preview.Text == L.Get("Phrase.ScanDesktop"), 20000);
            var grid = Find<DataGridView>(form, "");
            var before = grid.Rows.Count;
            Assert.True(before > 0);
            var scanning = typeof(FrmMain).GetField("_scanning", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(scanning);
            var clear = grid.ContextMenuStrip!.Items.Find("clearList", true).Single();
            scanning!.SetValue(form, true);
            clear.PerformClick();
            Application.DoEvents();
            Assert.Equal(before, grid.Rows.Count);
            scanning.SetValue(form, false);
            clear.PerformClick();
            Application.DoEvents();
            Assert.True(grid.Rows.Count < before);
            return grid.Rows.Count.ToString();
        });
    }

    private static string SeedCopy(WorkArea area)
    {
        var batches = Path.Combine(area.Logs, "batches");
        Directory.CreateDirectory(batches);
        Directory.CreateDirectory(area.Archive);
        var staging = Path.Combine(area.Archive, "kept.txt");
        File.WriteAllText(staging, "kept");
        var source = WorkArea.WriteFile(area.Source, "kept.txt", "kept");
        var record = new CleanBatchRecord
        {
            SchemaVersion = 3,
            BatchId = "kept",
            State = "Finished",
            SourceRoot = area.Source,
            ArchiveRoot = area.Archive,
            Items =
            {
                new CleanBatchItemRecord
                {
                    ItemId = "kept",
                    Name = "kept.txt",
                    KindCode = nameof(ItemKind.File),
                    StatusCode = nameof(ItemStatus.Failed),
                    SourcePath = source,
                    ActualTargetPath = Path.Combine(area.Archive, "final.txt"),
                    StagingPath = staging
                }
            }
        };
        File.WriteAllText(Path.Combine(batches, "kept.json"), JsonHelper.Serialize(record));
        File.WriteAllText(Path.Combine(batches, "kept.journal.jsonl"), JsonHelper.Serialize(new JournalLine
        {
            Time = DateTime.Now,
            ItemId = "kept",
            Stage = MoveStages.Acknowledged,
            Source = source,
            Target = record.Items[0].ActualTargetPath,
            Staging = staging,
            Detail = "acknowledged"
        }) + Environment.NewLine);
        return staging;
    }

    private static string SeedLeftover(WorkArea area, string name)
    {
        WorkArea.WriteFile(area.Source, name, "hello");
        var result = area.Execute(area.Preview());
        Assert.True(result.Started, result.BlockReason);
        var record = area.History.LoadBatch(result.BatchFilePath);
        Assert.NotNull(record);
        var item = record!.Items.Single(x => x.Name == name);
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
        return folder;
    }

    private static int Listed(CleanHistoryService history)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var finding in history.InspectRecovery())
            seen.Add(finding.BatchId + "|" + finding.ItemId);
        foreach (var finding in history.InspectResidualDirectories())
            seen.Add(finding.BatchId + "|" + finding.ItemId);
        return seen.Count;
    }

    private static bool Same(string? left, string right)
        => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static void RunMain(Func<FrmMain, string> body)
    {
        using var area = WorkArea.Create();
        WorkArea.WriteFile(area.Source, "a.txt", "a");
        RunSta(() =>
        {
            var root = Path.GetDirectoryName(area.Source)!;
            using (AppRuntime.OverrideForTest(root))
            {
                Directory.CreateDirectory(Path.Combine(root, "Config"));
                File.WriteAllText(Path.Combine(root, "Config", "settings.json"), JsonHelper.Serialize(area.Setting));
                using var form = new FrmMain(new AppLaunchOptions
                {
                    Automation = true,
                    SourceRoot = area.Source,
                    DataDirectory = root
                });
                form.Show();
                Application.DoEvents();
                body(form);
                form.Close();
                Application.DoEvents();
            }
        });
    }

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(180000), "the window test did not finish");
        if (failure != null)
            throw failure;
    }

    private static void PumpUntil(Func<bool> done, int milliseconds)
    {
        var start = Environment.TickCount64;
        while (!done())
        {
            Application.DoEvents();
            if (Environment.TickCount64 - start > milliseconds)
                throw new TimeoutException("the window did not reach the expected state");
            Thread.Sleep(15);
        }
    }

    private static T Find<T>(Control root, string name) where T : Control
    {
        foreach (Control control in Walk(root))
        {
            if (control is T match && (name.Length == 0 ? true : control.Name == name))
                return match;
        }

        throw new InvalidOperationException(typeof(T).Name + " " + name);
    }

    private static IEnumerable<Control> Walk(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls)
        {
            foreach (var nested in Walk(child))
                yield return nested;
        }
    }
}
