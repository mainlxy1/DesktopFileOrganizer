namespace DesktopFileOrganizer.Services;

/// <summary>
/// 后台只保留最新进度。阶段变化单独排队，UI 定时取走，不往界面消息队列投递每一次复制回调。
/// </summary>
public sealed class ProgressMailbox<T> : IProgress<T> where T : class
{
    private readonly object _gate = new();
    private readonly Func<T, string> _stageOf;
    private readonly Queue<T> _stages = new();
    private T? _latest;
    private string _lastStage = string.Empty;
    private int _epoch;

    public ProgressMailbox(Func<T, string> stageOf)
    {
        _stageOf = stageOf;
    }

    public int Epoch => _epoch;

    public int Published { get; private set; }

    public int StageMarks { get; private set; }

    public void Reset()
    {
        lock (_gate)
        {
            _epoch++;
            _stages.Clear();
            _latest = null;
            _lastStage = string.Empty;
            Published = 0;
            StageMarks = 0;
        }
    }

    public void Report(T value) => Publish(value);

    public void Publish(T value)
    {
        var stage = _stageOf(value) ?? string.Empty;
        lock (_gate)
        {
            Published++;
            if (!string.Equals(stage, _lastStage, StringComparison.Ordinal))
            {
                _stages.Enqueue(value);
                _lastStage = stage;
                StageMarks++;
                _latest = null;
                return;
            }

            _latest = value;
        }
    }

    public bool TryTake(int epoch, out T? value)
    {
        lock (_gate)
        {
            if (epoch != _epoch)
            {
                value = null;
                return false;
            }

            if (_stages.Count > 0)
            {
                value = _stages.Dequeue();
                return true;
            }

            if (_latest == null)
            {
                value = null;
                return false;
            }

            value = _latest;
            _latest = null;
            return true;
        }
    }
}
