# Test report for 1.2.0

This host cannot run the Windows test suite. Nothing below is a pass.

## What was built

On 6 December 2026 (Asia/Shanghai), both product configurations and the test project were built with warnings treated as errors and `EnableWindowsTargeting=true`:

- `dotnet build DesktopFileOrganizer/DesktopFileOrganizer.csproj -c Debug` — succeeded, 0 warnings, 0 errors
- `dotnet build DesktopFileOrganizer/DesktopFileOrganizer.csproj -c Release` — succeeded, 0 warnings, 0 errors
- `dotnet build DesktopFileOrganizer.Tests/DesktopFileOrganizer.Tests.csproj -c Debug` — succeeded, 0 warnings, 0 errors

## What was not run

`dotnet test` aborts before any test method runs. The host process exits because `Microsoft.WindowsDesktop.App` 8.0.0 (x64) is not installed under `/home/ubuntu/.dotnet`, and that desktop runtime is not published for `linux-x64`. The message is:

```
You must install or update .NET to run this application.
Framework: 'Microsoft.WindowsDesktop.App', version '8.0.0' (x64)
No frameworks were found.
```

`TestEvidence/run-verification.ps1` is the Windows command. It checks for the .NET 8 SDK and Microsoft.WindowsDesktop.App 8.x x64, builds both configurations, runs the tests twice with `DFO_TEST_CULTURE` set to `en` and `zh-Hans`, records the commit and the passed, failed, and total counts, publishes the single-file program, records the file count and size, starts it with `--probe-instance` and `--probe-bundle`, and writes this report from that run. It has not been run here, so this file is still the Linux result. There are no passed or failed counts and no published-file measurement from a Windows machine.

So these checks have not been executed:

- a failed undo line whose id ends in `#undo` can be dismissed, and a second dismiss says it is already dismissed
- an unreadable journal and an unreadable batch are each one row, and the count matches the list
- dismiss asks before it takes the execution gate
- dismiss writes detail `dismissed`, hides that row from the default list and the history count, and a second dismiss returns already dismissed
- an older acknowledged temporary copy or leftover folder stays listed while the copy or folder is still on disk
- a leftover folder that has been removed is absent from the list and the count, including when dismissed rows are included
- the attention count matches the default list and does not call content hashing
- a journal reader stays open while a journal append succeeds
- a batch reader stays open while `File.Replace` succeeds
- History refuses Close and Esc while undo is running, and a system close restores the previous scheduler activity
- Dismiss is refused while the execution gate is held
- Esc in the search box clears the search text and leaves the preview rows
- Clear list does nothing while a scan is in progress
- a Debug program launched with an empty saved language follows `DFO_TEST_CULTURE`
- an undo row names the desktop as the original folder and the archive as the archive folder
- an unreadable row disables Dismiss and labels the folder button "Open history folder"
- `--probe-bundle` loads the zh-Hans title and the embedded icon from the published file

The older suite has also not been run on this machine.

## Resource check done without the test host

A separate XML comparison of `Strings.resx` and `Strings.zh-Hans.resx` found 784 keys in each file, no key only on one side, and no `{n}` placeholder index that differs. Simplified Chinese has no remaining `人工处理`, `批次`, `临时副本`, `残留`, `迁移`, or `完整扫描`. English values have no `migration`, `residual`, `staging`, `batch`, `full scan`, `acknowledge`, or `check history`. Product C# files have no CJK characters outside `Models/LegacyHistoryTokens.cs`. No resource name is still a `Z` plus ten hex digits. No `L.Get` or `L.Format` call is joined to other text with `+`. No English value starts with a space, `|`, `,`, or `(`. Count sentences that name one item have a singular resource, and those resources are used by the windows that show them.
