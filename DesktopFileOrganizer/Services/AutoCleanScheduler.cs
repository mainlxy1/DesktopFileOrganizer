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
/// 自动整理使用单一活动状态。查看预览只在一段空闲时间内延期，不会一直挡住后续任务。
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

    public string Status { get; private set; } = "自动整理未启用";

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
            return "自动整理未启用";
        if (IsPaused)
            return string.IsNullOrWhiteSpace(Status) ? "自动整理已暂停" : Status;
        if (Activity == AppActivity.ViewingPreview)
        {
            var left = PreviewGraceSecondsLeft();
            var next = NextRun.HasValue ? NextRun.Value.ToString("yyyy-MM-dd HH:mm") : "待安排";
            return "正在查看预览，自动整理将在空闲 " + left + " 秒后继续。下次：" + next;
        }

        if (Activity == AppActivity.UserPrompt)
            return "正在等待确认，自动整理已暂停";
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
        Update(saved ? "已恢复自动整理" : "已恢复自动整理。调度状态保存失败");
    }

    public void PauseByUser(string reason)
    {
        Pause(string.IsNullOrWhiteSpace(reason) ? "用户已暂停自动整理" : reason);
    }

    public async Task<string> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
            return Update("已跳过自动整理：已有整理任务");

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
            return Update("测试模式不执行自动整理");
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
                return Update("已跳过自动整理：正在查看预览，剩余空闲 " + Math.Max(0, (int)Math.Ceiling(left.TotalSeconds)) + " 秒。下次：" + next);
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
            return Update("已跳过自动整理：正在编辑设置");
        if (Activity == AppActivity.UserPrompt)
            return Update("已跳过自动整理：正在等待确认");
        if (Activity is AppActivity.Scanning or AppActivity.ManualClean or AppActivity.AutoClean or AppActivity.RecoveryOrUndo)
            return Update("已跳过自动整理：已有整理任务");
        if (_stateCorrupt)
            return Update(string.IsNullOrWhiteSpace(_state.PauseReason) ? "调度状态文件损坏，自动整理保持暂停" : _state.PauseReason);
        if (_state.Paused)
            return Update(string.IsNullOrWhiteSpace(_state.PauseReason) ? "自动整理已暂停" : _state.PauseReason);

        var load = _settings.Load();
        AutoCleanEnabled = load.Setting.EnableAutoClean;
        if (load.IsCorrupt)
        {
            Pause("配置文件损坏，自动整理已暂停");
            return Status;
        }

        if (!load.Setting.EnableAutoClean)
            return Update("自动整理未启用");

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
            return Record(AutoRunResult.Cancel("已取消"));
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
            Pause("自动整理连续失败已暂停：" + outcome.Detail);
            return saved ? Status : Update(Status + "。调度状态保存失败");
        }

        var text = outcome.Kind switch
        {
            AutoRunKind.Success => "上一次自动整理：" + (LastRun.HasValue ? LastRun.Value.ToString("yyyy-MM-dd HH:mm:ss") : outcome.Detail),
            AutoRunKind.NothingToDo => "无需整理",
            AutoRunKind.Partial => "自动整理部分完成：" + outcome.Detail,
            AutoRunKind.Failed => "自动整理失败：" + outcome.Detail,
            AutoRunKind.Cancelled => string.IsNullOrWhiteSpace(outcome.Detail) || outcome.Detail == "自动整理已取消"
                ? "自动整理已取消"
                : "自动整理已取消：" + outcome.Detail,
            AutoRunKind.Busy => "已跳过自动整理：" + outcome.Detail,
            AutoRunKind.Skipped => outcome.Detail,
            AutoRunKind.Deferred => outcome.Detail,
            _ => outcome.Detail
        };
        if (!saved)
        {
            _state.Paused = true;
            _state.PauseReason = "调度状态保存失败，自动整理已暂停";
            Activity = AppActivity.AutoPaused;
            StopTimer();
            NextRun = null;
            text += "。调度状态保存失败，自动整理已暂停";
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
                ? "测试模式不执行自动整理"
                : _stateCorrupt || _state.Paused
                    ? (string.IsNullOrWhiteSpace(_state.PauseReason) ? "自动整理已暂停" : _state.PauseReason)
                    : load.IsCorrupt ? "配置文件损坏，自动整理已暂停" : "自动整理未启用";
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
        Update("自动整理已启用，下次：" + NextRun.Value.ToString("yyyy-MM-dd HH:mm"));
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
        Update(saved ? status : status + "。调度状态保存失败");
    }

    private void LoadState()
    {
        if (!File.Exists(_statePath))
            return;

        try
        {
            var state = JsonHelper.Deserialize<SchedulerState>(File.ReadAllText(_statePath));
            if (state == null)
                throw new System.Text.Json.JsonException("调度状态为空");
            _state = state;
            LastRun = state.LastSuccess ?? state.LastAttempt;
            if (state.Paused)
            {
                Activity = AppActivity.AutoPaused;
                Status = string.IsNullOrWhiteSpace(state.PauseReason) ? "自动整理已暂停" : state.PauseReason;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _stateCorrupt = true;
            _state.Paused = true;
            _state.PauseReason = "调度状态文件损坏，自动整理保持暂停";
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
            Status = "调度状态保存失败：" + ex.Message;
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
