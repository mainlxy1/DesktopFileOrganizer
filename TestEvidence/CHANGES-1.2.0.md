# DesktopFileOrganizer 1.2.0 changes

## Language

- `UiLanguage` is `""` (follow Windows), `en`, or `zh-Hans`. A missing field means follow Windows.
- The UI culture is read before the first window. The file is only read. A missing or unreadable file does not create a configuration.
- `CurrentCulture` stays the Windows locale. Dates in archive folders, batch ids, and summary names use the invariant Gregorian calendar.
- English uses Segoe UI. Simplified Chinese uses Microsoft YaHei UI. The family is resolved once, with the message-box font as the fallback.
- Changing the language shows a notice that it applies after a restart. It does not organize, restart, or edit the whitelist.
- User-visible text is in `Strings.resx` and `Strings.zh-Hans.resx`. Product C# source does not contain Chinese except the 1.1.x tokens in `Models/LegacyHistoryTokens.cs`.

## Archive segments

- A preview stores `CategoryKey` and the resolved `ArchiveSegment`.
- Invalid or duplicate segment names fall back to the ASCII category key.
- The preview signature includes the language and the segment set, so a language change invalidates the preview.
- Existing archive folders are left where they are.

## History

- New batches are schema 3 and keep the 1.1.x status, kind, and category tokens beside the new code fields.
- Readers that only understand the old tokens can still see success and a directory.
- Old batches with Chinese tokens and no code fields remain countable and undoable in both languages.
- An unknown kind is not undoable and is not treated as a file.
- Undo lines use the item id plus `#undo`. They do not overwrite the forward stage, archive path, content hash, or staging path.
- The batch file is replaced after each undo item.
- A history write failure after a successful move leaves that item successful, skips every later item, and does not move them.
- A batch that is still marked running, and is not the active session, is shown as interrupted.

## Other defect fixes

- Copy fallback uses HRESULT `0x80070011` (`HRESULT_FROM_WIN32(ERROR_NOT_SAME_DEVICE)`), not the low 16 bits and not the exception text.
- Progress, filters, recovery, and scheduled-clean results branch on codes.
- Startup lists open journal stages and does not hash. Hashing stays in the recovery view, on a worker thread.
- Undo and the needs-attention check run on a worker. The window awaits that work, so the UI thread keeps processing messages. A content-changed question uses `Invoke` only while the UI thread is free, and Cancel can be clicked. The main window undoes only the newest organize run. The confirmation counts items that can actually be moved back.
- History locks its buttons during undo and refuses a user close, including Esc, until that undo finishes. Closing the main window still cancels the undo. F5 does not reload history during undo, and the attention count is cancelled when undo starts. When the history window is already gone, the scheduler returns to the activity it had before History opened. It is not left on "user prompt".
- Dismiss asks first, then takes the execution gate only for the journal write, and releases the gate afterwards. A new dismiss writes journal detail `dismissed` and stage `Acknowledged`. That includes an undo line whose item id ends in `#undo`: the new line keeps that same id, so a failed undo can leave the list. On that row the desktop path is the original folder and the archive path is the archive folder. A second dismiss says the item is already dismissed. The default list and the history button hide that row. "Show dismissed" shows it again while the original or the temporary copy is still on disk. An older record whose detail is `acknowledged`, or whose detail is empty, stays listed while its leftover folder or temporary copy is still on disk. A leftover folder that is no longer on disk drops out of the list and the count, including when the journal still says the original remains and when "Show dismissed" is on. An interrupted copy that has not reached that point stays listed. A leftover folder that still has files stays until it is dismissed or the folder is removed. A journal or batch file that cannot be read is one "Unreadable record" row, the same row the count uses. Dismiss is disabled for that row. The folder button says "Open history folder" and opens the folder that contains the file.
- The history button and the default Needs attention list use the same rows, deduped by batch and item. The count checks whether the original folder or the temporary copy is still there. It does not hash file contents. Opening the window can still hash an empty leftover folder, and that hash watches the window's cancellation token. Closing History stops the count. With "Show dismissed" on, the window can show more rows than the button.
- Journal readers open with `FileShare.ReadWrite`. Batch readers open with `FileShare.ReadWrite` and `FileShare.Delete`, so a history read does not make undo's file replace fail.
- A partial folder that was archived while the original stayed is labeled "Archived, original remains" (已归档，原件还在), including the history state for that run. A protected item is "Kept" (保留). The scan summary starts with "Scan complete" (扫描完成). The startup notice counts unfinished items. Dismiss names the original on the desktop and the archived copy when those folders are known. Simplified Chinese no longer uses the old words for a manual handling step, a batch, a temporary copy, a leftover folder, a migration, or a full scan.
- Resource names are readable phrases. Sentences are in `L.Format` instead of being joined in code. Both languages use the same placeholder indexes.
- Esc no longer clears the preview. Esc in the search box clears the search text. The list has a Clear list command on its right-click menu. The Scan desktop button has a tooltip. Closing the main window during Undo last organize closes the program after the undo stops, and the toolbar does not show a second Cancel.
- A history write failure while recording an already-open move, or a cancellation, is caught. `Execute` still finishes the batch record instead of leaving the method with the batch stuck in `Running`.
- Names that start with `.dfo-write-probe-` are protected. An undo staging directory created under a source root is hidden and is not deleted.
- A preview fails when the program directory is the source root.
- The window icon is loaded from the embedded `DesktopFileOrganizer.app.ico` resource.

## Publish and removed code

- Profile `SingleFile-win-x64`: Release, `win-x64`, framework-dependent, single file, not trimmed, not ReadyToRun.
- The published program needs the .NET 8 Desktop Runtime x64.
- Removed unused helpers: `IsOwnedStagingFile`, `TryDeleteOwnedStagingFile`, `OpenMigrationStaging`, and `FindOpenMigration`.
- UI exercise code is compiled only in Debug. The same switches exit with code 4 in Release. Isolation switches are unchanged.

## Verification

- `dotnet build` Debug and Release of the product project succeed with warnings treated as errors.
- The test project builds in Debug against that output. This host has no .NET 8 Windows Desktop runtime, so the xUnit process still cannot start here (`Microsoft.WindowsDesktop.App` 8.0.0 is not installed, and that runtime is not published for linux-x64). See `TestEvidence/TEST-REPORT-1.2.0.md`. None of the new tests have been executed on this machine.
- On Windows, `TestEvidence/run-verification.ps1` checks for the .NET 8 SDK and Microsoft.WindowsDesktop.App 8.x x64, builds Debug and Release, runs the tests with `DFO_TEST_CULTURE` set to `en` and then `zh-Hans`, records the commit and the passed, failed, and total counts from each trx file, publishes the single-file program, records the file count and size, starts it with `--probe-instance` and `--probe-bundle`, and writes `TestEvidence/TEST-REPORT-1.2.0.md`. A warning from `dotnet` does not stop the script. The script has not been run on this Linux host. A Debug build whose saved language is empty follows `DFO_TEST_CULTURE`, which child processes inherit. Release does not read that variable.
- `dotnet publish` with `SingleFile-win-x64` writes one file: `DesktopFileOrganizer.exe`, a PE32+ x64 GUI executable. The embedded icon resource name is present in that file. `--probe-instance` checks that the single-file host starts. `--probe-bundle` checks that the zh-Hans string and the embedded icon load from that file. Both run in `SingleFilePublishTest` on Windows, and are skipped when the process is not Windows.
