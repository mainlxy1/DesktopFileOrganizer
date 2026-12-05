namespace DesktopFileOrganizer.Services;

public static class InstanceSignal
{
    public static string Name(string? mutexName)
    {
        var suffix = string.IsNullOrWhiteSpace(mutexName) ? SingleInstanceGuard.DefaultName : mutexName;
        return @"Local\Dfo.Show." + suffix.Replace('\\', '.');
    }

    public static EventWaitHandle Create(string? mutexName)
    {
        return new EventWaitHandle(false, EventResetMode.AutoReset, Name(mutexName));
    }

    public static bool Signal(string? mutexName)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(Name(mutexName));
            handle.Set();
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }
}
