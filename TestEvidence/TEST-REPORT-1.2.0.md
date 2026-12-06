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

So the new checks have not been executed:

- an acknowledged temporary copy stays in the recovery list while the copy is still on disk, and drops out only after that copy is gone
- a leftover folder whose record was marked acknowledged still appears in the leftover-folder list
- undo of a changed archived file runs on an STA thread, asks once, and skips when the answer is no
- the journal reader source uses `FileShare.ReadWrite` and does not call `File.ReadLines`

The older suite, including the Windows UI tests, has also not been run on this machine.

## Resource check done without the test host

A separate XML comparison of `Strings.resx` and `Strings.zh-Hans.resx` found 848 keys in each file, no key only on one side, and no `{n}` placeholder index that differs. Product C# files have no CJK characters outside `Models/LegacyHistoryTokens.cs`.
