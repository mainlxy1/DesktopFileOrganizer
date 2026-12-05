using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public sealed class SchedulerState
{
    public DateTime? LastAttempt { get; set; }

    public DateTime? LastSuccess { get; set; }

    public DateTime? NextPlanned { get; set; }

    public int ConsecutiveFailures { get; set; }

    public string PauseReason { get; set; } = string.Empty;

    public bool Paused { get; set; }

    public string LastResult { get; set; } = string.Empty;
}

/// <summary>
/// 
/// </summary>
public sealed class AutoCleanScheduler : IDisposable
{
    private readonly SettingService _settings;
    private readonly Func<AppSetting, CancellationToken, Task<AutoRunResult>> _execute;
    private readonly SynchronizationContext? _ui;
    private readonly string _statePath;
    private readonly object _gate = new();
    private System.Threading.Timer? _timer;
    private int _ticking;
    private int _running;
    private CancellationTokenSource? _runCts;
    private bool _disposed;
    private SchedulerState _state = new();
    private bool _stateCorrupt;
    private bool _skipFullRearm;
    private DateTime _lastInteraction;
    private long _interactionTick;

    public AutoCleanScheduler(SettingService settings, Func<AppSetting, CancellationToken, Task<AutoRunResult>> execute, SynchronizationContext? ui = null, string? statePath = null)
    {
        _settings = settings;
        _execute = execute;
        _ui = ui;
        var configDirectory = Path.GetDirectoryName(settings.ConfigFilePath);
        _statePath = string.IsNullOrWhiteSpace(statePath)
            ? Path.Combine(string.IsNullOrWhiteSpace(configDirectory) ? Path.GetTempPath() : configDirectory, "scheduler-state.json")
            : statePath;
        LoadState();
        LastInteraction = DateTime.Now;
    }

    public AppActivity Activity { get; private set; } = AppActivity.Idle;

    public TimeSpan PreviewGrace { get; set; } = TimeSpan.FromMinutes(2);

    public bool AutoCleanEnabled { get; private set; }

    public DateTime LastInteraction
    {
        get => _lastInteraction;
        set
        {
            _lastInteraction = value;
            var delta = (long)Math.Round((DateTime.Now - value).TotalMilliseconds);
            _interactionTick = Environment.TickCount64 - delta;
        }
    }

    public int PreviewGraceSecondsLeft()
    {
        var left = PreviewGrace.TotalMilliseconds - (Environment.TickCount64 - _interactionTick);
        return left <= 0 ? 0 : (int)Math.Ceiling(left / 1000d);
    }

    public bool PreviewGraceActive()
    {
        return Activity == AppActivity.ViewingPreview && Environment.TickCount64 - _interactionTick < PreviewGrace.TotalMilliseconds;
    }

    public Action? OnPreviewExpired { get; set; }

    public bool ManualPreviewActive
    {
        get => Activity == AppActivity.ViewingPreview;
        set
        {
            if (value)
                SetActivity(AppActivity.ViewingPreview);
            else if (Activity == AppActivity.ViewingPreview)
                SetActivity(AppActivity.Idle);
        }
    }

    public bool SettingsEditing
    {
        get => Activity == AppActivity.EditingSettings;
        set
        {
            if (value)
                SetActivity(AppActivity.EditingSettings);
            else if (Activity == AppActivity.EditingSettings)
                SetActivity(AppActivity.Idle);
        }
    }

    public bool OperationBusy
    {
        get => Activity is AppActivity.ManualClean or AppActivity.AutoClean or AppActivity.Scanning or AppActivity.RecoveryOrUndo;
        set
        {
            if (value)
                SetActivity(AppActivity.ManualClean);
            else if (Activity is AppActivity.ManualClean or AppActivity.AutoClean or AppActivity.Scanning or AppActivity.RecoveryOrUndo)
                SetActivity(AppActivity.Idle);
        }
    }

    public bool Suppress { get; set; }

    public DateTime? NextRun { get; private set; }

    public DateTime? LastRun { get; private set; }

    public string Status { get; private set; } = L.Get("Z14ba4e460e");

    public string StateFilePath => _statePath;

    public bool IsPaused => _state.Paused || _stateCorrupt;

    public event Action? StatusChanged;

    public void SetActivity(AppActivity activity)
    {
        Activity = activity;
    }

    public string HoldText()
    {
        if (!AutoCleanEnabled)
            return L.Get("Z14ba4e460e");
        if (IsPaused)
            return string.IsNullOrWhiteSpace(Status) ? L.Get("Zda8084248c") : Status;
        if (Activity == AppActivity.ViewingPreview)
        {
            var left = PreviewGraceSecondsLeft();
            var next = NextRun.HasValue ? NextRun.Value.ToString("yyyy-MM-dd HH:mm") : L.Get("Ze556e111fb");
            return L.Get("Z28c9a05def") + left + L.Get("Z0d2692c8e2") + next;
        }

        if (Activity == AppActivity.UserPrompt)
            return L.Get("Zad6856f102");
        return Status;
    }

    public void NoteInteraction()
    {
        LastInteraction = DateTime.Now;
    }

    public void ApplySavedSettings()
    {
        var load = _settings.Load();
        AutoCleanEnabled = load.Setting.EnableAutoClean;
        if (load.Setting.PreviewGraceSeconds > 0)
            PreviewGrace = TimeSpan.FromSeconds(Math.Clamp(load.Setting.PreviewGraceSeconds, 15, 3600));
        RestartTimer(load, runNow: false);
    }

    public void Resume()
    {
        _state.Paused = false;
        _state.ConsecutiveFailures = 0;
        _state.PauseReason = string.Empty;
        _stateCorrupt = false;
        if (Activity == AppActivity.AutoPaused)
            Activity = AppActivity.Idle;
        var saved = SaveState();
        ApplySavedSettings();
        Update(saved ? L.Get("Z8276b691fb") : L.Get("Z1c979fe1b3"));
    }

    public void PauseByUser(string reason)
    {
        Pause(string.IsNullOrWhiteSpace(reason) ? L.Get("Z90307f2610") : reason);
    }

    public async Task<string> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
            return Update(L.Get("Zce184f512f"));

        try
        {
            return await RunCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private async Task<string> RunCoreAsync(CancellationToken cancellationToken)
    {
        if (Suppress)
            return Update(L.Get("Z264cdd234a"));
        if (Activity == AppActivity.ViewingPreview)
        {
            var leftMs = PreviewGrace.TotalMilliseconds - (Environment.TickCount64 - _interactionTick);
            if (leftMs > 0)
            {
                var left = TimeSpan.FromMilliseconds(leftMs);
                NextRun = DateTime.Now.Add(left);
                _skipFullRearm = true;
                Arm(left);
                var next = NextRun.Value.ToString("yyyy-MM-dd HH:mm:ss");
                return Update(L.Get("Z2b4413d596") + Math.Max(0, (int)Math.Ceiling(left.TotalSeconds)) + L.Get("Zdb037560a1") + next);
            }
            Activity = AppActivity.Idle;
            try
            {
                OnPreviewExpired?.Invoke();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                _ = ex.Message;
            }
        }

        if (Activity == AppActivity.EditingSettings)
            return Update(L.Get("Z22342d6634"));
        if (Activity == AppActivity.UserPrompt)
            return Update(L.Get("Z40efd91028"));
        if (Activity is AppActivity.Scanning or AppActivity.ManualClean or AppActivity.AutoClean or AppActivity.RecoveryOrUndo)
            return Update(L.Get("Zce184f512f"));
        if (_stateCorrupt)
            return Update(string.IsNullOrWhiteSpace(_state.PauseReason) ? L.Get("Zce7b4f1d0a") : _state.PauseReason);
        if (_state.Paused)
            return Update(string.IsNullOrWhiteSpace(_state.PauseReason) ? L.Get("Zda8084248c") : _state.PauseReason);

        var load = _settings.Load();
        AutoCleanEnabled = load.Setting.EnableAutoClean;
        if (load.IsCorrupt)
        {
            Pause(L.Get("Z037181be93"));
            return Status;
        }

        if (!load.Setting.EnableAutoClean)
            return Update(L.Get("Z14ba4e460e"));

        _state.LastAttempt = DateTime.Now;
        Activity = AppActivity.AutoClean;
        _runCts?.Dispose();
        _runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var outcome = await _execute(load.Setting.Clone(), _runCts.Token).ConfigureAwait(false);
            return Record(outcome);
        }
        catch (OperationCanceledException)
        {
            return Record(AutoRunResult.Cancel(L.Get("Za5ffdc95ee")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return Record(AutoRunResult.Fail(ex.Message));
        }
    }

    private string Record(AutoRunResult outcome)
    {
        Activity = AppActivity.Idle;
        _state.LastResult = outcome.Detail;
        var failure = outcome.Kind is AutoRunKind.Failed or AutoRunKind.Partial;
        if (outcome.Kind == AutoRunKind.Success)
        {
            _state.ConsecutiveFailures = 0;
            _state.LastSuccess = DateTime.Now;
            LastRun = _state.LastSuccess;
        }
        else if (failure)
        {
            _state.ConsecutiveFailures++;
            LastRun = DateTime.Now;
        }

        var saved = SaveState();
        if (failure && _state.ConsecutiveFailures >= 3)
        {
            Pause(L.Get("Za004467361") + outcome.Detail);
            return saved ? Status : Update(Status + L.Get("Zc41e35c6f3"));
        }

        var text = outcome.Kind switch
        {
            AutoRunKind.Success => L.Get("Z129c23162a") + (LastRun.HasValue ? LastRun.Value.ToString("yyyy-MM-dd HH:mm:ss") : outcome.Detail),
            AutoRunKind.NothingToDo => L.Get("Z230631f205"),
            AutoRunKind.Partial => L.Get("Zdedc6692d2") + outcome.Detail,
            AutoRunKind.Failed => L.Get("Z0891015276") + outcome.Detail,
            AutoRunKind.Cancelled => string.IsNullOrWhiteSpace(outcome.Detail)
                ? L.Get("Auto.Cancelled")
                : L.Format("Auto.CancelledDetail", outcome.Detail),
            AutoRunKind.Busy => L.Get("Zedf904824b") + outcome.Detail,
            AutoRunKind.Skipped => outcome.Detail,
            AutoRunKind.Deferred => outcome.Detail,
            _ => outcome.Detail
        };
        if (!saved)
        {
            _state.Paused = true;
            _state.PauseReason = L.Get("Z58157f59a5");
            Activity = AppActivity.AutoPaused;
            StopTimer();
            NextRun = null;
            text += L.Get("Zcac368d37d");
        }
        return Update(text);
    }

    public void CancelCurrent()
    {
        try
        {
            _runCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            _ = string.Empty;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
        _runCts?.Dispose();
        _runCts = null;
    }

    private void RestartTimer(SettingLoadResult load, bool runNow)
    {
        NextRun = null;
        AutoCleanEnabled = load.Setting.EnableAutoClean;
        if (Suppress || _state.Paused || _stateCorrupt || load.IsCorrupt || !load.Setting.EnableAutoClean)
        {
            StopTimer();
            var reason = Suppress
                ? L.Get("Z264cdd234a")
                : _stateCorrupt || _state.Paused
                    ? (string.IsNullOrWhiteSpace(_state.PauseReason) ? L.Get("Zda8084248c") : _state.PauseReason)
                    : load.IsCorrupt ? L.Get("Z037181be93") : L.Get("Z14ba4e460e");
            Update(reason);
            return;
        }

        var minutes = Math.Clamp(load.Setting.AutoCleanIntervalMinutes, 1, 1440);
        var interval = TimeSpan.FromMinutes(minutes);
        if (runNow)
            NextRun = DateTime.Now;
        else if (_state.NextPlanned.HasValue && _state.NextPlanned.Value > DateTime.Now.AddSeconds(5))
            NextRun = _state.NextPlanned;
        else
            NextRun = DateTime.Now.Add(interval);

        _state.NextPlanned = NextRun;
        if (!SaveState())
        {
            Update(Status);
            return;
        }

        var due = NextRun.Value - DateTime.Now;
        if (due < TimeSpan.Zero)
            due = TimeSpan.Zero;
        Arm(due);
        Update(L.Get("Zb62a6442e8") + NextRun.Value.ToString("yyyy-MM-dd HH:mm"));
    }

    private void Arm(TimeSpan due)
    {
        if (_timer == null)
            _timer = new System.Threading.Timer(_ => Tick(), null, due, Timeout.InfiniteTimeSpan);
        else
            _timer.Change(due, Timeout.InfiniteTimeSpan);
    }

    private void StopTimer()
    {
        _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _ticking, 1) == 1)
            return;

        _ = TickAsync();
    }

    private async Task TickAsync()
    {
        try
        {
            await RunOnceAsync().ConfigureAwait(false);
        }
        finally
        {
            var skip = _skipFullRearm;
            _skipFullRearm = false;
            Interlocked.Exchange(ref _ticking, 0);
            if (!_disposed && !_state.Paused && !_stateCorrupt && !skip)
            {
                var load = _settings.Load();
                RestartTimer(load, runNow: false);
            }
        }
    }

    private void Pause(string status)
    {
        _state.Paused = true;
        _state.PauseReason = status;
        Activity = AppActivity.AutoPaused;
        StopTimer();
        NextRun = null;
        _state.NextPlanned = null;
        var saved = SaveState();
        Update(saved ? status : status + L.Get("Zc41e35c6f3"));
    }

    private void LoadState()
    {
        if (!File.Exists(_statePath))
            return;

        try
        {
            var state = JsonHelper.Deserialize<SchedulerState>(File.ReadAllText(_statePath));
            if (state == null)
                throw new System.Text.Json.JsonException(L.Get("Z397105ffab"));
            _state = state;
            LastRun = state.LastSuccess ?? state.LastAttempt;
            if (state.Paused)
            {
                Activity = AppActivity.AutoPaused;
                Status = string.IsNullOrWhiteSpace(state.PauseReason) ? L.Get("Zda8084248c") : state.PauseReason;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _stateCorrupt = true;
            _state.Paused = true;
            _state.PauseReason = L.Get("Zce7b4f1d0a");
            Activity = AppActivity.AutoPaused;
            Status = _state.PauseReason;
            _ = ex.Message;
        }
    }

    private bool SaveState()
    {
        try
        {
            AtomicFile.WriteAllText(_statePath, JsonHelper.Serialize(_state));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = L.Get("Z7cf3456812") + ex.Message;
            if (_ui != null)
                _ui.Post(_ => StatusChanged?.Invoke(), null);
            else
                StatusChanged?.Invoke();
            return false;
        }
    }

    private string Update(string status)
    {
        Status = status;
        if (_ui != null)
            _ui.Post(_ => StatusChanged?.Invoke(), null);
        else
            StatusChanged?.Invoke();
        return status;
    }
}
