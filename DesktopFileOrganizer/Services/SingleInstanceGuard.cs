namespace DesktopFileOrganizer.Services;

public sealed class SingleInstanceGuard : IDisposable
{
    public const string DefaultName = @"Local\DesktopFileOrganizer.SingleInstance.v1";

    private readonly Mutex _mutex;
    private bool _released;

    private SingleInstanceGuard(Mutex mutex, bool acquired)
    {
        _mutex = mutex;
        Acquired = acquired;
    }

    public bool Acquired { get; }

    public static SingleInstanceGuard Acquire(string? name = null)
    {
        var mutex = new Mutex(initiallyOwned: false, name ?? DefaultName);
        try
        {
            var acquired = mutex.WaitOne(0);
            return new SingleInstanceGuard(mutex, acquired);
        }
        catch (AbandonedMutexException)
        {
            return new SingleInstanceGuard(mutex, true);
        }
    }

    public void Dispose()
    {
        if (Acquired && !_released)
        {
            _mutex.ReleaseMutex();
            _released = true;
        }

        _mutex.Dispose();
    }
}
