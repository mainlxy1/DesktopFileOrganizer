using System.Security.Cryptography;
using System.Text;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DesktopFileOrganizer.Tests;

public sealed class CaseRecord
{
    public string Id { get; set; } = string.Empty;
    public bool? Passed { get; set; }
    public string Method { get; set; } = string.Empty;
    public string Expected { get; set; } = string.Empty;
    public string Actual { get; set; } = string.Empty;
}

public static class Evidence
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, CaseRecord> Items = new(StringComparer.OrdinalIgnoreCase);

    static Evidence()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
    }

    public static void Check(string id, string method, string expected, Action body) =>
        Check(id, method, expected, () =>
        {
            body();
            return "与预期一致";
        });

    public static void Check(string id, string method, string expected, Func<string> body)
    {
        try
        {
            Environment.SetEnvironmentVariable("DFO_TEST_MUTATE_BEFORE_DELETE", null);
            Environment.SetEnvironmentVariable("DFO_TEST_COPY_DELAY_MS", null);
            var actual = body();
            Add(id, true, method, expected, string.IsNullOrWhiteSpace(actual) ? "与预期一致" : actual);
        }
        catch (Exception ex)
        {
            Add(id, false, method, expected, ex.GetType().Name + ": " + Flatten(ex));
            throw;
        }
    }

    public static void Note(string id, bool passed, string method, string expected, string actual) =>
        Add(id, passed, method, expected, actual);

    public static void Skip(string id, string method, string expected, string reason) =>
        Add(id, null, method, expected, reason);

    public static void Flush()
    {
        lock (Gate)
        {
            var root = RepoRoot();
            var path = Path.Combine(root, "TestEvidence", "TestReport.md");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var ids = new[]
            {
                "T01","T02","T03","T04","T05","T06","T07","T08","T09","T10","T11","T12","T13","T14","T15","T16","T17","T18","T19","T20",
                "T21","T22","T23","T24","T25","T26","T27","T28","T29","T30","T31","T32","T33","T34","T35","T36","T37","T38","T39","T40",
                "T41","T42","T43","T44","T45","T46","T47","T48","T49","T50","T51","T52","T53",
                "T54","T55","T56","T57","T58","T59","T60","T61","T62","T63","T64","T65","T66","T67","T68","T69","T70",
                "T71","T72","T73","T74","T75","T76","T77","T78","T79","T80","T81","T82","T83","T84","T85","T86","T87","T88","T89","T90",
                "T91","T92","T93","T94","T95","T96","T97","T98","T99","T100","T101","T102","T103","T104","T105","T106","T107","T108","T109",
                "T110","T111","T112","T113","T114","T115","T116","T117","T118","T119","T120","T121","T122","T123","T124","T125","T126","T127",
                "T128","T129","T130","T131","T132","T133","T134","T135","T136","T137","T138","T139",
                "T140","T141","T142","T143","T144","T145","T146","T147","T148",
                "T149","T150","T151","T152","T153","T154","T155",
                "T156","T157","T158","T159","T160","T161","T162","T163","T164","T165",
                "T166","T167","T168","T169","T170","T171","T172","T173","T174","T175",
                "T176","T177","T178","T179","T180","T181","T182","T183",
                "T184","T185","T186","T187","T188","T189","T190","T191","T192"
            };
            var builder = new StringBuilder();
            builder.AppendLine("# DesktopFileOrganizer 1.1.11 测试报告");
            builder.AppendLine();
            builder.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            builder.AppendLine();
            var records = ids.Select(id => Items.TryGetValue(id, out var item) ? item : new CaseRecord { Id = id, Passed = null, Actual = "没有测试记录" }).ToList();
            foreach (var extra in Items.Values.Where(x => !ids.Contains(x.Id, StringComparer.OrdinalIgnoreCase)).OrderBy(x => x.Id))
                records.Add(extra);
            builder.AppendLine("总数：" + records.Count);
            builder.AppendLine("通过：" + records.Count(x => x.Passed == true));
            builder.AppendLine("失败：" + records.Count(x => x.Passed == false));
            builder.AppendLine("未执行：" + records.Count(x => x.Passed == null));
            builder.AppendLine();
            foreach (var item in records)
            {
                var state = item.Passed switch { true => "通过", false => "失败", _ => "未执行" };
                builder.AppendLine("## " + item.Id + " " + state);
                builder.AppendLine("- 测试方式：" + (string.IsNullOrWhiteSpace(item.Method) ? "未记录" : item.Method));
                builder.AppendLine("- 预期结果：" + (string.IsNullOrWhiteSpace(item.Expected) ? "未记录" : item.Expected));
                builder.AppendLine("- 实际结果：" + item.Actual);
                builder.AppendLine("- 是否通过：" + state);
                builder.AppendLine();
            }

            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
        }
    }

    private static void Add(string id, bool? passed, string method, string expected, string actual)
    {
        lock (Gate)
        {
            Items[id] = new CaseRecord { Id = id, Passed = passed, Method = method, Expected = expected, Actual = actual };
            Flush();
        }
    }

    private static string Flatten(Exception ex)
    {
        var messages = new List<string>();
        for (var current = ex; current != null; current = current.InnerException)
            messages.Add(current.Message);
        return string.Join(" | ", messages);
    }

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DesktopFileOrganizer", "DesktopFileOrganizer.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }

        return AppContext.BaseDirectory;
    }

    public static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream));
    }
}
