using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public sealed class CleanOperationGate
{
    private int _owner;

    public bool TryEnter(CleanTrigger trigger)
    {
        var value = trigger == CleanTrigger.Manual ? 1 : 2;
        return Interlocked.CompareExchange(ref _owner, value, 0) == 0;
    }

    public void Exit() => Interlocked.Exchange(ref _owner, 0);
}

public sealed class CleanExecutionHost
{
    private readonly CleanOperationGate _gate = new();

    public bool IsRunning { get; private set; }

    public CleanTrigger? Current { get; private set; }

    public bool TryBegin(CleanTrigger trigger)
    {
        if (!_gate.TryEnter(trigger))
            return false;

        IsRunning = true;
        Current = trigger;
        return true;
    }

    public void End()
    {
        IsRunning = false;
        Current = null;
        _gate.Exit();
    }
}
