# Upgrade to 1.2.0

1.2.0 keeps the 1.1.11 move, copy, verify, and commit pipeline. It adds an English and Simplified Chinese interface, makes history readable without depending on display text, and publishes as one framework-dependent executable.

## Language

Settings has a language choice: System default, English, or Simplified Chinese. An empty setting follows Windows: a `zh-*` UI language selects Simplified Chinese, and every other language selects English. Saving the setting does not organize files, does not change the whitelist, and does not restart the program. The new language is used the next time the program starts.

A newly created configuration takes its default whitelist names from the active language. A whitelist that is already saved is never rewritten.

## Archive folders

New files go to `archive\yyyy-MM-dd\<segment>\<name>`. The date folder uses the Gregorian calendar. The segment name comes from the language that was active when the preview was built. English uses ASCII names such as `Documents` and `Folders`. Simplified Chinese uses the same names 1.1.11 wrote.

Existing archive folders are not renamed, merged, or moved. Undo and recovery keep using the stored target path. They do not infer a category from the folder name.

## History

New batches are schema 3. Each item stores status, kind, and category codes, and still stores the 1.1.x text tokens so an older build can read the same file. Schema 2 batches are still accepted. Counts, undo, and residual inspection use the codes, or the old tokens when the codes are absent. An unknown status or kind is not treated as a file and is not an undo candidate.

Undo journal lines are stored separately from the forward record. The archive path recorded for a successful move stays in place if an undo attempt stops early. The batch file is written after each undo item.

## Publish

The single-file build is framework-dependent. It needs the .NET 8 Desktop Runtime, x64. It is not self-contained, not trimmed, and not ReadyToRun.

```text
dotnet publish DesktopFileOrganizer/DesktopFileOrganizer.csproj -p:PublishProfile=SingleFile-win-x64
```

The output is `DesktopFileOrganizer\bin\Publish\v1.2.0-single\DesktopFileOrganizer.exe`.

This upgrade does not change the desktop shortcut or the startup entry. Those stay a manual decision. Live configuration, history, and logs remain in `%LOCALAPPDATA%\DesktopFileOrganizer\`.

## Removed code

`SafeMoveService.IsOwnedStagingFile`, `SafeMoveService.TryDeleteOwnedStagingFile`, `CleanHistoryService.OpenMigrationStaging`, and `CleanHistoryService.FindOpenMigration` had no callers and were removed. Residual inspection and the refusal to delete leftover directories are unchanged.
