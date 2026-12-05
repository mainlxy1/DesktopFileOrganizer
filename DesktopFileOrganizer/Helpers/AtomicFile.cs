using System.Text;

namespace DesktopFileOrganizer.Helpers;

public static class AtomicFile
{
    public static void WriteAllText(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException(L.Get("Zb201251107"));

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
