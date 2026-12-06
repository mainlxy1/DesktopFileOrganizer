using Microsoft.Win32;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

/// <summary>
/// 
/// </summary>
public class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "DesktopFileOrganizer";
    private readonly string _executablePath;
    private readonly string _runKeyPath;

    public AutoStartService(string? executablePath = null, string? runKeyPath = null)
    {
        _executablePath = string.IsNullOrWhiteSpace(executablePath)
            ? Application.ExecutablePath
            : executablePath;
        _runKeyPath = string.IsNullOrWhiteSpace(runKeyPath) ? RunKeyPath : runKeyPath;
    }

    public string ExecutablePath => _executablePath;

    public AutoStartStatus GetStatus()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: false);
            var value = key?.GetValue(AppName) as string;
            if (string.IsNullOrWhiteSpace(value))
                return new AutoStartStatus { State = AutoStartState.Disabled };

            var registryPath = NormalizeRegistryPath(value);
            var currentPath = NormalizeRegistryPath(_executablePath);
            if (!string.Equals(registryPath, currentPath, StringComparison.OrdinalIgnoreCase))
            {
                return new AutoStartStatus
                {
                    State = AutoStartState.PathMismatch,
                    RegistryPath = registryPath
                };
            }

            return new AutoStartStatus { State = AutoStartState.Enabled, RegistryPath = registryPath };
        }
        catch (Exception ex)
        {
            return new AutoStartStatus { State = AutoStartState.ReadFailed, Error = ex.Message };
        }
    }

    public void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true);
            if (key == null)
                throw new InvalidOperationException(L.Get("Phrase.CouldNotOpenTheStartupRegistry"));

            if (enabled)
                key.SetValue(AppName, QuotePath(_executablePath));
            else if (key.GetValue(AppName) != null)
                key.DeleteValue(AppName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(L.Format("Phrase.CouldNotSetRunAtStartup", ex.Message), ex);
        }
    }

    internal static string NormalizeRegistryPath(string? registryValue)
    {
        if (string.IsNullOrWhiteSpace(registryValue))
            return string.Empty;

        var trimmed = registryValue.Trim();
        if (trimmed.Length >= 2 && trimmed.StartsWith('"') && trimmed.EndsWith('"'))
            trimmed = trimmed[1..^1];

        return trimmed.Trim();
    }

    private static string QuotePath(string path) => "\"" + path.Trim().Trim('"') + "\"";
}
