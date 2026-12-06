using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DesktopFileOrganizer.Helpers;

public enum StreamInspection
{
    None,
    ZoneOnly,
    Other,
    Unreadable,
    NotSupported
}

public enum LockedDeleteResult
{
    Deleted,
    Ready,
    ContentChanged,
    Unavailable
}

public static class CleanupCodes
{
    public const string EmptyDirectoryRemaining = "EmptyDirectoryRemaining";
    public const string SourceDirectoryBusy = "SourceDirectoryBusy";
    public const string SourceAccessDenied = "SourceAccessDenied";
    public const string DestinationMetadataChanged = "DestinationMetadataChanged";
    public const string DirectoryStreamUnknown = "DirectoryStreamUnknown";
    public const string SourceIdentityChanged = "SourceIdentityChanged";
    public const string NewContentDetected = "NewContentDetected";
    public const string DeletePending = "DeletePending";
    public const string UnknownCleanupFailure = "UnknownCleanupFailure";
}

public enum CleanupSide
{
    None,
    Source,
    Destination
}

public readonly record struct CleanupFailure(
    string Code,
    string Text,
    string Stage,
    CleanupSide Side,
    string Relative,
    int Win32,
    int NtStatus,
    long ReturnedLength)
{
    public string Format()
        => Code + " | stage=" + Stage + " | " + Side + " | " + Relative + " | win32=" + Win32 + " | nt=0x" + NtStatus.ToString("X8") + " | len=" + ReturnedLength + " | " + Text;
}

public readonly record struct StreamQueryResult(
    int NtStatus,
    long ReturnedLength,
    string ObjectKind,
    string Reason,
    bool Readable,
    IReadOnlyList<string> Names);

public static class DeleteDiagnosis
{
    [ThreadStatic]
    private static CleanupFailure? _current;

    public static void Clear() => _current = null;

    public static void Set(string text) => Set(Map(text), text, "source-cleanup", CleanupSide.None, string.Empty, 0);

    public static void Set(string code, string text, string stage, CleanupSide side, string relative, int win32, int ntStatus = 0, long length = -1)
        => _current = new CleanupFailure(
            string.IsNullOrWhiteSpace(code) ? Map(text) : code,
            string.IsNullOrWhiteSpace(text) ? L.Get("Cleanup.Unrecorded") : text,
            stage ?? string.Empty,
            side,
            relative ?? string.Empty,
            win32,
            ntStatus,
            length);

    public static CleanupFailure Peek()
        => _current ?? new CleanupFailure(CleanupCodes.UnknownCleanupFailure, L.Get("Cleanup.Unrecorded"), "source-cleanup", CleanupSide.None, string.Empty, 0, 0, -1);

    public static CleanupFailure Consume()
    {
        var value = Peek();
        _current = null;
        return value;
    }

    public static string Map(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return CleanupCodes.UnknownCleanupFailure;
        if (HasWin32(text, 32) || HasWin32(text, 33))
            return CleanupCodes.SourceDirectoryBusy;
        if (HasWin32(text, 5))
            return CleanupCodes.SourceAccessDenied;
        if (HasWin32(text, 303))
            return CleanupCodes.DeletePending;
        if (HasWin32(text, 145))
            return CleanupCodes.NewContentDetected;
        if (HasWin32(text, 2) || HasWin32(text, 3))
            return CleanupCodes.SourceIdentityChanged;
        return CleanupCodes.UnknownCleanupFailure;
    }

    private static bool HasWin32(string text, int code)
        => text.Contains("win32=" + code, StringComparison.Ordinal);
}

public static class NativeFileSystem
{
    private const uint GenericRead = 0x80000000;
    private const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const int SeFileObject = 1;
    private const int DaclSecurityInformation = 0x4;
    private const int ProtectedDaclSecurityInformation = unchecked((int)0x80000000);
    private const ushort SeDaclProtected = 0x1000;
    private const byte InheritedAce = 0x10;
    private const int AclSizeInformationClass = 2;
    private const uint DeleteAccess = 0x00010000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagSequentialScan = 0x08000000;
    private const uint LockfileExclusive = 0x2;
    private const uint LockfileFailImmediately = 0x1;
    private const uint ReparseAttribute = 0x400;
    private const int FileDispositionInfoClass = 4;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    public static string? TryGetFinalPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (File.Exists(full) || Directory.Exists(full))
                return QueryFinal(full);

            var pending = new List<string>();
            var current = full;
            while (true)
            {
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    return null;

                pending.Add(Path.GetFileName(current));
                if (Directory.Exists(parent))
                {
                    var finalParent = QueryFinal(parent);
                    if (string.IsNullOrWhiteSpace(finalParent))
                        return null;

                    for (var i = pending.Count - 1; i >= 0; i--)
                        finalParent = Path.Combine(finalParent, pending[i]);

                    return Path.GetFullPath(finalParent);
                }

                current = parent;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public static string? GetVolumeGuid(string path)
    {
        try
        {
            var existing = LocateExistingAncestor(path);
            if (string.IsNullOrWhiteSpace(existing))
                return null;

            var volumePath = new char[520];
            if (!GetVolumePathName(existing, volumePath, (uint)volumePath.Length))
                return null;

            var mount = new string(volumePath).TrimEnd('\0');
            if (string.IsNullOrWhiteSpace(mount))
                return null;
            if (!mount.EndsWith('\\'))
                mount += "\\";

            var volumeName = new char[128];
            if (!GetVolumeNameForVolumeMountPoint(mount, volumeName, (uint)volumeName.Length))
                return null;

            var guid = new string(volumeName).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(guid) ? null : guid;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static long? GetAvailableFreeBytes(string path)
    {
        try
        {
            var existing = LocateExistingAncestor(path);
            if (string.IsNullOrWhiteSpace(existing))
                return null;

            if (!GetDiskFreeSpaceEx(existing, out var free, out _, out _))
                return null;

            return free > long.MaxValue ? long.MaxValue : (long)free;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool IsReparsePoint(string path)
    {
        var attributes = File.GetAttributes(path);
        return attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    public static bool IsEncrypted(string path)
    {
        return File.GetAttributes(path).HasFlag(FileAttributes.Encrypted);
    }

    public static bool IsCloudPlaceholder(string path)
    {
        var attributes = File.GetAttributes(path);
        return attributes.HasFlag(FileAttributes.Offline)
               || attributes.HasFlag(RecallOnOpen)
               || attributes.HasFlag(RecallOnDataAccess);
    }

    public static StreamInspection InspectStreams(string filePath)
    {
        var handle = FindFirstStreamW(filePath, 0, out var data, 0);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 38)
                return StreamInspection.None;
            if (error is 1 or 50)
                return StreamInspection.NotSupported;
            return StreamInspection.Unreadable;
        }

        try
        {
            var other = false;
            var zone = false;
            do
            {
                var name = data.cStreamName ?? string.Empty;
                if (name.Equals("::$DATA", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (name.Equals(":Zone.Identifier:$DATA", StringComparison.OrdinalIgnoreCase))
                    zone = true;
                else
                    other = true;
            }
            while (FindNextStreamW(handle, out data));

            if (other)
                return StreamInspection.Other;
            if (zone)
                return StreamInspection.ZoneOnly;
            return StreamInspection.None;
        }
        finally
        {
            FindClose(handle);
        }
    }

    public static bool? HasExtraHardLink(string filePath)
    {
        using var handle = CreateFile(filePath, GenericRead, FileShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            return null;

        if (!GetFileInformationByHandle(handle, out var info))
            return null;

        return info.nNumberOfLinks > 1;
    }

    public static bool IsExclusivelyLocked(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    public readonly record struct FileIdentity(uint VolumeSerial, ulong FileIndex);

    public static FileIdentity? TryGetIdentity(string path)
    {
        var attributes = 0u;
        try
        {
            if (Directory.Exists(path))
                attributes = FileFlagBackupSemantics;
        }
        catch (IOException)
        {
            return null;
        }

        using var handle = CreateFile(path, GenericRead, FileShareAll, IntPtr.Zero, OpenExisting, attributes, IntPtr.Zero);
        if (handle.IsInvalid)
            return null;
        if (!GetFileInformationByHandle(handle, out var info))
            return null;
        return new FileIdentity(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
    }

    public static bool IsSparse(string path)
    {
        try
        {
            return ((uint)File.GetAttributes(path) & 0x200) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static bool IsCompressed(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.Compressed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static bool? HasExplicitOrProtectedAcl(string path)
    {
        var descriptor = IntPtr.Zero;
        try
        {
            var result = GetNamedSecurityInfo(path, SeFileObject, DaclSecurityInformation, out _, out _, out var dacl, out _, out descriptor);
            if (result != 0)
                return null;
            if (dacl == IntPtr.Zero)
                return true;
            if (!GetSecurityDescriptorControl(descriptor, out var control, out _))
                return null;
            if ((control & SeDaclProtected) != 0)
                return true;

            var size = new AclSizeInformation();
            if (!GetAclInformation(dacl, ref size, Marshal.SizeOf<AclSizeInformation>(), AclSizeInformationClass))
                return null;
            for (var i = 0; i < size.AceCount; i++)
            {
                if (!GetAce(dacl, i, out var ace))
                    return null;
                var flags = Marshal.ReadByte(ace, 1);
                if ((flags & InheritedAce) == 0)
                    return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (descriptor != IntPtr.Zero)
                LocalFree(descriptor);
        }
    }

    public static bool TryCloneDacl(string source, string destination, out string error)
    {
        var descriptor = IntPtr.Zero;
        try
        {
            var result = GetNamedSecurityInfo(source, SeFileObject, DaclSecurityInformation, out _, out _, out var dacl, out _, out descriptor);
            if (result != 0 || dacl == IntPtr.Zero)
            {
                error = L.Get("Phrase.CouldNotReadTheSourceAccess");
                return false;
            }

            var before = ReadAceDigest(dacl);
            result = SetNamedSecurityInfo(destination, SeFileObject, DaclSecurityInformation | ProtectedDaclSecurityInformation, IntPtr.Zero, IntPtr.Zero, dacl, IntPtr.Zero);
            if (result != 0 || string.IsNullOrEmpty(before))
            {
                error =L.Format("Phrase.CouldNotWriteTheDestinationAccess", result);
                return false;
            }

            var after = GetDaclDigest(destination);
            if (!string.Equals(before, after, StringComparison.Ordinal))
            {
                error = L.Get("Phrase.TheDestinationAccessControlListDoes");
                return false;
            }

            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (descriptor != IntPtr.Zero)
                LocalFree(descriptor);
        }
    }

    public static string? FinalPath(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return null;
            return QueryFinal(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool TryReadZoneBytes(string path, out byte[]? bytes)
    {
        bytes = null;
        try
        {
            var zonePath = path + ":Zone.Identifier";
            if (!File.Exists(zonePath))
                return true;
            bytes = File.ReadAllBytes(zonePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void WriteZoneBytes(string path, byte[] content)
    {
        File.WriteAllBytes(path + ":Zone.Identifier", content);
    }

    public static string ZoneToken(string path)
    {
        if (!TryReadZoneBytes(path, out var bytes))
            return "?";
        if (bytes == null)
            return "-";
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    public static string? ReadZoneIdentifier(string path)
    {
        try
        {
            var zonePath = path + ":Zone.Identifier";
            return File.Exists(zonePath) ? File.ReadAllText(zonePath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void WriteZoneIdentifier(string path, string content)
    {
        File.WriteAllText(path + ":Zone.Identifier", content);
    }

    public static string? GetDaclDigest(string path)
    {
        var descriptor = IntPtr.Zero;
        try
        {
            var result = GetNamedSecurityInfo(path, SeFileObject, DaclSecurityInformation, out _, out _, out var dacl, out _, out descriptor);
            if (result != 0)
                return null;
            return ReadAceDigest(dacl);
        }
        finally
        {
            if (descriptor != IntPtr.Zero)
                LocalFree(descriptor);
        }
    }

    public static bool TryDeleteByIdentity(string path, FileIdentity expected, bool directory)
    {
        _ = path;
        _ = expected;
        _ = directory;
        return false;
    }

    /// <summary>
    ///  DACL 
    /// 
    ///  Zone.Identifier 
    /// SACL
    /// </summary>
    public static LockedDeleteResult TryVerifyAndDelete(
        string source,
        string destination,
        FileIdentity sourceIdentity,
        FileIdentity destinationIdentity,
        long expectedLength,
        string expectedHash,
        string expectedZone,
        string expectedAcl,
        CancellationToken cancellationToken)
    {
        DeleteDiagnosis.Clear();
        if (string.IsNullOrWhiteSpace(expectedHash) || expectedLength < 0)
            return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.CouldNotOpenASafeHandle"));
        if (RequiresZoneHandle(expectedZone))
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.AlternateDataStreamsChanged"));

        using var sourceHandle = OpenShare(source, GenericRead | DeleteAccess, 0, directory: false);
        if (sourceHandle.IsInvalid)
            return OpenFailure(CleanupSide.Source);
        using var sourceLock = RangeLock.TryAcquire(sourceHandle);
        if (sourceLock == null)
            return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.FileInUse"));
        if (!TryDescribe(sourceHandle, out var sourceActual, out var sourceLength, out var sourceReparse))
            return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.CouldNotOpenASafeHandle"));
        if (sourceReparse)
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.TheSourceIsAReparsePoint"));
        if (sourceActual != sourceIdentity)
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.FileIdentityDoesNotMatch"));
        if (sourceLength != expectedLength)
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.FileContentChanged"));

        using var destinationHandle = OpenShare(destination, GenericRead, 0, directory: false);
        if (destinationHandle.IsInvalid)
            return OpenFailure(CleanupSide.Destination);
        using var destinationLock = RangeLock.TryAcquire(destinationHandle);
        if (destinationLock == null)
            return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.FileInUse"));
        if (!TryDescribe(destinationHandle, out var destinationActual, out var destinationLength, out var destinationReparse))
            return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.CouldNotOpenASafeHandle"));
        if (destinationReparse || destinationActual != destinationIdentity)
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.DestinationIdentityDoesNotMatch"));
        if (destinationLength != expectedLength)
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.FileContentChanged"));

        if (!HashMatches(sourceHandle, expectedHash, cancellationToken) || !HashMatches(destinationHandle, expectedHash, cancellationToken))
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.FileContentChanged"));

        if (!LockedMetadataMatches(sourceHandle, expectedZone, expectedAcl, null, CleanupSide.Source))
            return LockedDeleteResult.ContentChanged;
        if (!LockedMetadataMatches(destinationHandle, expectedZone, expectedAcl, null, CleanupSide.Destination))
            return LockedDeleteResult.ContentChanged;
        if (!AncestorsStable(source) || !AncestorsStable(destination))
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.TheSourceOrDestinationPathChanged"));

        var marked = MarkDelete(sourceHandle);
        return marked.Marked
            ? LockedDeleteResult.Deleted
            : Note(LockedDeleteResult.Unavailable,L.Format("Phrase.OtherNativeWindowsError2", marked.Describe()), CodeForWin32(marked.ClassicCalled ? marked.ClassicWin32 : marked.ExtendedWin32), marked.ClassicCalled ? marked.ClassicWin32 : marked.ExtendedWin32);
    }

    public static LockedDeleteResult TryDeleteFileIfTreeHash(string path, string expectedTreeHash, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(expectedTreeHash))
            return LockedDeleteResult.Unavailable;
        var streams = InspectStreams(path);
        if (streams is StreamInspection.Other or StreamInspection.Unreadable or StreamInspection.NotSupported)
            return LockedDeleteResult.ContentChanged;

        using var handle = OpenNoWriteShare(path, GenericRead | DeleteAccess, directory: false);
        if (handle.IsInvalid)
            return OpenFailure(CleanupSide.Source);
        using var held = RangeLock.TryAcquire(handle);
        if (held == null)
            return LockedDeleteResult.Unavailable;
        if (!TryDescribe(handle, out _, out var length, out var reparse))
            return LockedDeleteResult.Unavailable;
        if (reparse)
            return LockedDeleteResult.ContentChanged;
        if (!TryHash(handle, cancellationToken, out var first) || !TryHash(handle, cancellationToken, out var second)
            || !string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
            return LockedDeleteResult.Unavailable;

        var tree = ContentHasher.Sha256Text("F||" + length + "|" + first);
        if (!string.Equals(tree, expectedTreeHash, StringComparison.OrdinalIgnoreCase))
            return LockedDeleteResult.ContentChanged;
        var marked = MarkDelete(handle);
        return marked.Marked ? LockedDeleteResult.Deleted : Note(LockedDeleteResult.Unavailable,L.Format("Phrase.OtherNativeWindowsError", marked.Describe()), CodeForWin32(marked.ClassicCalled ? marked.ClassicWin32 : marked.ExtendedWin32), marked.ClassicCalled ? marked.ClassicWin32 : marked.ExtendedWin32);
    }

    public static StreamQueryResult QueryStreams(string path)
    {
        var directory = false;
        try
        {
            directory = Directory.Exists(path);
        }
        catch (IOException)
        {
            directory = false;
        }

        var kind = directory ? L.Get("Phrase.Folder") : L.Get("Phrase.File");
        using var handle = OpenShare(path, GenericRead, FileShareAll, directory);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            return new StreamQueryResult(0, 0, kind,L.Format("Phrase.CouldNotOpenWin32", error), false, Array.Empty<string>());
        }

        var read = ReadStreams(handle);
        return new StreamQueryResult(read.Status, read.Length, kind, read.Reason, read.Names != null, read.Names ?? (IReadOnlyList<string>)Array.Empty<string>());
    }

    public static bool TryConfirmAbsent(string path, out int win32)
    {
        win32 = 0;
        using var handle = CreateFile(path, GenericRead, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics | FileFlagOpenReparsePoint, IntPtr.Zero);
        if (!handle.IsInvalid)
        {
            win32 = 0;
            return false;
        }

        win32 = Marshal.GetLastWin32Error();
        return win32 is 2 or 3;
    }

    public static LockedDeleteResult PrepareDirectoryRemoval(
        string path,
        FileIdentity expected,
        string destination,
        FileIdentity destinationIdentity,
        string expectedZone,
        string expectedAcl,
        string relative)
        => CheckDirectory(path, expected, destination, destinationIdentity, expectedZone, expectedAcl, relative, L.Get("Phrase.PreDeleteInspection"));

    public static LockedDeleteResult TryDeleteEmptyDirectory(string path, FileIdentity expected)
    {
        _ = path;
        _ = expected;
        return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.LeftoverFoldersAreInspectedOnlyAnd"), CleanupCodes.UnknownCleanupFailure, 0, L.Get("Phrase.ExtraCleanup"), CleanupSide.Source);
    }

    public static LockedDeleteResult TryDeleteDirectoryIfUnchanged(
        string path,
        FileIdentity expected,
        string destination,
        FileIdentity destinationIdentity,
        string expectedZone,
        string expectedAcl)
    {
        var ready = CheckDirectory(path, expected, destination, destinationIdentity, expectedZone, expectedAcl, string.Empty, L.Get("Phrase.FinalDelete"));
        if (ready != LockedDeleteResult.Ready)
            return ready;

        var handle = OpenShare(path, GenericRead | DeleteAccess, 0, directory: true);
        var destinationHandle = OpenShare(destination, GenericRead, 0, directory: true);
        try
        {
            if (handle.IsInvalid)
                return OpenFailure(CleanupSide.Source, L.Get("Phrase.FinalDelete"));
            if (destinationHandle.IsInvalid)
                return OpenFailure(CleanupSide.Destination, L.Get("Phrase.FinalDelete"));
            if (!TryDescribe(handle, out var actual, out _, out var reparse))
                return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.CouldNotOpenASafeHandle"), CleanupCodes.UnknownCleanupFailure, 0, L.Get("Phrase.FinalDelete"), CleanupSide.Source);
            if (reparse || actual != expected)
                return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.FileIdentityDoesNotMatch"), CleanupCodes.SourceIdentityChanged, 0, L.Get("Phrase.FinalDelete"), CleanupSide.Source);
            if (!TryDescribe(destinationHandle, out var destinationActual, out _, out var destinationReparse))
                return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.CouldNotOpenASafeHandle"), CleanupCodes.UnknownCleanupFailure, 0, L.Get("Phrase.FinalDelete"), CleanupSide.Destination);
            if (destinationReparse || destinationActual != destinationIdentity)
                return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.DestinationIdentityDoesNotMatch"), CleanupCodes.DestinationMetadataChanged, 0, L.Get("Phrase.FinalDelete"), CleanupSide.Destination);
            if (!LockedMetadataMatches(handle, expectedZone, expectedAcl, null, CleanupSide.Source, path, true, L.Get("Phrase.FinalDelete")))
                return LockedDeleteResult.ContentChanged;
            if (!LockedMetadataMatches(destinationHandle, expectedZone, expectedAcl, null, CleanupSide.Destination, destination, true, L.Get("Phrase.FinalDelete")))
                return LockedDeleteResult.ContentChanged;
            if (!AncestorsStable(path) || !AncestorsStable(destination))
                return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.TheSourceOrDestinationPathChanged"), CleanupCodes.SourceIdentityChanged, 0, L.Get("Phrase.FinalDelete"), CleanupSide.Source);

            var marked = MarkDelete(handle);
            handle.Dispose();
            destinationHandle.Dispose();
            if (!marked.Marked)
            {
                var win32 = marked.ClassicCalled ? marked.ClassicWin32 : marked.ExtendedWin32;
                return Note(LockedDeleteResult.Unavailable,L.Format("Phrase.FolderDeleteFailed", marked.Describe()), CodeForWin32(win32), win32, L.Get("Phrase.FinalDelete"), CleanupSide.Source);
            }

            if (TryConfirmAbsent(path, out var gone))
                return LockedDeleteResult.Deleted;
            if (gone is 32 or 33)
                return Note(LockedDeleteResult.Unavailable,L.Format("Phrase.TheDeleteMarkIsSetBut", gone), CleanupCodes.SourceDirectoryBusy, gone, L.Get("Phrase.DeleteConfirmation"), CleanupSide.Source);
            if (gone == 303)
                return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.DeletePendingWin32303"), CleanupCodes.DeletePending, gone, L.Get("Phrase.DeleteConfirmation"), CleanupSide.Source);
            if (gone == 5)
                return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.CouldNotConfirmTheFolderIs2"), CleanupCodes.SourceAccessDenied, gone, L.Get("Phrase.DeleteConfirmation"), CleanupSide.Source);
            if (gone == 0)
                return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.TheDeleteMarkIsSetBut2"), CleanupCodes.EmptyDirectoryRemaining, 0, L.Get("Phrase.DeleteConfirmation"), CleanupSide.Source);
            return Note(LockedDeleteResult.Unavailable,L.Format("Phrase.CouldNotConfirmTheFolderIs", gone, marked.Describe()), CleanupCodes.UnknownCleanupFailure, gone, L.Get("Phrase.DeleteConfirmation"), CleanupSide.Source);
        }
        finally
        {
            handle.Dispose();
            destinationHandle.Dispose();
        }
    }

    private static LockedDeleteResult CheckDirectory(
        string path,
        FileIdentity expected,
        string destination,
        FileIdentity destinationIdentity,
        string expectedZone,
        string expectedAcl,
        string relative,
        string stage)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(destination))
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.ThePathIsNotValid"), CleanupCodes.SourceIdentityChanged, 0, stage, CleanupSide.Source, relative);
        try
        {
            _ = Path.GetFullPath(path);
            _ = Path.GetFullPath(destination);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.ThePathIsNotValid"), CleanupCodes.SourceIdentityChanged, 0, stage, CleanupSide.Source, relative);
        }

        using var handle = OpenShare(path, GenericRead | DeleteAccess, 0, directory: true);
        if (handle.IsInvalid)
            return OpenFailure(CleanupSide.Source, stage, relative);
        using var destinationHandle = OpenShare(destination, GenericRead, 0, directory: true);
        if (destinationHandle.IsInvalid)
            return OpenFailure(CleanupSide.Destination, stage, relative);
        if (!TryDescribe(handle, out var actual, out _, out var reparse))
            return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.CouldNotOpenASafeHandle"), CleanupCodes.UnknownCleanupFailure, 0, stage, CleanupSide.Source, relative);
        if (reparse || actual != expected)
            return Note(LockedDeleteResult.ContentChanged, reparse ? L.Get("Phrase.TheSourceIsAReparsePoint") : L.Get("Phrase.FileIdentityDoesNotMatch"), CleanupCodes.SourceIdentityChanged, 0, stage, CleanupSide.Source, relative);
        if (!TryDescribe(destinationHandle, out var destinationActual, out _, out var destinationReparse))
            return Note(LockedDeleteResult.Unavailable, L.Get("Phrase.CouldNotOpenASafeHandle"), CleanupCodes.UnknownCleanupFailure, 0, stage, CleanupSide.Destination, relative);
        if (destinationReparse || destinationActual != destinationIdentity)
            return Note(LockedDeleteResult.ContentChanged, destinationReparse ? L.Get("Phrase.TheDestinationIsAReparsePoint") : L.Get("Phrase.DestinationIdentityDoesNotMatch"), CleanupCodes.DestinationMetadataChanged, 0, stage, CleanupSide.Destination, relative);
        if (!LockedMetadataMatches(handle, expectedZone, expectedAcl, null, CleanupSide.Source, path, true, stage, relative))
            return LockedDeleteResult.ContentChanged;
        if (!LockedMetadataMatches(destinationHandle, expectedZone, expectedAcl, null, CleanupSide.Destination, destination, true, stage, relative))
            return LockedDeleteResult.ContentChanged;
        if (!AncestorsStable(path) || !AncestorsStable(destination))
            return Note(LockedDeleteResult.ContentChanged, L.Get("Phrase.TheSourceOrDestinationPathChanged"), CleanupCodes.SourceIdentityChanged, 0, stage, CleanupSide.Source, relative);
        return LockedDeleteResult.Ready;
    }

    public static bool AncestorsStable(string path)
    {
        try
        {
            var cursor = Path.GetFullPath(path);
            for (var i = 0; i < 8 && !string.IsNullOrEmpty(cursor); i++)
            {
                if ((File.Exists(cursor) || Directory.Exists(cursor)) && IsReparsePoint(cursor))
                    return false;
                var final = FinalPath(cursor);
                if (!string.IsNullOrWhiteSpace(final)
                    && !string.Equals(Path.TrimEndingDirectorySeparator(final), Path.TrimEndingDirectorySeparator(cursor), StringComparison.OrdinalIgnoreCase))
                    return false;
                var parent = Path.GetDirectoryName(cursor);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, cursor, StringComparison.OrdinalIgnoreCase))
                    break;
                cursor = parent;
            }

            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }

    private static bool RequiresZoneHandle(string expectedZone)
        => !string.IsNullOrWhiteSpace(expectedZone) && expectedZone != "-" && expectedZone != "?";

    private static bool LockedMetadataMatches(
        SafeFileHandle handle,
        string expectedZone,
        string expectedAcl,
        SafeFileHandle? zoneHandle,
        CleanupSide side,
        string? zonePath = null,
        bool directory = false,
        string stage = "source-cleanup",
        string relative = "")
    {
        if (string.IsNullOrWhiteSpace(expectedZone) || expectedZone == "?" || string.IsNullOrWhiteSpace(expectedAcl) || expectedAcl == "?")
        {
            DeleteDiagnosis.Set(CleanupCodes.DirectoryStreamUnknown, L.Get("Phrase.CouldNotCheckAclsOrAlternate"), stage, side, relative, 0);
            return false;
        }

        var acl = GetDaclDigest(handle);
        if (string.IsNullOrEmpty(acl) || !string.Equals(acl, expectedAcl, StringComparison.Ordinal))
        {
            var code = side == CleanupSide.Destination ? CleanupCodes.DestinationMetadataChanged : CleanupCodes.SourceAccessDenied;
            DeleteDiagnosis.Set(code, L.Format("Cleanup.AclMismatch", L.Get(side == CleanupSide.Destination ? "Side.Destination" : "Side.Source")), stage, side, relative, 0);
            return false;
        }

        var read = ReadStreams(handle);
        if (read.Names == null)
        {
            DeleteDiagnosis.Set(CleanupCodes.DirectoryStreamUnknown,L.Format("Phrase.CouldNotReadAlternateDataStreams", (directory ? L.Get("Phrase.Folder") : L.Get("Phrase.File")), read.Reason), stage, side, relative, 0, read.Status, read.Length);
            return false;
        }

        var hasZone = false;
        foreach (var name in read.Names)
        {
            if (name.Equals("::$DATA", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.Equals(":Zone.Identifier:$DATA", StringComparison.OrdinalIgnoreCase))
            {
                hasZone = true;
                continue;
            }

            DeleteDiagnosis.Set(CleanupCodes.DirectoryStreamUnknown,L.Format("Phrase.UnknownAlternateDataStream", name), stage, side, relative, 0, read.Status, read.Length);
            return false;
        }

        if (expectedZone == "-")
        {
            if (hasZone)
                DeleteDiagnosis.Set(CleanupCodes.DirectoryStreamUnknown, L.Get("Phrase.AlternateDataStreamsChanged"), stage, side, relative, 0, read.Status, read.Length);
            return !hasZone;
        }

        if (!hasZone)
        {
            DeleteDiagnosis.Set(CleanupCodes.DirectoryStreamUnknown, L.Get("Phrase.AlternateDataStreamsChanged"), stage, side, relative, 0, read.Status, read.Length);
            return false;
        }

        string? token = null;
        if (zoneHandle != null && !zoneHandle.IsInvalid)
            token = HashZoneHandle(zoneHandle);
        else if (!string.IsNullOrWhiteSpace(zonePath))
            token = ZoneToken(zonePath);
        if (token == null || token == "?" || !string.Equals(token, expectedZone, StringComparison.Ordinal))
        {
            DeleteDiagnosis.Set(CleanupCodes.DirectoryStreamUnknown, L.Get("Phrase.AlternateDataStreamsChanged"), stage, side, relative, 0, read.Status, read.Length);
            return false;
        }

        return true;
    }

    private static string? HashZoneHandle(SafeFileHandle handle)
    {
        if (!SetFilePointerEx(handle, 0, out _, 0))
            return null;
        using var sha = System.Security.Cryptography.SHA256.Create();
        var buffer = new byte[8192];
        var total = 0;
        while (true)
        {
            if (!ReadFile(handle, buffer, buffer.Length, out var read, IntPtr.Zero))
                return null;
            if (read == 0)
                break;
            total += read;
            if (total > 1024 * 1024)
                return null;
            sha.TransformBlock(buffer, 0, read, null, 0);
        }

        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash ?? Array.Empty<byte>());
    }

    private static string? GetDaclDigest(SafeFileHandle handle)
    {
        var descriptor = IntPtr.Zero;
        try
        {
            var result = GetSecurityInfo(handle.DangerousGetHandle(), SeFileObject, DaclSecurityInformation, out _, out _, out var dacl, out _, out descriptor);
            GC.KeepAlive(handle);
            if (result != 0)
                return null;
            return ReadAceDigest(dacl);
        }
        finally
        {
            if (descriptor != IntPtr.Zero)
                LocalFree(descriptor);
        }
    }

    private readonly record struct StreamRead(List<string>? Names, int Status, long Length, string Reason);

    private static StreamRead ReadStreams(SafeFileHandle handle)
    {
        var capacity = 256;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                RtlZeroMemory(buffer, (IntPtr)capacity);
                var status = NtQueryInformationFile(handle, out var io, buffer, capacity, 22);
                var length = io.Information.ToInt64();
                if (status is unchecked((int)0x80000005) or unchecked((int)0xC0000023) or unchecked((int)0xC0000004))
                {
                    var next = length > capacity && length < 1024 * 1024 ? (int)length : capacity * 2;
                    if (next <= capacity)
                        next = capacity * 2;
                    if (next > 1024 * 1024)
                        return new StreamRead(null, status, length, L.Get("Phrase.TheBufferIsTooSmall"));
                    capacity = next;
                    continue;
                }

                if (status != 0)
                    return new StreamRead(null, status, length, L.Get("Phrase.NtqueryinformationfileFailed"));
                if (length <= 0)
                    return new StreamRead(new List<string>(), status, 0, L.Get("Phrase.NoNamedAlternateDataStreams"));
                if (length > capacity)
                    return new StreamRead(null, status, length, L.Get("Phrase.TheReturnedLengthExceedsTheBuffer"));

                var names = new List<string>();
                var offset = 0;
                var limit = (int)length;
                while (offset >= 0 && offset + 24 <= limit)
                {
                    var next = Marshal.ReadInt32(buffer, offset);
                    var nameLength = Marshal.ReadInt32(buffer, offset + 4);
                    if (nameLength < 0 || nameLength > 2048 || offset + 24 + nameLength > limit)
                        return new StreamRead(null, status, length, L.Get("Phrase.TheReturnedDataCouldNotBe"));
                    if (nameLength > 0)
                    {
                        var name = Marshal.PtrToStringUni(IntPtr.Add(buffer, offset + 24), nameLength / 2);
                        if (!string.IsNullOrEmpty(name))
                            names.Add(name);
                    }

                    if (next == 0)
                        return new StreamRead(names, status, length, names.Count == 0 ? L.Get("Phrase.NoNamedAlternateDataStreams") : L.Get("Phrase.NamedStreamsWereRead"));
                    if (next < 24)
                        return new StreamRead(null, status, length, L.Get("Phrase.TheReturnedDataCouldNotBe"));
                    offset += next;
                }

                return new StreamRead(null, status, length, L.Get("Phrase.TheReturnedDataCouldNotBe"));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return new StreamRead(null, unchecked((int)0xC0000004), 0, L.Get("Phrase.TheBufferIsTooSmall"));
    }

    private static SafeFileHandle OpenNoWriteShare(string path, uint access, bool directory)
        => OpenShare(path, access, 0, directory);

    private static SafeFileHandle OpenShare(string path, uint access, uint share, bool directory)
    {
        var flags = FileFlagOpenReparsePoint | FileFlagSequentialScan | (directory ? FileFlagBackupSemantics : 0u);
        return CreateFile(path, access, share, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);
    }

    private static LockedDeleteResult Note(LockedDeleteResult result, string text, string? code = null, int win32 = 0, string stage = "source-cleanup", CleanupSide side = CleanupSide.None, string relative = "", int ntStatus = 0, long length = -1)
    {
        DeleteDiagnosis.Set(string.IsNullOrWhiteSpace(code) ? DeleteDiagnosis.Map(text) : code, text, stage, side, relative, win32, ntStatus, length);
        return result;
    }

    private static string CodeForWin32(int error) => error switch
    {
        32 or 33 => CleanupCodes.SourceDirectoryBusy,
        5 => CleanupCodes.SourceAccessDenied,
        145 => CleanupCodes.NewContentDetected,
        303 => CleanupCodes.DeletePending,
        2 or 3 => CleanupCodes.SourceIdentityChanged,
        _ => CleanupCodes.UnknownCleanupFailure
    };

    private static LockedDeleteResult OpenFailure(CleanupSide side, string stage = "source-cleanup", string relative = "")
    {
        var error = Marshal.GetLastWin32Error();
        var name = side == CleanupSide.Destination ? L.Get("Side.Destination") : L.Get("Side.Source");
        if (error is 2 or 3)
            return Note(LockedDeleteResult.ContentChanged, L.Format("Cleanup.Missing", name, error), CleanupCodes.SourceIdentityChanged, error, stage, side, relative);
        if (error is 32 or 33)
            return Note(LockedDeleteResult.Unavailable, L.Format(side == CleanupSide.Destination ? "Cleanup.DestinationBusy" : "Cleanup.SourceBusy", error), CleanupCodes.SourceDirectoryBusy, error, stage, side, relative);
        if (error == 5)
            return Note(LockedDeleteResult.Unavailable, L.Format("Cleanup.AccessDenied", name), CleanupCodes.SourceAccessDenied, error, stage, side, relative);
        return Note(LockedDeleteResult.Unavailable, L.Format("Cleanup.OtherWin32", error), CleanupCodes.UnknownCleanupFailure, error, stage, side, relative);
    }

    private static bool HashMatches(SafeFileHandle handle, string expectedHash, CancellationToken cancellationToken)
    {
        if (!TryHash(handle, cancellationToken, out var first) || !string.Equals(first, expectedHash, StringComparison.OrdinalIgnoreCase))
            return false;
        return TryHash(handle, cancellationToken, out var second) && string.Equals(second, expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RangeLock : IDisposable
    {
        private readonly SafeFileHandle _handle;
        private FileLockOverlapped _overlapped;
        private bool _held;

        private RangeLock(SafeFileHandle handle) => _handle = handle;

        public static RangeLock? TryAcquire(SafeFileHandle handle)
        {
            var item = new RangeLock(handle);
            item._held = LockFileEx(handle, LockfileExclusive | LockfileFailImmediately, 0, uint.MaxValue, uint.MaxValue, ref item._overlapped);
            return item._held ? item : null;
        }

        public void Dispose()
        {
            if (!_held)
                return;
            UnlockFileEx(_handle, 0, uint.MaxValue, uint.MaxValue, ref _overlapped);
            _held = false;
        }
    }

    private static bool TryDescribe(SafeFileHandle handle, out FileIdentity identity, out long length, out bool reparse)
    {
        identity = default;
        length = 0;
        reparse = false;
        if (!GetFileInformationByHandle(handle, out var info))
            return false;
        reparse = (info.FileAttributes & ReparseAttribute) != 0;
        identity = new FileIdentity(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        length = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
        return identity.VolumeSerial != 0 || identity.FileIndex != 0;
    }

    private static bool TryHash(SafeFileHandle handle, CancellationToken cancellationToken, out string hash)
    {
        hash = string.Empty;
        if (!SetFilePointerEx(handle, 0, out _, 0))
            return false;

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReadFile(handle, buffer, buffer.Length, out var read, IntPtr.Zero))
                return false;
            if (read == 0)
                break;
            sha.AppendData(buffer.AsSpan(0, read));
        }

        hash = Convert.ToHexString(sha.GetHashAndReset());
        return true;
    }

    private readonly struct MarkOutcome
    {
        public bool Marked { get; init; }
        public bool ExtendedCalled { get; init; }
        public bool ExtendedOk { get; init; }
        public int ExtendedWin32 { get; init; }
        public bool ClassicCalled { get; init; }
        public bool ClassicOk { get; init; }
        public int ClassicWin32 { get; init; }

        public string Describe()
            => L.Format(
                "Phrase.Filedispositioninfo",
                "FileDispositionInfoEx ",
                ExtendedCalled ? (ExtendedOk ? L.Get("Phrase.SucceededWin320") : L.Format("Phrase.FailedWin322", ExtendedWin32)) : L.Get("Phrase.NotCalled"),
                ClassicCalled ? (ClassicOk ? L.Get("Phrase.SucceededWin320") : L.Format("Phrase.FailedWin32", ClassicWin32)) : L.Get("Phrase.NotCalled"));
    }

    private static MarkOutcome MarkDelete(SafeFileHandle handle)
    {
        var extended = new FileDispositionInfoEx { Flags = 0x1 | 0x2 | 0x10 };
        var extendedOk = SetFileInformationByHandleEx(handle, 64, ref extended, Marshal.SizeOf<FileDispositionInfoEx>());
        var extendedWin32 = extendedOk ? 0 : Marshal.GetLastWin32Error();
        if (extendedOk)
        {
            return new MarkOutcome
            {
                Marked = true,
                ExtendedCalled = true,
                ExtendedOk = true,
                ExtendedWin32 = 0,
                ClassicCalled = false
            };
        }

        var disposition = new FileDispositionInfo { DeleteFile = true };
        var classicOk = SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disposition, Marshal.SizeOf<FileDispositionInfo>());
        var classicWin32 = classicOk ? 0 : Marshal.GetLastWin32Error();
        return new MarkOutcome
        {
            Marked = classicOk,
            ExtendedCalled = true,
            ExtendedOk = false,
            ExtendedWin32 = extendedWin32,
            ClassicCalled = true,
            ClassicOk = classicOk,
            ClassicWin32 = classicWin32
        };
    }

    private static string? ReadAceDigest(IntPtr dacl)
    {
        if (dacl == IntPtr.Zero)
            return "null";

        var size = new AclSizeInformation();
        if (!GetAclInformation(dacl, ref size, Marshal.SizeOf<AclSizeInformation>(), AclSizeInformationClass))
            return null;

        var builder = new StringBuilder();
        for (var i = 0; i < size.AceCount; i++)
        {
            if (!GetAce(dacl, i, out var ace))
                return null;
            var aceSize = (int)(ushort)Marshal.ReadInt16(ace, 2);
            if (aceSize <= 0 || aceSize > 65535)
                return null;
            var bytes = new byte[aceSize];
            Marshal.Copy(ace, bytes, 0, aceSize);
            if (bytes.Length > 1)
                bytes[1] = (byte)(bytes[1] & ~InheritedAce);
            builder.Append(Convert.ToHexString(bytes));
            builder.Append(';');
        }

        return builder.ToString();
    }

    private static string? QueryFinal(string existingPath)
    {
        using var handle = CreateFile(
            existingPath,
            GenericRead,
            FileShareAll,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);

        if (handle.IsInvalid)
            return null;

        var buffer = new char[4096];
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
            return null;

        return ToDosPath(new string(buffer, 0, (int)length));
    }

    private static string? LocateExistingAncestor(string path)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current) || File.Exists(current))
                return current;

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                return null;
            current = parent;
        }

        return null;
    }

    internal static string ToDosPath(string value)
    {
        const string unc = @"\\?\UNC\";
        const string prefix = @"\\?\";
        if (value.StartsWith(unc, StringComparison.OrdinalIgnoreCase))
            return @"\\" + value[unc.Length..];
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return value[prefix.Length..];
        return value;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle hFile,
        char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathName(string lpszFileName, char[] lpszVolumePathName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(
        string lpszVolumeMountPoint,
        char[] lpszVolumeName,
        uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceEx(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailable,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstStreamW(
        string lpFileName,
        int infoLevel,
        out Win32FindStreamData lpFindStreamData,
        int dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextStreamW(IntPtr hFindStream, out Win32FindStreamData lpFindStreamData);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr hFindFile);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;

        public uint nNumberOfLinks => NumberOfLinks;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindStreamData
    {
        public long StreamSize;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        public string cStreamName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetNamedSecurityInfo(string name, int objectType, int securityInfo, out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int GetSecurityInfo(IntPtr handle, int objectType, int securityInfo, out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationFile(SafeFileHandle fileHandle, out IoStatusBlock ioStatusBlock, IntPtr fileInformation, int length, int fileInformationClass);

    [DllImport("ntdll.dll")]
    private static extern void RtlZeroMemory(IntPtr destination, IntPtr length);

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public IntPtr Information;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SetNamedSecurityInfo(string name, int objectType, int securityInfo, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetSecurityDescriptorControl(IntPtr descriptor, out ushort control, out uint revision);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetAclInformation(IntPtr acl, ref AclSizeInformation information, int length, int informationClass);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetAce(IntPtr acl, int index, out IntPtr ace);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int fileInformationClass, ref FileDispositionInfo information, int bufferSize);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static extern bool SetFileInformationByHandleEx(SafeFileHandle handle, int fileInformationClass, ref FileDispositionInfoEx information, int bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool LockFileEx(SafeFileHandle handle, uint flags, uint reserved, uint bytesLow, uint bytesHigh, ref FileLockOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UnlockFileEx(SafeFileHandle handle, uint reserved, uint bytesLow, uint bytesHigh, ref FileLockOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFilePointerEx(SafeFileHandle handle, long distance, out long newPosition, uint origin);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle handle, byte[] buffer, int count, out int read, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo
    {
        [MarshalAs(UnmanagedType.U1)]
        public bool DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoEx
    {
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileLockOverlapped
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public uint Offset;
        public uint OffsetHigh;
        public IntPtr EventHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AclSizeInformation
    {
        public int AceCount;
        public int AclBytesInUse;
        public int AclBytesFree;
    }
}
