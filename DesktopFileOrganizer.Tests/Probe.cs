namespace DesktopFileOrganizer.Tests;

public static class Probe
{
    public static FileMoveItem One(PreviewResult preview, string name) => One(preview.Items, name);

    public static FileMoveItem One(ExecuteResult result, string name) => One(result.Items, name);

    public static FileMoveItem One(IEnumerable<FileMoveItem> items, string name)
    {
        return items.Single(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public static void ForceExecutable(FileMoveItem item)
    {
        item.IsSelected = true;
        item.UserConfirmed = true;
        item.Disposition = ProtectionDisposition.Allow;
        item.StatusCode = ItemStatus.PendingMove;
    }

    public static FileMoveItem MovedFile(ExecuteResult result, string name, string content)
    {
        var item = One(result, name);
        Assert.Equal(ItemStatus.Success, item.StatusCode);
        Assert.False(File.Exists(item.SourcePath));
        Assert.True(File.Exists(item.TargetPath));
        Assert.Equal(content, File.ReadAllText(item.TargetPath));
        Assert.True(item.SourceDeleted);
        return item;
    }

    public static void Age(string path, DateTime utc)
    {
        if (File.Exists(path))
        {
            File.SetLastWriteTimeUtc(path, utc);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, utc);
        foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
            Directory.SetLastWriteTimeUtc(dir, utc);
        Directory.SetLastWriteTimeUtc(path, utc);
    }

    public static void Project(string source, string folder, string marker, string content)
    {
        var path = Path.Combine(source, folder, marker);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (marker.StartsWith('.'))
            Directory.CreateDirectory(path);
        else
            File.WriteAllText(path, content);
        WorkArea.WriteFile(Path.Combine(source, folder), "readme.txt", "readme");
    }

    public static Dictionary<string, string> Hashes(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            map[Path.GetRelativePath(root, file)] = Evidence.Sha256(file);
        return map;
    }

    public static List<string> RelativeDirectories(string root)
    {
        return Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
            .Select(x => Path.GetRelativePath(root, x))
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static void Cross(string id, string method, string expected, Func<WorkArea, string> body)
    {
        var area = WorkArea.TryCreateCrossVolume();
        if (area == null)
        {
            Evidence.Skip(id, method, expected, "没有找到与临时来源不同卷的可写固定磁盘，真实跨卷测试未执行");
            return;
        }

        using (area)
        {
            Evidence.Check(id, method, expected, () =>
            {
                Assert.False(string.Equals(area.SourceVolume, area.TargetVolume, StringComparison.OrdinalIgnoreCase));
                return "来源卷 " + area.SourceVolume + "，目标卷 " + area.TargetVolume + "。" + body(area);
            });
        }
    }
}

public sealed class ListProgress : IProgress<MoveProgressInfo>
{
    public List<MoveProgressInfo> Items { get; } = new();

    public void Report(MoveProgressInfo value) => Items.Add(value);
}
