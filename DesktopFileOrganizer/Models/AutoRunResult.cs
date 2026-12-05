namespace DesktopFileOrganizer.Models;

public enum AutoRunKind
{
    Success,
    NothingToDo,
    Deferred,
    Skipped,
    Cancelled,
    Partial,
    Failed,
    Busy
}

public readonly record struct AutoRunResult(AutoRunKind Kind, string Detail)
{
    public static AutoRunResult Ok(string detail = "成功") => new(AutoRunKind.Success, detail);

    public static AutoRunResult None(string detail = "无需整理") => new(AutoRunKind.NothingToDo, detail);

    public static AutoRunResult Defer(string detail) => new(AutoRunKind.Deferred, detail);

    public static AutoRunResult Skip(string detail) => new(AutoRunKind.Skipped, detail);

    public static AutoRunResult Cancel(string detail) => new(AutoRunKind.Cancelled, detail);

    public static AutoRunResult Part(string detail) => new(AutoRunKind.Partial, detail);

    public static AutoRunResult Fail(string detail) => new(AutoRunKind.Failed, detail);

    public static AutoRunResult Busy(string detail) => new(AutoRunKind.Busy, detail);
}
