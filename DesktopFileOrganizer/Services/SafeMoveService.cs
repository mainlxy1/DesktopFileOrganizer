using DesktopFileOrganizer.Helpers;
using DesktopFileOrganizer.Models;

namespace DesktopFileOrganizer.Services;

public delegate void MoveJournalWriter(string stage, string source, string target, string staging, string contentHash, string detail);

/// <summary>
/// 
/// </summary>
public sealed class SafeMoveService
{
    private const long SpaceMargin = 32L * 1024 * 1024;
    private readonly PathValidationService _paths;

    public SafeMoveService(PathValidationService? paths = null)
    {
        _paths = paths ?? new PathValidationService();
    }

    public static int ContentHashCalls => System.Threading.Interlocked.CompareExchange(ref _contentHashCalls, 0, 0);

    public static void ResetContentHashCalls() => System.Threading.Interlocked.Exchange(ref _contentHashCalls, 0);

    private static int _contentHashCalls;

    public string ComputeContentHash(string path, bool isDirectory, CancellationToken cancellationToken = default)
    {
        System.Threading.Interlocked.Increment(ref _contentHashCalls);
        return HashTree(path, isDirectory, cancellationToken).Hash;
    }

    public SafeMoveResult Move(
        string source,
        string desiredDestination,
        bool isDirectory,
        string archiveRoot,
        string batchId,
        ISet<string> reserved,
        IProgress<MoveProgressInfo>? progress,
        CancellationToken cancellationToken,
        SafeMoveHooks? hooks = null,
        MoveJournalWriter? journal = null,
        string itemName = "")
    {
        var sourceVolume = NativeFileSystem.GetVolumeGuid(source) ?? string.Empty;
        var targetVolume = NativeFileSystem.GetVolumeGuid(archiveRoot) ?? string.Empty;
        var sameVolume = _paths.IsSameVolume(source, string.IsNullOrWhiteSpace(archiveRoot) ? desiredDestination : archiveRoot);

        try
        {
            if (!File.Exists(source) && !Directory.Exists(source))
            {
                return Fail(isDirectory ? L.Get("Phrase.TheSourceFolderDoesNotExist") : L.Get("Phrase.TheSourceFileDoesNotExist"), MoveStages.Failed, sourceVolume, targetVolume, sourceIntact: false);
            }

            if (NativeFileSystem.IsReparsePoint(source))
                return Fail(L.Get("Phrase.SymbolicLinksAndJunctionsAreProtected"), MoveStages.Failed, sourceVolume, targetVolume);

            var destination = AllocateUniquePath(desiredDestination, reserved, isDirectory);
            var destinationError = _paths.ValidateMoveDestination(source, destination, archiveRoot, isDirectory);
            if (destinationError != null)
                return Fail(destinationError, MoveStages.Failed, sourceVolume, targetVolume);

            if (sameVolume == true)
            {
                var native = TryNativeMove(source, destination, isDirectory, sourceVolume, targetVolume, progress, cancellationToken, hooks, journal, itemName);
                if (native.Status != ItemStatus.Failed || !ShouldFallbackToCopy(new IOException(native.Error, native.HResult)) || !SourceStillPresent(source, isDirectory))
                    return native;
            }

            return CopyVerifyAndCommit(
                source,
                destination,
                isDirectory,
                archiveRoot,
                batchId,
                reserved,
                sourceVolume,
                targetVolume,
                progress,
                cancellationToken,
                hooks,
                journal,
                itemName);
        }
        catch (OperationCanceledException)
        {
            return new SafeMoveResult
            {
                Status = ItemStatus.Cancelled,
                Stage = MoveStages.Cancelled,
                Error = L.Get("Phrase.TheOperationWasCancelled"),
                Remark = L.Get("Phrase.CancelledTheSourceStateIsUnconfirmed"),
                SourceIntact = false,
                SourceVolumeId = sourceVolume,
                TargetVolumeId = targetVolume
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Fail(L.Format("Phrase.TheSourceStateIsUnconfirmedCheck3", ex.Message), MoveStages.Failed, sourceVolume, targetVolume, sourceIntact: false);
        }
    }

    public static string AllocateUniquePath(string desired, ISet<string> reserved, bool isDirectory)
    {
        if (!Conflicts(desired, reserved))
        {
            reserved.Add(PathValidationService.Normalize(desired));
            return desired;
        }

        var directory = Path.GetDirectoryName(desired);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException(L.Get("Phrase.CouldNotResolveTheDestinationParent"));

        var extension = isDirectory ? string.Empty : Path.GetExtension(desired);
        var baseName = isDirectory || string.IsNullOrEmpty(extension)
            ? Path.GetFileName(desired)
            : Path.GetFileNameWithoutExtension(desired);
        if (!isDirectory && string.IsNullOrEmpty(extension))
            baseName = Path.GetFileNameWithoutExtension(desired);

        for (var i = 1; i <= 10000; i++)
        {
            var candidate = isDirectory || string.IsNullOrEmpty(extension)
                ? Path.Combine(directory, baseName + "_" + i)
                : Path.Combine(directory, baseName + "_" + i + extension);
            if (!Conflicts(candidate, reserved))
            {
                reserved.Add(PathValidationService.Normalize(candidate));
                return candidate;
            }
        }

        throw new InvalidOperationException(L.Get("Phrase.CouldNotAllocateADestinationName"));
    }

    private SafeMoveResult TryNativeMove(
        string source,
        string destination,
        bool isDirectory,
        string sourceVolume,
        string targetVolume,
        IProgress<MoveProgressInfo>? progress,
        CancellationToken cancellationToken,
        SafeMoveHooks? hooks,
        MoveJournalWriter? journal,
        string itemName)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (journal == null)
            return Fail(L.Get("Phrase.TheRecoveryRecordWasNotWritten"), MoveStages.Failed, sourceVolume, targetVolume);
        if (!EnsureWritable(Path.GetDirectoryName(destination) ?? destination, out var writeError))
            return Fail(writeError, MoveStages.Failed, sourceVolume, targetVolume);

        Report(progress, itemName, MoveStage.Moving, source, 0, 1);
        string hash;
        int fileCount;
        long totalBytes;
        try
        {
            (hash, fileCount, totalBytes) = ComputeTreeHash(source, isDirectory, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message, MoveStages.Failed, sourceVolume, targetVolume);
        }

        try
        {
            journal?.Invoke(MoveStages.Verified, source, destination, string.Empty, hash, L.Get("Phrase.RecordedBeforeTheSameVolumeMove"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(L.Format("Phrase.CouldNotWriteTheRecoveryRecord3", ex.Message), MoveStages.Failed, sourceVolume, targetVolume);
        }

        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrWhiteSpace(parent))
            Directory.CreateDirectory(parent);

        try
        {
            if (isDirectory)
                Directory.Move(source, destination);
            else
                File.Move(source, destination);
        }
        catch (IOException ex) when (ShouldFallbackToCopy(ex))
        {
            return Fail(ex.Message, MoveStages.Failed, sourceVolume, targetVolume, hresult: ex.HResult);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(L.Format("Phrase.TheSourceStateIsUnconfirmedCheck2", ex.Message), MoveStages.Failed, sourceVolume, targetVolume, sourceIntact: false);
        }

        try
        {
            hooks?.AfterNativeMove?.Invoke(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new SafeMoveResult
            {
                Status = ItemStatus.Success,
                Method = MoveMethod.SameVolumeNative,
                Stage = MoveStages.Completed,
                ActualTargetPath = destination,
                ContentHash = hash,
                FileCount = fileCount,
                TotalBytes = totalBytes,
                SourceDeleted = !SourceStillPresent(source, isDirectory),
                SourceIntact = false,
                Remark =L.Format("Phrase.TheMoveSucceededButTheCheck", ex.Message),
                SourceVolumeId = sourceVolume,
                TargetVolumeId = targetVolume
            };
        }

        try
        {
            journal?.Invoke(MoveStages.Completed, source, destination, string.Empty, hash, L.Get("Phrase.SameVolumeMoveFinished"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SafeMoveResult
            {
                Status = ItemStatus.Success,
                Method = MoveMethod.SameVolumeNative,
                Stage = MoveStages.Completed,
                ActualTargetPath = destination,
                ContentHash = hash,
                FileCount = fileCount,
                TotalBytes = totalBytes,
                SourceDeleted = !SourceStillPresent(source, isDirectory),
                SourceIntact = false,
                Remark =L.Format("Phrase.TheMoveSucceededButTheRecovery", ex.Message),
                SourceVolumeId = sourceVolume,
                TargetVolumeId = targetVolume
            };
        }

        Report(progress, itemName, MoveStage.Done, destination, totalBytes, Math.Max(totalBytes, 1));
        return new SafeMoveResult
        {
            Status = ItemStatus.Success,
            Method = MoveMethod.SameVolumeNative,
            Stage = MoveStages.Completed,
            ActualTargetPath = destination,
            ContentHash = hash,
            FileCount = fileCount,
            TotalBytes = totalBytes,
            SourceDeleted = true,
            SourceIntact = false,
            Remark = L.Get("Phrase.SameVolumeMoveSucceeded"),
            SourceVolumeId = sourceVolume,
            TargetVolumeId = targetVolume
        };
    }

    private SafeMoveResult CopyVerifyAndCommit(
        string source,
        string destination,
        bool isDirectory,
        string archiveRoot,
        string batchId,
        ISet<string> reserved,
        string sourceVolume,
        string targetVolume,
        IProgress<MoveProgressInfo>? progress,
        CancellationToken cancellationToken,
        SafeMoveHooks? hooks,
        MoveJournalWriter? journal,
        string itemName)
    {
        List<TreeNode> snapshot;
        try
        {
            snapshot = Capture(source, isDirectory, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message, MoveStages.Failed, sourceVolume, targetVolume);
        }

        var totalBytes = snapshot.Where(x => !x.IsDirectory).Sum(x => x.Length);
        var free = hooks?.FreeBytesOverride?.Invoke(archiveRoot) ?? NativeFileSystem.GetAvailableFreeBytes(archiveRoot);
        if (free == null)
            return Fail(L.Get("Phrase.CouldNotConfirmFreeSpaceOn"), MoveStages.Failed, sourceVolume, targetVolume);
        if (free.Value < totalBytes + SpaceMargin)
            return Fail(L.Get("Phrase.NotEnoughFreeSpaceOnThe"), MoveStages.Failed, sourceVolume, targetVolume);
        if (!EnsureWritable(archiveRoot, out var writeError))
            return Fail(writeError, MoveStages.Failed, sourceVolume, targetVolume);

        var stagingRoot = Path.Combine(archiveRoot, ".dfo-staging", Sanitize(batchId));
        if (!PathValidationService.IsSameOrSubPath(archiveRoot, stagingRoot))
            return Fail(L.Get("Phrase.TheTemporaryFolderIsNotOn"), MoveStages.Failed, sourceVolume, targetVolume);

        Directory.CreateDirectory(stagingRoot);
        TryHideUndoStaging(archiveRoot, destination);
        var staging = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        var committed = false;
        var copiedBytes = 0L;

        try
        {
            Report(progress, itemName, MoveStage.Copying, source, 0, Math.Max(totalBytes, 1));
            try
            {
                journal?.Invoke(MoveStages.Copying, source, destination, staging, string.Empty, L.Get("Phrase.CopyStarted"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.Format("Phrase.CouldNotWriteTheRecoveryRecord2", ex.Message));
            }

            if (isDirectory)
                Directory.CreateDirectory(staging);
            else
            {
                var stagingParent = Path.GetDirectoryName(staging);
                if (!string.IsNullOrWhiteSpace(stagingParent))
                    Directory.CreateDirectory(stagingParent);
            }

            CopyTree(source, staging, isDirectory, cancellationToken, hooks, (file, bytes) =>
            {
                copiedBytes += bytes;
                Report(progress, itemName, MoveStage.Copying, file, copiedBytes, Math.Max(totalBytes, 1));
            });

            cancellationToken.ThrowIfCancellationRequested();
            var afterCopy = Capture(source, isDirectory, cancellationToken);
            if (!SameSnapshot(snapshot, afterCopy))
                throw new InvalidOperationException(L.Get("Phrase.TheSourceChangedDuringTheCopy"));

            Report(progress, itemName, MoveStage.Verifying, source, copiedBytes, Math.Max(totalBytes, 1));
            var sourceHash = HashTree(source, isDirectory, cancellationToken);
            var destHash = HashTree(staging, isDirectory, cancellationToken);
            if (!string.Equals(sourceHash.Hash, destHash.Hash, StringComparison.OrdinalIgnoreCase)
                || sourceHash.FileCount != destHash.FileCount
                || sourceHash.TotalBytes != destHash.TotalBytes)
            {
                throw new InvalidOperationException(L.Get("Phrase.DestinationVerificationFailedTheSourceWa"));
            }

            var afterHash = Capture(source, isDirectory, cancellationToken);
            if (!SameSnapshot(snapshot, afterHash))
                throw new InvalidOperationException(L.Get("Phrase.TheSourceChangedDuringVerificationThe"));

            try
            {
                journal?.Invoke(MoveStages.Verified, source, destination, staging, sourceHash.Hash, L.Get("Phrase.CopyAndVerificationFinished"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.Format("Phrase.CouldNotWriteTheRecoveryRecord", ex.Message));
            }

            if (journal == null)
                throw new InvalidOperationException(L.Get("Phrase.TheRecoveryRecordWasNotWritten"));

            hooks?.BeforeCommit?.Invoke(source);
            if (!SourceStillMatches(source, isDirectory, snapshot, sourceHash, cancellationToken))
                throw new InvalidOperationException(L.Get("Phrase.TheSourceChangedBeforeCommitThe"));
            var stagingStill = HashTree(staging, isDirectory, cancellationToken);
            if (!string.Equals(stagingStill.Hash, sourceHash.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.Get("Phrase.TheCopyThatWasLeftChanged"));

            reserved.Remove(PathValidationService.Normalize(destination));
            destination = AllocateUniquePath(destination, reserved, isDirectory);
            var recheck = _paths.ValidateMoveDestination(source, destination, archiveRoot, isDirectory);
            if (recheck != null)
                throw new InvalidOperationException(recheck);

            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);

            try
            {
                journal(MoveStages.Verified, source, destination, staging, sourceHash.Hash, L.Get("Phrase.TheActualDestinationWasFixedBefore"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.Format("Phrase.CouldNotWriteTheActualDestination", ex.Message));
            }

            if (isDirectory)
                Directory.Move(staging, destination);
            else
                File.Move(staging, destination);
            committed = true;

            try
            {
                hooks?.AfterCommitBeforeJournal?.Invoke(destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, new CleanupFailure(CleanupCodes.UnknownCleanupFailure,L.Format("Phrase.TheCheckAfterTheDestinationWas", ex.Message), L.Get("Phrase.PostCommitCheck"), CleanupSide.Destination, string.Empty, ex.HResult, 0, -1), RootOf(snapshot), false);
            }

            if (!TreeMatches(destination, isDirectory, sourceHash, cancellationToken))
            {
                journal(MoveStages.Partial, source, destination, string.Empty, sourceHash.Hash, L.Get("Phrase.TheDestinationChangedBeforeTheCommit"));
                return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, new CleanupFailure(CleanupCodes.DestinationMetadataChanged, L.Get("Phrase.TheDestinationChangedAfterCommitSource"), L.Get("Phrase.PostCommitCheck"), CleanupSide.Destination, string.Empty, 0, 0, -1), RootOf(snapshot), false);
            }

            journal(MoveStages.Committed, source, destination, staging, sourceHash.Hash, L.Get("Phrase.TheDestinationWasCommitted"));
            var archiveVerified = true;

            List<TreeNode>? verifiedSnapshot = null;
            try
            {
                hooks?.BeforeDeleteSource?.Invoke(source);
#if DFO_TEST_DRIVER
                if (string.Equals(Environment.GetEnvironmentVariable("DFO_TEST_MUTATE_BEFORE_DELETE"), "1", StringComparison.Ordinal) && File.Exists(source))
                    File.AppendAllText(source, "x");
#endif
                if (!SourceStillMatches(source, isDirectory, snapshot, sourceHash, cancellationToken))
                {
                    journal(MoveStages.Partial, source, destination, string.Empty, sourceHash.Hash, L.Get("Phrase.TheSourceChangedBeforeCleanup"));
                    return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, new CleanupFailure(CleanupCodes.SourceIdentityChanged, L.Get("Phrase.TheSourceChangedBeforeCleanupDeletion"), L.Get("Phrase.PreDeleteCheck"), CleanupSide.Source, string.Empty, 0, 0, -1), RootOf(snapshot), archiveVerified);
                }

                if (!TreeMatches(destination, isDirectory, sourceHash, cancellationToken))
                {
                    journal(MoveStages.Partial, source, destination, string.Empty, sourceHash.Hash, L.Get("Phrase.TheDestinationChangedBeforeTheSource"));
                    return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, new CleanupFailure(CleanupCodes.DestinationMetadataChanged, L.Get("Phrase.TheDestinationChangedBeforeTheSource2"), L.Get("Phrase.PreDeleteCheck"), CleanupSide.Destination, string.Empty, 0, 0, -1), RootOf(snapshot), false);
                }

                Report(progress, itemName, MoveStage.CleaningSource, source, copiedBytes, Math.Max(totalBytes, 1));
                journal(MoveStages.SourceDeleting, source, destination, string.Empty, sourceHash.Hash, L.Get("Phrase.CleanupOfTheVerifiedSourceStarted"));
                verifiedSnapshot = WithHashes(snapshot, sourceHash);
                Dictionary<string, NativeFileSystem.FileIdentity> destinationIds;
                try
                {
                    destinationIds = Capture(destination, isDirectory, cancellationToken)
                        .ToDictionary(node => node.Relative + "\n" + node.IsDirectory, node => new NativeFileSystem.FileIdentity(node.VolumeSerial, node.FileIndex), StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    journal(MoveStages.Partial, source, destination, string.Empty, sourceHash.Hash, L.Get("Phrase.CouldNotConfirmTheDestinationIdentity2"));
                    return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, new CleanupFailure(CleanupCodes.DestinationMetadataChanged, L.Get("Phrase.CouldNotConfirmTheDestinationIdentity"), L.Get("Phrase.PreDeleteCheck"), CleanupSide.Destination, string.Empty, 0, 0, -1), RootOf(snapshot), false);
                }

                if (!TryDeleteVerified(source, destination, isDirectory, verifiedSnapshot, destinationIds, sourceHash, hooks, cancellationToken))
                {
                    var failure = FinishCleanupFailure(source, isDirectory);
                    journal(MoveStages.Partial, source, destination, string.Empty, sourceHash.Hash, failure.Format());
                    return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, failure, RootOf(verifiedSnapshot ?? snapshot), archiveVerified && failure.Code != CleanupCodes.DestinationMetadataChanged);
                }
            }
            catch (OperationCanceledException)
            {
                var failure = new CleanupFailure(CleanupCodes.UnknownCleanupFailure, L.Get("Phrase.CancelledDuringCleanup"), L.Get("Phrase.SourceCleanup"), CleanupSide.Source, string.Empty, 0, 0, -1);
                journal(MoveStages.Partial, source, destination, string.Empty, sourceHash.Hash, failure.Format());
                return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, failure, RootOf(verifiedSnapshot ?? snapshot), archiveVerified);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                var failure = new CleanupFailure(CleanupCodes.UnknownCleanupFailure, ex.Message, L.Get("Phrase.SourceCleanup"), CleanupSide.Source, string.Empty, ex.HResult, 0, -1);
                journal(MoveStages.Partial, source, destination, string.Empty, sourceHash.Hash, failure.Format());
                return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, failure, RootOf(verifiedSnapshot ?? snapshot), archiveVerified);
            }

            if (isDirectory ? !NativeFileSystem.TryConfirmAbsent(source, out _) : SourceStillPresent(source, false))
            {
                var failure = new CleanupFailure(CleanupCodes.EmptyDirectoryRemaining, L.Get("Phrase.TheSourceFolderStillExistsAfter"), L.Get("Phrase.DeleteConfirmation"), CleanupSide.Source, string.Empty, 0, 0, -1);
                journal(MoveStages.Partial, source, destination, string.Empty, sourceHash.Hash, failure.Format());
                return Partial(source, isDirectory, destination, sourceHash, sourceVolume, targetVolume, failure, RootOf(verifiedSnapshot ?? snapshot), archiveVerified);
            }

            hooks?.AfterSourceDeleted?.Invoke(source);
            try
            {
                journal(MoveStages.Completed, source, destination, string.Empty, sourceHash.Hash, "cross-volume complete");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CleanupStagingRoot(stagingRoot);
                Report(progress, itemName, MoveStage.Done, destination, totalBytes, Math.Max(totalBytes, 1));
                return new SafeMoveResult
                {
                    Status = ItemStatus.Success,
                    Method = MoveMethod.CrossVolumeVerifiedCopy,
                    Stage = MoveStages.Completed,
                    ActualTargetPath = destination,
                    ContentHash = sourceHash.Hash,
                    FileCount = sourceHash.FileCount,
                    TotalBytes = sourceHash.TotalBytes,
                    SourceDeleted = true,
                    SourceIntact = false,
                    Remark = L.Format("Move.JournalFailed", ex.Message),
                    SourceVolumeId = sourceVolume,
                    TargetVolumeId = targetVolume,
                    SourceVolumeSerial = RootOf(verifiedSnapshot ?? snapshot)?.VolumeSerial ?? 0,
                    SourceFileIndex = RootOf(verifiedSnapshot ?? snapshot)?.FileIndex ?? 0,
                    ZoneToken = RootOf(verifiedSnapshot ?? snapshot)?.ZoneToken ?? string.Empty,
                    AclDigest = RootOf(verifiedSnapshot ?? snapshot)?.AclDigest ?? string.Empty
                };
            }

            CleanupStagingRoot(stagingRoot);
            Report(progress, itemName, MoveStage.Done, destination, totalBytes, Math.Max(totalBytes, 1));
            return new SafeMoveResult
            {
                Status = ItemStatus.Success,
                Method = MoveMethod.CrossVolumeVerifiedCopy,
                Stage = MoveStages.Completed,
                ActualTargetPath = destination,
                ContentHash = sourceHash.Hash,
                FileCount = sourceHash.FileCount,
                TotalBytes = sourceHash.TotalBytes,
                SourceDeleted = true,
                SourceIntact = false,
                Remark = L.Get("Phrase.CrossVolumeCopyFullVerificationAnd"),
                SourceVolumeId = sourceVolume,
                TargetVolumeId = targetVolume,
                SourceVolumeSerial = RootOf(verifiedSnapshot ?? snapshot)?.VolumeSerial ?? 0,
                SourceFileIndex = RootOf(verifiedSnapshot ?? snapshot)?.FileIndex ?? 0,
                ZoneToken = RootOf(verifiedSnapshot ?? snapshot)?.ZoneToken ?? string.Empty,
                AclDigest = RootOf(verifiedSnapshot ?? snapshot)?.AclDigest ?? string.Empty
            };
        }
        catch (OperationCanceledException)
        {
            if (committed)
            {
                Note(journal, MoveStages.Partial, source, destination, string.Empty, L.Get("Phrase.SourceCleanupWasNotFinishedWhen"));
                return new SafeMoveResult
                {
                    Status = ItemStatus.PartialComplete,
                    Method = MoveMethod.CrossVolumeVerifiedCopy,
                    Stage = MoveStages.Partial,
                    ActualTargetPath = destination,
                    Remark = L.Get("Phrase.TheOriginalIsStillOnThe"),
                    Error = L.Get("Phrase.TheOriginalIsStillOnThe"),
                    SourceDeleted = false,
                    SourceIntact = false,
                    SourceVolumeId = sourceVolume,
                    TargetVolumeId = targetVolume
                };
            }

            DropEmptyStaging(stagingRoot);
            var remark = ApplySourceState(KeptStagingRemark(L.Get("Phrase.Cancelled2"), staging), RecheckSource(source, isDirectory, snapshot), out var intact);
            Note(journal, MoveStages.Cancelled, source, destination, staging, remark);
            return new SafeMoveResult
            {
                Status = ItemStatus.Cancelled,
                Method = MoveMethod.CrossVolumeVerifiedCopy,
                Stage = MoveStages.Cancelled,
                ActualTargetPath = destination,
                Remark = remark,
                Error = remark,
                SourceDeleted = false,
                SourceIntact = intact,
                SourceVolumeId = sourceVolume,
                TargetVolumeId = targetVolume
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!committed)
            {
                DropEmptyStaging(stagingRoot);
                var remark = ex.Message;
                if (StagingHasFile(staging))
                    remark = L.Format("Phrase.TheCopyThatWasLeftCould2", remark, staging);
                remark = ApplySourceState(remark, RecheckSource(source, isDirectory, snapshot), out var intact);
                Note(journal, MoveStages.Failed, source, destination, staging, remark);
                return Fail(remark, MoveStages.Failed, sourceVolume, targetVolume, sourceIntact: intact);
            }

            Note(journal, MoveStages.Partial, source, destination, string.Empty, ex.Message);
            return new SafeMoveResult
            {
                Status = ItemStatus.PartialComplete,
                Method = MoveMethod.CrossVolumeVerifiedCopy,
                Stage = MoveStages.Partial,
                ActualTargetPath = destination,
                Error = ex.Message,
                Remark = L.Get("Phrase.TheOriginalIsStillOnThe"),
                SourceDeleted = false,
                SourceIntact = false,
                SourceVolumeId = sourceVolume,
                TargetVolumeId = targetVolume
            };
        }
    }

    private static void CopyTree(string source, string destination, bool isDirectory, CancellationToken cancellationToken, SafeMoveHooks? hooks, Action<string, long> onBytes)
    {
        if (!isDirectory)
        {
            CopyFile(source, destination, cancellationToken, hooks, onBytes);
            return;
        }

        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(entry);
            var target = Path.Combine(destination, name);
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException(L.Format("Phrase.StoppedTheCopyBecauseASymbolic", name));
            if (attributes.HasFlag(FileAttributes.Directory))
                CopyTree(entry, target, true, cancellationToken, hooks, onBytes);
            else
                CopyFile(entry, target, cancellationToken, hooks, onBytes);
        }

        try
        {
            Directory.SetCreationTimeUtc(destination, Directory.GetCreationTimeUtc(source));
            Directory.SetLastWriteTimeUtc(destination, Directory.GetLastWriteTimeUtc(source));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidOperationException(L.Format("Phrase.CouldNotPreserveFolderTimes", ex.Message));
        }

        if (!NativeFileSystem.TryCloneDacl(source, destination, out var aclError))
            throw new InvalidOperationException(L.Format("Phrase.CouldNotPreserveFolderPermissionsStopped", aclError));
        PreserveZone(source, destination);
    }

    private static void CopyFile(string source, string destination, CancellationToken cancellationToken, SafeMoveHooks? hooks, Action<string, long> onBytes)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureFileIsMovable(source);
        hooks?.BeforeCopyFile?.Invoke(source);
        cancellationToken.ThrowIfCancellationRequested();
        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrWhiteSpace(parent))
            Directory.CreateDirectory(parent);

        var info = new FileInfo(source);
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[128 * 1024];
            int read;
            var sawBytes = false;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
                onBytes(source, read);
#if DFO_TEST_DRIVER
                var delayText = Environment.GetEnvironmentVariable("DFO_TEST_COPY_DELAY_MS");
                if (int.TryParse(delayText, out var delayMs) && delayMs > 0)
                    Thread.Sleep(Math.Clamp(delayMs, 0, 2000));
#endif
                if (!sawBytes)
                {
                    sawBytes = true;
                    hooks?.DuringCopy?.Invoke(source);
                }
            }

            output.Flush(true);
        }

        PreserveZone(source, destination);

        if (!NativeFileSystem.TryCloneDacl(source, destination, out var aclError))
            throw new InvalidOperationException(L.Format("Phrase.CouldNotPreservePermissionsStopped", aclError));

        File.SetCreationTimeUtc(destination, info.CreationTimeUtc);
        File.SetLastWriteTimeUtc(destination, info.LastWriteTimeUtc);
        try
        {
            File.SetLastAccessTimeUtc(destination, info.LastAccessTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            // 
        }

        var kept = info.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive | FileAttributes.NotContentIndexed);
        if (kept != 0)
            File.SetAttributes(destination, kept);
    }

    private static void PreserveZone(string source, string destination)
    {
        var streams = NativeFileSystem.InspectStreams(source);
        if (streams is StreamInspection.Other or StreamInspection.Unreadable)
            throw new InvalidOperationException(L.Format("Phrase.StoppedBecauseAlternateDataStreamsCannot2", Path.GetFileName(source)));
        if (streams != StreamInspection.ZoneOnly)
            return;

        if (!NativeFileSystem.TryReadZoneBytes(source, out var zone) || zone == null)
            throw new InvalidOperationException(L.Format("Phrase.CouldNotReadTheDownloadSecurity", Path.GetFileName(source)));
        NativeFileSystem.WriteZoneBytes(destination, zone);
        if (!NativeFileSystem.TryReadZoneBytes(destination, out var written) || written == null || !zone.AsSpan().SequenceEqual(written))
            throw new InvalidOperationException(L.Format("Phrase.TheDownloadSecurityMarkDidNot", Path.GetFileName(source)));
    }

    private static void EnsureFileIsMovable(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException(L.Format("Phrase.StoppedBecauseASymbolicLinkOr4", Path.GetFileName(path)));
        if (attributes.HasFlag(FileAttributes.Encrypted))
            throw new InvalidOperationException(L.Format("Phrase.AnEncryptedFileWasFoundStopped", Path.GetFileName(path)));
        if (NativeFileSystem.IsCloudPlaceholder(path))
            throw new InvalidOperationException(L.Format("Phrase.ACloudPlaceholderFileWasFound", Path.GetFileName(path)));
        if (NativeFileSystem.IsSparse(path))
            throw new InvalidOperationException(L.Format("Phrase.ASparseFileCannotBePreserved", Path.GetFileName(path)));
        if (NativeFileSystem.IsCompressed(path))
            throw new InvalidOperationException(L.Format("Phrase.ACompressedFileWouldBeExpanded", Path.GetFileName(path)));

        var hardLink = NativeFileSystem.HasExtraHardLink(path);
        if (hardLink == null)
            throw new InvalidOperationException(L.Format("Phrase.CouldNotTellWhetherTheFile", Path.GetFileName(path)));
        if (hardLink.Value)
            throw new InvalidOperationException(L.Format("Phrase.AHardLinkWasFoundStopped", Path.GetFileName(path)));

        var streams = NativeFileSystem.InspectStreams(path);
        if (streams is StreamInspection.Other or StreamInspection.Unreadable)
            throw new InvalidOperationException(L.Format("Phrase.StoppedBecauseAlternateDataStreamsCannot", Path.GetFileName(path)));
    }

    public static void SafeDelete(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            return;

        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            if (attributes.HasFlag(FileAttributes.Directory))
                Directory.Delete(path, recursive: false);
            else
                File.Delete(path);
            return;
        }

        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(path).ToList())
            SafeDelete(entry);

        File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(path, recursive: false);
    }

    private static (string Hash, int FileCount, long TotalBytes) ComputeTreeHash(string path, bool isDirectory, CancellationToken cancellationToken)
    {
        var hashed = HashTree(path, isDirectory, cancellationToken);
        return (hashed.Hash, hashed.FileCount, hashed.TotalBytes);
    }

    private static HashResult HashTree(string path, bool isDirectory, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var seals = new Dictionary<string, Seal>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        long bytes = 0;
        AppendHash(path, isDirectory, string.Empty, lines, files, seals, ref count, ref bytes, cancellationToken);
        lines.Sort(StringComparer.Ordinal);
        return new HashResult(ContentHasher.Sha256Text(string.Join("\n", lines)), count, bytes, files, seals);
    }

    private static void AppendHash(string path, bool isDirectory, string relative, List<string> lines, Dictionary<string, string> files, Dictionary<string, Seal> seals, ref int count, ref long bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        seals[relative] = ReadSeal(path);
        if (!isDirectory)
        {
            EnsureFileIsMovable(path);
            var hash = ContentHasher.Sha256File(path, cancellationToken);
            var length = new FileInfo(path).Length;
            lines.Add("F|" + relative + "|" + length + "|" + hash);
            files[relative] = hash;
            count++;
            bytes += length;
            return;
        }

        if (!string.IsNullOrEmpty(relative))
            lines.Add("D|" + relative);

        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            var name = Path.GetFileName(entry);
            var child = string.IsNullOrEmpty(relative) ? name : Path.Combine(relative, name);
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException(L.Format("Phrase.StoppedBecauseASymbolicLinkOr3", child));
            if (attributes.HasFlag(FileAttributes.Directory))
                AppendHash(entry, true, child, lines, files, seals, ref count, ref bytes, cancellationToken);
            else
                AppendHash(entry, false, child, lines, files, seals, ref count, ref bytes, cancellationToken);
        }
    }

    private static Seal ReadSeal(string path)
    {
        return new Seal(NativeFileSystem.ZoneToken(path), NativeFileSystem.GetDaclDigest(path) ?? "?");
    }

    private static List<TreeNode> Capture(string path, bool isDirectory, CancellationToken cancellationToken)
    {
        var list = new List<TreeNode>();
        CaptureInto(path, isDirectory, string.Empty, list, cancellationToken);
        return list;
    }

    private static void CaptureInto(string path, bool isDirectory, string relative, List<TreeNode> list, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!isDirectory)
        {
            EnsureFileIsMovable(path);
            var info = new FileInfo(path);
            var identity = NativeFileSystem.TryGetIdentity(path) ?? throw new InvalidOperationException(L.Format("Phrase.CouldNotConfirmTheFileIdentity", path));
            list.Add(new TreeNode(false, relative, info.Length, info.LastWriteTimeUtc.Ticks, identity.VolumeSerial, identity.FileIndex, string.Empty));
            return;
        }

        if (NativeFileSystem.IsReparsePoint(path))
            throw new InvalidOperationException(L.Format("Phrase.StoppedBecauseASymbolicLinkOr2", path));
        var directoryIdentity = NativeFileSystem.TryGetIdentity(path) ?? throw new InvalidOperationException(L.Format("Phrase.CouldNotConfirmTheFolderIdentity", path));
        list.Add(new TreeNode(true, relative, 0, Directory.GetLastWriteTimeUtc(path).Ticks, directoryIdentity.VolumeSerial, directoryIdentity.FileIndex, string.Empty));

        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            var name = Path.GetFileName(entry);
            var child = string.IsNullOrEmpty(relative) ? name : Path.Combine(relative, name);
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException(L.Format("Phrase.StoppedBecauseASymbolicLinkOr", child));
            if (attributes.HasFlag(FileAttributes.Directory))
                CaptureInto(entry, true, child, list, cancellationToken);
            else
                CaptureInto(entry, false, child, list, cancellationToken);
        }
    }

    private static bool SameSnapshot(List<TreeNode> left, List<TreeNode> right)
    {
        if (left.Count != right.Count)
            return false;
        var orderedLeft = left.OrderBy(x => x.Relative, StringComparer.Ordinal).ThenBy(x => x.IsDirectory).ToList();
        var orderedRight = right.OrderBy(x => x.Relative, StringComparer.Ordinal).ThenBy(x => x.IsDirectory).ToList();
        for (var i = 0; i < orderedLeft.Count; i++)
        {
            if (orderedLeft[i].IsDirectory != orderedRight[i].IsDirectory
                || orderedLeft[i].Length != orderedRight[i].Length
                || orderedLeft[i].Ticks != orderedRight[i].Ticks
                || orderedLeft[i].VolumeSerial != orderedRight[i].VolumeSerial
                || orderedLeft[i].FileIndex != orderedRight[i].FileIndex
                || !string.Equals(orderedLeft[i].Relative, orderedRight[i].Relative, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static bool EnsureWritable(string archiveRoot, out string error)
    {
        try
        {
            Directory.CreateDirectory(archiveRoot);
            var probe = Path.Combine(archiveRoot, ".dfo-write-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error =L.Format("Phrase.TheDestinationFolderIsNotWritable", ex.Message);
            return false;
        }
    }

    private static bool Conflicts(string path, ISet<string> reserved)
    {
        if (reserved.Contains(PathValidationService.Normalize(path)))
            return true;
        return File.Exists(path) || Directory.Exists(path);
    }

    public static bool ShouldFallbackToCopy(Exception ex)
    {
        if (ex == null)
            return false;
        return ex.HResult == unchecked((int)0x80070011);
    }

    private static bool SourceStillPresent(string source, bool isDirectory)
    {
        return isDirectory ? Directory.Exists(source) : File.Exists(source);
    }

    private static void Note(MoveJournalWriter? journal, string stage, string source, string target, string staging, string detail)
    {
        try
        {
            journal?.Invoke(stage, source, target, staging, string.Empty, detail);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex.Message;
        }
    }

    private enum SourceCheck
    {
        Unknown,
        Intact,
        Changed
    }

    private SourceCheck RecheckSource(string source, bool isDirectory, List<TreeNode> snapshot)
    {
        try
        {
            var now = Capture(source, isDirectory, CancellationToken.None);
            return SameSnapshot(snapshot, now) ? SourceCheck.Intact : SourceCheck.Changed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            _ = ex.Message;
            return SourceCheck.Unknown;
        }
    }

    private static string ApplySourceState(string remark, SourceCheck check, out bool intact)
    {
        if (check == SourceCheck.Intact)
        {
            intact = true;
            return L.Format("Phrase.TheSnapshotWasCheckedAgainThe", remark);
        }

        intact = false;
        return check == SourceCheck.Changed
            ?L.Format("Phrase.TheSourceDoesNotMatchThe", remark):L.Format("Phrase.TheSourceStateIsUnconfirmedCheck", remark);
    }

    private static string KeptStagingRemark(string action, string staging)
    {
        if (!StagingHasFile(staging))
            return action;
        return L.Format("Phrase.TheCopyThatWasLeftCould", action, staging, action);
    }

    private static void DropEmptyStaging(string stagingRoot)
    {
        if (StagingHasFile(stagingRoot))
            return;
        CleanupStagingRoot(stagingRoot);
    }

    private static bool StagingHasFile(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            if (File.Exists(path) && !Directory.Exists(path))
                return true;
            if (!Directory.Exists(path))
                return false;
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                if (StagingHasFile(entry))
                    return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void CleanupStagingRoot(string stagingRoot)
    {
        TryDeleteEmpty(stagingRoot);
        var parent = Path.GetDirectoryName(stagingRoot);
        if (!string.IsNullOrWhiteSpace(parent) && parent.EndsWith(".dfo-staging", StringComparison.OrdinalIgnoreCase))
            TryDeleteEmpty(parent);
    }

    private static void TryDeleteEmpty(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex.Message;
        }
    }

    private static string Sanitize(string value)
    {
        var cleaned = new string(value.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch)).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "batch" : cleaned;
    }

    private long _progressTick;
    private string _progressStage = string.Empty;
    private string _progressFile = string.Empty;

    private void Report(IProgress<MoveProgressInfo>? progress, string itemName, MoveStage stage, string current, long done, long total)
    {
        var stageName = stage.ToString();
        var now = Environment.TickCount64;
        var changed = !string.Equals(stageName, _progressStage, StringComparison.Ordinal);
        var fileChanged = !string.Equals(current ?? string.Empty, _progressFile, StringComparison.OrdinalIgnoreCase);
        var finishedBytes = total > 0 && done >= total;
        if (!changed && !fileChanged && !finishedBytes && now - _progressTick < 120)
            return;
        _progressTick = now;
        _progressStage = stageName;
        _progressFile = current ?? string.Empty;
        progress?.Report(new MoveProgressInfo
        {
            ItemName = itemName,
            Stage = stageName,
            StageCode = stage,
            CurrentFile = current ?? string.Empty,
            BytesDone = done,
            BytesTotal = total
        });
    }

    private static SafeMoveResult Partial(string source, bool isDirectory, string destination, HashResult hash, string sourceVolume, string targetVolume, CleanupFailure failure, TreeNode? root, bool archiveReverified)
    {
        var remark = CleanupRemark(source, isDirectory, failure, archiveReverified);
        return new SafeMoveResult
        {
            Status = ItemStatus.PartialComplete,
            Method = MoveMethod.CrossVolumeVerifiedCopy,
            Stage = MoveStages.Partial,
            ActualTargetPath = destination,
            ContentHash = hash.Hash,
            FileCount = hash.FileCount,
            TotalBytes = hash.TotalBytes,
            SourceDeleted = false,
            SourceIntact = false,
            Error = failure.Format(),
            Remark = string.IsNullOrWhiteSpace(remark) ? failure.Text : remark,
            FailureCode = failure.Code,
            FailureDetail = failure.Format(),
            SourceVolumeId = sourceVolume,
            TargetVolumeId = targetVolume,
            SourceVolumeSerial = root?.VolumeSerial ?? 0,
            SourceFileIndex = root?.FileIndex ?? 0,
            ZoneToken = root?.ZoneToken ?? string.Empty,
            AclDigest = root?.AclDigest ?? string.Empty
        };
    }

    private static bool SourceStillMatches(string source, bool isDirectory, List<TreeNode> snapshot, HashResult expected, CancellationToken cancellationToken)
    {
        try
        {
            if (NativeFileSystem.IsReparsePoint(source))
                return false;
            var now = Capture(source, isDirectory, cancellationToken);
            return SameSnapshot(snapshot, now) && TreeMatches(source, isDirectory, expected, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TreeMatches(string path, bool isDirectory, HashResult expected, CancellationToken cancellationToken)
    {
        if (NativeFileSystem.IsReparsePoint(path))
            return false;
        var hash = HashTree(path, isDirectory, cancellationToken);
        return string.Equals(hash.Hash, expected.Hash, StringComparison.OrdinalIgnoreCase)
               && hash.FileCount == expected.FileCount
               && hash.TotalBytes == expected.TotalBytes;
    }

    private static List<TreeNode> WithHashes(List<TreeNode> nodes, HashResult hashed)
    {
        var copy = new List<TreeNode>(nodes.Count);
        foreach (var node in nodes)
        {
            hashed.Files.TryGetValue(node.Relative, out var hash);
            var zone = "?";
            var acl = "?";
            if (hashed.Seals.TryGetValue(node.Relative, out var seal) && !string.IsNullOrEmpty(seal.Zone) && !string.IsNullOrEmpty(seal.Acl))
            {
                zone = seal.Zone;
                acl = seal.Acl;
            }

            copy.Add(node with
            {
                ContentHash = node.IsDirectory ? string.Empty : hash ?? string.Empty,
                ZoneToken = zone,
                AclDigest = acl
            });
        }

        return copy;
    }

    private static void DiagnoseSide(string source, string destination, TreeNode node, string stage, string relative)
    {
        var (code, side, text) = ClassifySide(source, destination, node);
        DeleteDiagnosis.Set(code, text, stage, side, relative, 0);
    }

    private static (string Code, CleanupSide Side, string Text) ClassifySide(string source, string destination, TreeNode node)
    {
        if (string.IsNullOrWhiteSpace(node.ZoneToken) || node.ZoneToken == "?" || string.IsNullOrWhiteSpace(node.AclDigest) || node.AclDigest == "?")
            return (CleanupCodes.DirectoryStreamUnknown, CleanupSide.None, L.Get("Cleanup.StreamsUnknown"));
        if (NativeFileSystem.InspectStreams(source) is StreamInspection.Other or StreamInspection.Unreadable or StreamInspection.NotSupported)
            return (CleanupCodes.DirectoryStreamUnknown, CleanupSide.Source, L.Get("Cleanup.StreamsChanged"));
        if (NativeFileSystem.InspectStreams(destination) is StreamInspection.Other or StreamInspection.Unreadable or StreamInspection.NotSupported)
            return (CleanupCodes.DirectoryStreamUnknown, CleanupSide.Destination, L.Get("Cleanup.StreamsChanged"));
        var sourceZone = NativeFileSystem.ZoneToken(source);
        var destinationZone = NativeFileSystem.ZoneToken(destination);
        if (sourceZone == "?" || destinationZone == "?" || !string.Equals(sourceZone, node.ZoneToken, StringComparison.Ordinal) || !string.Equals(destinationZone, node.ZoneToken, StringComparison.Ordinal))
            return (CleanupCodes.DirectoryStreamUnknown, CleanupSide.None, L.Get("Cleanup.StreamsChanged"));
        var sourceAcl = NativeFileSystem.GetDaclDigest(source);
        var destinationAcl = NativeFileSystem.GetDaclDigest(destination);
        if (string.IsNullOrEmpty(sourceAcl) || !string.Equals(sourceAcl, node.AclDigest, StringComparison.Ordinal))
            return (CleanupCodes.SourceAccessDenied, CleanupSide.Source, L.Get("Cleanup.SourceAcl"));
        if (string.IsNullOrEmpty(destinationAcl) || !string.Equals(destinationAcl, node.AclDigest, StringComparison.Ordinal))
            return (CleanupCodes.DestinationMetadataChanged, CleanupSide.Destination, L.Get("Cleanup.DestinationAcl"));
        return (CleanupCodes.UnknownCleanupFailure, CleanupSide.None, L.Get("Cleanup.Unrecorded"));
    }

    private static bool SideStillMatches(string source, string destination, TreeNode node)
    {
        if (string.IsNullOrWhiteSpace(node.ZoneToken) || node.ZoneToken == "?" || string.IsNullOrWhiteSpace(node.AclDigest) || node.AclDigest == "?")
            return false;
        if (NativeFileSystem.InspectStreams(source) is StreamInspection.Other or StreamInspection.Unreadable or StreamInspection.NotSupported)
            return false;
        if (NativeFileSystem.InspectStreams(destination) is StreamInspection.Other or StreamInspection.Unreadable or StreamInspection.NotSupported)
            return false;
        var sourceZone = NativeFileSystem.ZoneToken(source);
        var destinationZone = NativeFileSystem.ZoneToken(destination);
        if (sourceZone == "?" || destinationZone == "?" || !string.Equals(sourceZone, node.ZoneToken, StringComparison.Ordinal) || !string.Equals(destinationZone, node.ZoneToken, StringComparison.Ordinal))
            return false;
        var sourceAcl = NativeFileSystem.GetDaclDigest(source);
        var destinationAcl = NativeFileSystem.GetDaclDigest(destination);
        if (string.IsNullOrEmpty(sourceAcl) || string.IsNullOrEmpty(destinationAcl))
            return false;
        return string.Equals(sourceAcl, node.AclDigest, StringComparison.Ordinal)
               && string.Equals(destinationAcl, node.AclDigest, StringComparison.Ordinal);
    }

    private static bool DestinationStable(string destination, NativeFileSystem.FileIdentity expected)
    {
        var now = NativeFileSystem.TryGetIdentity(destination);
        if (now == null || now.Value != expected)
            return false;
        var cursor = destination;
        for (var i = 0; i < 8 && !string.IsNullOrEmpty(cursor); i++)
        {
            if (NativeFileSystem.IsReparsePoint(cursor))
                return false;
            var parent = Path.GetDirectoryName(cursor);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, cursor, StringComparison.OrdinalIgnoreCase))
                break;
            cursor = parent;
        }

        return true;
    }

    private static bool TryDeleteVerified(
        string source,
        string destination,
        bool isDirectory,
        List<TreeNode> snapshot,
        Dictionary<string, NativeFileSystem.FileIdentity> destinationIds,
        HashResult expectedHash,
        SafeMoveHooks? hooks,
        CancellationToken cancellationToken)
    {
        DeleteDiagnosis.Clear();
        var expected = new HashSet<string>(snapshot.Select(x => x.Relative), StringComparer.OrdinalIgnoreCase);
        var index = new Dictionary<string, TreeNode>(snapshot.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var node in snapshot)
            index[node.Relative + "\n" + node.IsDirectory] = node;
        var rootKey = "\n" + isDirectory;
        if (!destinationIds.TryGetValue(rootKey, out var rootId) || !DestinationStable(destination, rootId))
        {
            DeleteDiagnosis.Set(CleanupCodes.DestinationMetadataChanged, L.Get("Phrase.DestinationIdentityDoesNotMatch"), L.Get("Phrase.DestinationCheckBeforeDelete"), CleanupSide.Destination, string.Empty, 0);
            return false;
        }

        if (isDirectory)
        {
            foreach (var node in snapshot.Where(x => x.IsDirectory))
            {
                var sourcePath = Combine(source, node.Relative);
                var destinationPath = Combine(destination, node.Relative);
                if (!destinationIds.TryGetValue(node.Relative + "\n" + true, out var destinationIdentity))
                {
                    DeleteDiagnosis.Set(CleanupCodes.DestinationMetadataChanged, L.Get("Phrase.DestinationIdentityDoesNotMatch"), L.Get("Phrase.PreDeleteInspection"), CleanupSide.Destination, node.Relative, 0);
                    return false;
                }

                var ready = NativeFileSystem.PrepareDirectoryRemoval(
                    sourcePath,
                    new NativeFileSystem.FileIdentity(node.VolumeSerial, node.FileIndex),
                    destinationPath,
                    destinationIdentity,
                    node.ZoneToken,
                    node.AclDigest,
                    node.Relative);
                if (ready != LockedDeleteResult.Ready)
                    return false;
            }
        }

        return DeleteMatched(source, destination, isDirectory, string.Empty, expected, index, destinationIds, expectedHash, hooks, cancellationToken);
    }

    private static bool DeleteMatched(
        string path,
        string destinationRoot,
        bool isDirectory,
        string relative,
        HashSet<string> expected,
        Dictionary<string, TreeNode> snapshot,
        Dictionary<string, NativeFileSystem.FileIdentity> destinationIds,
        HashResult expectedHash,
        SafeMoveHooks? hooks,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (NativeFileSystem.IsReparsePoint(path))
        {
            DeleteDiagnosis.Set(CleanupCodes.SourceIdentityChanged, L.Get("Cleanup.SourceReparse"), "pre-delete", CleanupSide.Source, string.Empty, 0);
            return false;
        }

        if (!snapshot.TryGetValue(relative + "\n" + isDirectory, out var node))
        {
            DeleteDiagnosis.Set(CleanupCodes.SourceIdentityChanged, L.Get("Cleanup.IdentityMismatch"), "pre-delete", CleanupSide.Source, string.Empty, 0);
            return false;
        }

        hooks?.BeforeDeleteEntry?.Invoke(path);
        if (NativeFileSystem.IsReparsePoint(path))
        {
            DeleteDiagnosis.Set(CleanupCodes.SourceIdentityChanged, L.Get("Cleanup.SourceReparse"), "pre-delete", CleanupSide.Source, string.Empty, 0);
            return false;
        }

        if (!isDirectory)
        {
            if (string.IsNullOrWhiteSpace(node.ContentHash))
            {
                DeleteDiagnosis.Set(CleanupCodes.NewContentDetected, L.Get("Cleanup.ContentChanged"), "pre-delete", CleanupSide.Source, string.Empty, 0);
                return false;
            }

            if (!destinationIds.TryGetValue(relative + "\n" + false, out var destinationIdentity))
            {
                DeleteDiagnosis.Set(CleanupCodes.DestinationMetadataChanged, L.Get("Cleanup.DestinationIdentity"), "pre-delete", CleanupSide.Destination, string.Empty, 0);
                return false;
            }
            var destination = string.IsNullOrEmpty(relative) ? destinationRoot : Path.Combine(destinationRoot, relative);
            if (!SideStillMatches(path, destination, node))
            {
                DiagnoseSide(path, destination, node, "pre-delete", node.Relative);
                return false;
            }

            if (!DestinationStable(destination, destinationIdentity))
            {
                DeleteDiagnosis.Set(CleanupCodes.DestinationMetadataChanged, L.Get("Cleanup.DestinationIdentity"), "pre-delete", CleanupSide.Destination, string.Empty, 0);
                return false;
            }
            hooks?.AfterSideCheck?.Invoke(path);
            var sourceIdentity = new NativeFileSystem.FileIdentity(node.VolumeSerial, node.FileIndex);
            var gate = NativeFileSystem.TryVerifyAndDelete(path, destination, sourceIdentity, destinationIdentity, node.Length, node.ContentHash, node.ZoneToken, node.AclDigest, cancellationToken);
            return gate == LockedDeleteResult.Deleted;
        }

        List<string> children;
        try
        {
            children = Directory.EnumerateFileSystemEntries(path).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DeleteDiagnosis.Set(CodeFor(ex.HResult), L.Format("Cleanup.OtherWin32", ex.HResult & 0xFFFF), "pre-delete", CleanupSide.Source, string.Empty, ex.HResult & 0xFFFF);
            return false;
        }

        if (children.Any(child => !expected.Contains(ChildRelative(relative, child))))
        {
            DeleteDiagnosis.Set(CleanupCodes.NewContentDetected, L.Get("Cleanup.NewContent"), "pre-delete", CleanupSide.Source, string.Empty, 0);
            return false;
        }

        foreach (var child in children)
        {
            var childRelative = ChildRelative(relative, child);
            var attributes = File.GetAttributes(child);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                DeleteDiagnosis.Set(CleanupCodes.SourceIdentityChanged, L.Get("Cleanup.SourceReparse"), "pre-delete", CleanupSide.Source, string.Empty, 0);
                return false;
            }
            if (!DeleteMatched(child, destinationRoot, attributes.HasFlag(FileAttributes.Directory), childRelative, expected, snapshot, destinationIds, expectedHash, hooks, cancellationToken))
                return false;
        }

        if (HasUnexpected(path, relative, expected) || Directory.EnumerateFileSystemEntries(path).Any())
        {
            DeleteDiagnosis.Set(CleanupCodes.NewContentDetected, L.Get("Cleanup.NewContent"), "pre-delete", CleanupSide.Source, string.Empty, 0);
            return false;
        }

        var destinationDir = string.IsNullOrEmpty(relative) ? destinationRoot : Path.Combine(destinationRoot, relative);
        if (!SideStillMatches(path, destinationDir, node))
        {
            DiagnoseSide(path, destinationDir, node, "final-delete", node.Relative);
            return false;
        }
        hooks?.AfterSideCheck?.Invoke(path);
        if (!destinationIds.TryGetValue(relative + "\n" + true, out var directoryIdentity))
        {
            DeleteDiagnosis.Set(CleanupCodes.DestinationMetadataChanged, L.Get("Phrase.DestinationIdentityDoesNotMatch"), L.Get("Phrase.FinalDelete"), CleanupSide.Destination, relative, 0);
            return false;
        }

        for (var attempt = 0; attempt < 4; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (attempt > 0)
                {
                    if (HasUnexpected(path, relative, expected) || Directory.EnumerateFileSystemEntries(path).Any())
                    {
                        DeleteDiagnosis.Set(CleanupCodes.NewContentDetected, L.Get("Phrase.TheFolderContainsNewItems"), L.Get("Phrase.DeleteRetry"), CleanupSide.Source, relative, 0);
                        return false;
                    }

                    if (!TreeMatches(destinationRoot, true, expectedHash, cancellationToken))
                    {
                        DeleteDiagnosis.Set(CleanupCodes.DestinationMetadataChanged, L.Get("Phrase.TheDestinationChangedBeforeTheRetry"), L.Get("Phrase.DeleteRetry"), CleanupSide.Destination, relative, 0);
                        return false;
                    }

                    if (!SideStillMatches(path, destinationDir, node))
                    {
                        DiagnoseSide(path, destinationDir, node, "delete-retry", relative);
                        return false;
                    }

                    if (cancellationToken.WaitHandle.WaitOne(200))
                        cancellationToken.ThrowIfCancellationRequested();
                }

                if (!DestinationStable(destinationDir, directoryIdentity))
                {
                    DeleteDiagnosis.Set(CleanupCodes.DestinationMetadataChanged, L.Get("Phrase.DestinationIdentityDoesNotMatch"), L.Get("Phrase.FinalDelete"), CleanupSide.Destination, relative, 0);
                    return false;
                }

                var result = NativeFileSystem.TryDeleteDirectoryIfUnchanged(
                    path,
                    new NativeFileSystem.FileIdentity(node.VolumeSerial, node.FileIndex),
                    destinationDir,
                    directoryIdentity,
                    node.ZoneToken,
                    node.AclDigest);
                if (result == LockedDeleteResult.Deleted)
                    return NativeFileSystem.TryConfirmAbsent(path, out _);
                var code = DeleteDiagnosis.Peek().Code;
                if (code is not CleanupCodes.SourceDirectoryBusy and not CleanupCodes.DeletePending)
                    return false;
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33 or 303)
            {
                var win32 = ex.HResult & 0xFFFF;
                var code = win32 == 303 ? CleanupCodes.DeletePending : CleanupCodes.SourceDirectoryBusy;
                DeleteDiagnosis.Set(code,L.Format("Phrase.TheFolderIsInUseWin32", win32), L.Get("Phrase.FinalDelete"), CleanupSide.Source, relative, win32);
            }
        }

        return false;
    }

    private static string Combine(string root, string relative)
        => string.IsNullOrEmpty(relative) ? root : Path.Combine(root, relative);

    private static TreeNode? RootOf(List<TreeNode> snapshot)
        => snapshot.FirstOrDefault(x => x.Relative.Length == 0);

    private static CleanupFailure FinishCleanupFailure(string source, bool isDirectory)
    {
        _ = source;
        _ = isDirectory;
        return DeleteDiagnosis.Consume();
    }

    private static string CleanupRemark(string source, bool isDirectory, CleanupFailure failure, bool archiveReverified)
    {
        var detail = string.IsNullOrWhiteSpace(failure.Text) ? failure.Format() : failure.Text;
        if (!isDirectory)
        {
            var fileState = ProbeSource(source, false);
            return L.Format(fileState == true ? "Phrase.SourceContentWasNotFullyCleaned2" : "Phrase.SourceCleanupStateIsUnconfirmed2", detail);
        }

        var empty = ProbeSource(source, true);
        if (empty == null)
            return L.Format("Phrase.SourceCleanupStateIsUnconfirmed2", detail);
        if (empty == false)
            return L.Format("Phrase.SourceContentWasNotFullyCleaned2", detail);
        var archiveOk = archiveReverified && failure.Code != CleanupCodes.DestinationMetadataChanged;
        return L.Format("Phrase.Joined", (archiveOk ? L.Get("Phrase.OnlyAnEmptyFolderRemainsThe") : L.Get("Phrase.OnlyAnEmptyFolderRemains")), detail);
    }

    private static bool? ProbeSource(string source, bool isDirectory)
    {
        try
        {
            if (isDirectory)
            {
                if (!Directory.Exists(source))
                    return null;
                return !Directory.EnumerateFileSystemEntries(source).Any();
            }

            return File.Exists(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool HasUnexpected(string directory, string relative, HashSet<string> expected)
    {
        return Directory.EnumerateFileSystemEntries(directory).Any(child => !expected.Contains(ChildRelative(relative, child)));
    }

    private static string ChildRelative(string relative, string child)
    {
        var name = Path.GetFileName(child);
        return string.IsNullOrEmpty(relative) ? name : Path.Combine(relative, name);
    }

    private static string CodeFor(int hresult) => (hresult & 0xFFFF) switch
    {
        32 or 33 => CleanupCodes.SourceDirectoryBusy,
        5 => CleanupCodes.SourceAccessDenied,
        145 => CleanupCodes.NewContentDetected,
        303 => CleanupCodes.DeletePending,
        2 or 3 => CleanupCodes.SourceIdentityChanged,
        _ => CleanupCodes.UnknownCleanupFailure
    };

    private static void TryHideUndoStaging(string archiveRoot, string destination)
    {
        var destinationParent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(destinationParent))
            return;
        string archiveFull;
        string parentFull;
        try
        {
            archiveFull = Path.GetFullPath(archiveRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            parentFull = Path.GetFullPath(destinationParent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return;
        }

        if (!string.Equals(archiveFull, parentFull, StringComparison.OrdinalIgnoreCase))
            return;
        var stagingParent = Path.Combine(archiveRoot, ".dfo-staging");
        try
        {
            if (!Directory.Exists(stagingParent))
                return;
            var attributes = File.GetAttributes(stagingParent);
            if (!attributes.HasFlag(FileAttributes.Hidden))
                File.SetAttributes(stagingParent, attributes | FileAttributes.Hidden);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex.Message;
        }
    }

    private static SafeMoveResult Fail(string error, string stage, string sourceVolume, string targetVolume, bool sourceIntact = false, int hresult = 0)
    {
        return new SafeMoveResult
        {
            Status = ItemStatus.Failed,
            Stage = stage,
            Error = error,
            Remark = error,
            SourceIntact = sourceIntact,
            SourceVolumeId = sourceVolume,
            TargetVolumeId = targetVolume,
            HResult = hresult
        };
    }

    private readonly record struct Seal(string Zone, string Acl);

    private sealed record TreeNode(bool IsDirectory, string Relative, long Length, long Ticks, uint VolumeSerial, ulong FileIndex, string ContentHash, string ZoneToken = "", string AclDigest = "");

    private sealed record HashResult(string Hash, int FileCount, long TotalBytes, Dictionary<string, string> Files, Dictionary<string, Seal> Seals);
}
