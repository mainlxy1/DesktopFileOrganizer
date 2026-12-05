using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DesktopFileOrganizer.Models;

/// <summary>
///  *Text 
/// </summary>
public sealed class FileMoveItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private ItemStatus _statusCode = ItemStatus.PendingMove;
    private string _remark = string.Empty;
    private string _targetPath = string.Empty;
    private string _errorMessage = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public string Name { get; set; } = string.Empty;

    public ItemKind Kind { get; set; } = ItemKind.File;

    public string Extension { get; set; } = string.Empty;

    public string CategoryKey { get; set; } = string.Empty;

    public string ArchiveSegment { get; set; } = string.Empty;

    public string CategoryName { get; set; } = string.Empty;

    public string SourcePath { get; set; } = string.Empty;

    public string TargetPath
    {
        get => _targetPath;
        set => SetField(ref _targetPath, value);
    }

    public ItemStatus StatusCode
    {
        get => _statusCode;
        set
        {
            if (SetField(ref _statusCode, value))
                OnPropertyChanged(nameof(StatusText));
        }
    }

    public ProtectionDisposition Disposition { get; set; } = ProtectionDisposition.Allow;

    public ProtectionRule Rule { get; set; } = ProtectionRule.None;

    public bool UserConfirmed { get; set; }

    public bool FullScanAccepted { get; set; }

    public string Remark
    {
        get => _remark;
        set => SetField(ref _remark, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set => SetField(ref _errorMessage, value);
    }

    public long SizeBytes { get; set; } = -1;

    public DateTime? ModifiedAtUtc { get; set; }

    public int FileCount { get; set; }

    public string FingerprintHash { get; set; } = string.Empty;

    public long FingerprintLength { get; set; }

    public long FingerprintTicks { get; set; }

    public int FingerprintEntries { get; set; }

    public long FingerprintTotalBytes { get; set; }

    public MoveMethod MoveMethod { get; set; } = MoveMethod.None;

    public string Stage { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;

    public string FailureCode { get; set; } = string.Empty;

    public string FailureDetail { get; set; } = string.Empty;

    public uint SourceVolumeSerial { get; set; }

    public ulong SourceFileIndex { get; set; }

    public string ZoneToken { get; set; } = string.Empty;

    public string AclDigest { get; set; } = string.Empty;

    public bool SourceDeleted { get; set; }

    public bool SourceIntact { get; set; }

    public string PlannedTargetPath { get; set; } = string.Empty;

    public string StatusText => ItemStatusText.ToText(StatusCode);

    public string SizeText => SizeBytes < 0 ? L.Get("Size.Unknown") : ByteSize.Format(SizeBytes);

    public string ModifiedText => ModifiedAtUtc.HasValue
        ? ModifiedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
        : string.Empty;

    public string KindText => ItemStatusText.KindText(Kind);

    public bool SelectionLocked =>
        Disposition == ProtectionDisposition.Protect
        || StatusCode is ItemStatus.Success or ItemStatus.PartialComplete or ItemStatus.Skipped or ItemStatus.Cancelled or ItemStatus.Failed or ItemStatus.Protected or ItemStatus.NeedsFullScan;

    public FileMoveItem Clone()
    {
        return new FileMoveItem
        {
            Id = Id,
            IsSelected = IsSelected,
            Name = Name,
            Kind = Kind,
            Extension = Extension,
            CategoryKey = CategoryKey,
            ArchiveSegment = ArchiveSegment,
            CategoryName = CategoryName,
            SourcePath = SourcePath,
            TargetPath = TargetPath,
            StatusCode = StatusCode,
            Disposition = Disposition,
            Rule = Rule,
            UserConfirmed = UserConfirmed,
            FullScanAccepted = FullScanAccepted,
            Remark = Remark,
            ErrorMessage = ErrorMessage,
            SizeBytes = SizeBytes,
            ModifiedAtUtc = ModifiedAtUtc,
            FileCount = FileCount,
            FingerprintHash = FingerprintHash,
            FingerprintLength = FingerprintLength,
            FingerprintTicks = FingerprintTicks,
            FingerprintEntries = FingerprintEntries,
            FingerprintTotalBytes = FingerprintTotalBytes,
            MoveMethod = MoveMethod,
            Stage = Stage,
            ContentHash = ContentHash,
            FailureCode = FailureCode,
            FailureDetail = FailureDetail,
            SourceVolumeSerial = SourceVolumeSerial,
            SourceFileIndex = SourceFileIndex,
            ZoneToken = ZoneToken,
            AclDigest = AclDigest,
            SourceDeleted = SourceDeleted,
            SourceIntact = SourceIntact,
            PlannedTargetPath = PlannedTargetPath
        };
    }

    public bool FingerprintEquals(FileMoveItem other)
    {
        return FingerprintLength == other.FingerprintLength
               && FingerprintTicks == other.FingerprintTicks
               && FingerprintEntries == other.FingerprintEntries
               && FingerprintTotalBytes == other.FingerprintTotalBytes
               && string.Equals(FingerprintHash, other.FingerprintHash, StringComparison.OrdinalIgnoreCase);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class ByteSize
{
    public static string Format(long bytes)
    {
        if (bytes < 0)
            return L.Get("Size.Unknown");
        if (bytes < 1024)
            return bytes + " B";

        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = "B";
        foreach (var name in units)
        {
            value /= 1024;
            unit = name;
            if (value < 1024)
                break;
        }

        return value.ToString("0.##") + " " + unit;
    }
}
