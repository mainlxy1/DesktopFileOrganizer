using System.Text;

namespace DesktopFileOrganizer.Helpers;

public static class AtomicFile
{
    internal static string? HoldPath { get; set; }

    internal static Action? WhileFileOpen { get; set; }

    public static string ReadAllText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        if (WhileFileOpen != null && string.Equals(path, HoldPath, StringComparison.OrdinalIgnoreCase))
            WhileFileOpen();
        return text;
    }

    public static void WriteAllText(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException(L.Get("Phrase.CouldNotResolveTheFileS"));

        Directory.CreateDirectory(directory);
        var temp = path + ".tmp." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (File.Exists(path))
        {
            var backup = path + ".bak";
            File.Replace(temp, path, backup, ignoreMetadataErrors: true);
            return;
        }

        File.Move(temp, path);
    }
}
