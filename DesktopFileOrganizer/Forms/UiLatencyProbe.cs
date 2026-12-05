namespace DesktopFileOrganizer.Forms;

public static class UiLatencyProbe
{
    public static void Attach(Form form)
    {
        var file = Environment.GetEnvironmentVariable("DFO_UI_HEARTBEAT_FILE");
        if (!string.Equals(Environment.GetEnvironmentVariable("DFO_UI_HEARTBEAT"), "1", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(file))
            return;

        var samples = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        var gate = new object();
        var last = Environment.TickCount64;
        var phaseFile = Environment.GetEnvironmentVariable("DFO_UI_HEARTBEAT_PHASE");
        var timer = new System.Windows.Forms.Timer { Interval = 100 };
        timer.Tick += (_, _) =>
        {
            var now = Environment.TickCount64;
            var delay = now - last - timer.Interval;
            last = now;
            if (delay < 0)
                delay = 0;
            var phase = ReadPhase(phaseFile);
            lock (gate)
            {
                if (!samples.TryGetValue(phase, out var list))
                {
                    list = new List<double>();
                    samples[phase] = list;
                }

                list.Add(delay);
            }
        };
        form.FormClosed += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            Dictionary<string, double[]> copy;
            lock (gate)
                copy = samples.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
            Write(file, copy);
        };
        if (form.IsHandleCreated)
            timer.Start();
        else
            form.HandleCreated += (_, _) => timer.Start();
    }

    public static string Summarize(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0)
            return "样本 0";
        var ordered = samples.OrderBy(x => x).ToArray();
        var index = Math.Clamp((int)Math.Ceiling(ordered.Length * 0.95) - 1, 0, ordered.Length - 1);
        return "样本 " + ordered.Length + " P95 " + ordered[index].ToString("0.0") + " ms 最大 " + ordered[^1].ToString("0.0") + " ms";
    }

    private static string ReadPhase(string? file)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
            return "全部";
        try
        {
            var text = File.ReadAllText(file).Trim();
            return string.IsNullOrWhiteSpace(text) ? "全部" : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "全部";
        }
    }

    private static void Write(string file, Dictionary<string, double[]> samples)
    {
        try
        {
            var parent = Path.GetDirectoryName(file);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);
            var lines = samples.Select(pair => pair.Key + " " + Summarize(pair.Value));
            File.WriteAllText(file, string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex.Message;
        }
    }
}
