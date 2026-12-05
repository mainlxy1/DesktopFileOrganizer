using System.Security.Cryptography;
using System.Text;

namespace DesktopFileOrganizer.Helpers;

public static class ContentHasher
{
    public const long FullHashLimit = 8L * 1024 * 1024;

    public static string Sha256File(string path, CancellationToken cancellationToken = default)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[1024 * 128];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sha.AppendData(buffer.AsSpan(0, read));
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    public static string PreviewFingerprint(string path, CancellationToken cancellationToken = default)
    {
        var length = new FileInfo(path).Length;
        if (length <= FullHashLimit)
            return Sha256File(path, cancellationToken);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[65536];
        var read = stream.Read(buffer, 0, buffer.Length);
        if (read > 0)
            sha.AppendData(buffer.AsSpan(0, read));

        if (length > buffer.Length)
        {
            stream.Seek(-buffer.Length, SeekOrigin.End);
            read = stream.Read(buffer, 0, buffer.Length);
            if (read > 0)
                sha.AppendData(buffer.AsSpan(0, read));
        }

        sha.AppendData(Encoding.UTF8.GetBytes(length.ToString()));
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    public static string Sha256Text(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash);
    }
}
