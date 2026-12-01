using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MediaTransfer.Core;

public sealed record DeviceInfo(string Id, string Name, string Manufacturer);

public sealed record MediaAsset(
    string DeviceId, string DeviceName, string ObjectId, string PersistentId,
    string SourcePath, string FileName, long? Size, string? Created,
    string? Modified, string Kind, ulong? DurationMs, uint? Width, uint? Height,
    string? OrganizationKind = null, string? OrganizationDate = null)
{
    public string DisplaySize => Size is null ? "Unknown" : Size.Value >= 1_000_000_000
        ? $"{Size.Value / 1_000_000_000d:N1} GB" : Size.Value >= 1_000_000
            ? $"{Size.Value / 1_000_000d:N1} MB" : $"{Size.Value / 1_000d:N0} KB";
    // This is the driver-exposed storage folder, never an inferred iOS Photos album.
    public string SourceFolder
    {
        get
        {
            var path = SourcePath.Replace('\\', '/').TrimEnd('/');
            var fileSeparator = path.LastIndexOf('/');
            if (fileSeparator <= 0) return "Unassigned";
            var folderPath = path[..fileSeparator];
            var folderSeparator = folderPath.LastIndexOf('/');
            return folderSeparator >= 0 ? folderPath[(folderSeparator + 1)..] : folderPath;
        }
    }
    public string StableKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new[] { DeviceId, string.IsNullOrEmpty(PersistentId)
            ? "path:" + SourcePath : "puid:" + PersistentId, FileName,
            Size?.ToString(CultureInfo.InvariantCulture), Created, Modified }))));
    public DateTime? SourceDate => DateTime.TryParse(Created, CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var date) ? date : null;
    public bool StrongIdentity => !string.IsNullOrEmpty(PersistentId) &&
        (!string.IsNullOrEmpty(Created) || !string.IsNullOrEmpty(Modified));
}

public enum VerificationMode { Fast, Standard, Maximum }
public enum DuplicateMode { Smart, SkipExisting, Rename, Replace, Ask }
public enum CollisionChoice { Skip, Rename, Replace, Cancel }
public enum TransferStatus { Pending, Running, Completed, Skipped, Failed, Cancelled, Interrupted }
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<TransferOutcomeReason>))]
public enum TransferOutcomeReason { IndexedCopy, IdenticalContent, ExistingFilePolicy, UserSkipped, DuplicateMediaPolicy }

public sealed record TransferOptions(string Destination,
    string Pattern = "{MediaType}\\{Year}\\{Month} {MonthName}",
    VerificationMode Verification = VerificationMode.Standard,
    DuplicateMode Duplicates = DuplicateMode.Smart,
    long ReserveBytes = 2L * 1024 * 1024 * 1024,
    int BufferBytes = 1024 * 1024, int MaxAttempts = 2,
    bool KeepPartialFiles = false, bool OriginalsConfirmed = false,
    bool PreventSleep = true, bool IncludeDuplicateMediaCopies = true, string? AlbumFolderName = null);

public static class DuplicateSelection
{
    public static IReadOnlyList<MediaAsset> Apply(IEnumerable<MediaAsset> assets, bool includeDuplicates)
    {
        var distinct = assets.DistinctBy(a => a.StableKey).ToList();
        if (includeDuplicates) return distinct;
        return distinct.GroupBy(LogicalKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(a => a.SourcePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.PersistentId, StringComparer.OrdinalIgnoreCase).First())
            .ToList();
    }

    public static string LogicalKey(MediaAsset asset) => string.Join("\u001f",
        asset.FileName.Trim(), asset.Kind, asset.Size?.ToString(CultureInfo.InvariantCulture) ?? "",
        asset.Created ?? "", asset.Modified ?? "", asset.DurationMs?.ToString(CultureInfo.InvariantCulture) ?? "",
        asset.Width?.ToString(CultureInfo.InvariantCulture) ?? "", asset.Height?.ToString(CultureInfo.InvariantCulture) ?? "");
}

public sealed record BackupEntry(string Key, MediaAsset Asset, string Destination,
    long Size, long DestinationWriteTicks, string? Sha256, DateTimeOffset ImportedAt);
public sealed record TransferResult(MediaAsset Asset, TransferStatus Status,
    string? Destination, long Bytes, string? ErrorCode, double Seconds, TransferOutcomeReason? Reason = null);
public sealed record TransferProgress(string FileName, int FileIndex, int FileCount,
    long FileBytes, long FileSize, long CompletedBytes, long TotalBytes,
    long WireBytes, double CurrentMBps, double AverageMBps, double? EtaSeconds,
    int Completed, int Skipped, int Failed, string Stage, int AlreadyCopied = 0);

public interface IMediaSource
{
    IAsyncEnumerable<DeviceInfo> DiscoverAsync(CancellationToken token);
    IAsyncEnumerable<MediaAsset> ScanAsync(DeviceInfo device, CancellationToken token);
    Task<SourceRead> OpenAsync(MediaAsset asset, CancellationToken token);
}

public abstract class SourceRead : IAsyncDisposable
{
    public abstract Stream Stream { get; }
    public abstract Task CompleteAsync(CancellationToken token);
    public abstract ValueTask DisposeAsync();
}

public interface IBackupIndex
{
    Task<BackupEntry?> FindAsync(string key, string root, CancellationToken token, bool directChildrenOnly = false);
    Task RecordAsync(BackupEntry entry, CancellationToken token);
    Task JournalAsync(string jobId, MediaAsset asset, TransferStatus status,
        string? destination, string? errorCode, CancellationToken token);
    Task<IReadOnlyList<MediaAsset>> IncompleteAsync(string deviceId, CancellationToken token);
}

public sealed record StorageState(long AvailableBytes, string Format);
public interface IStorageProbe { StorageState Inspect(string path); }
public interface ITransferLog { void Event(string name, object fields); }

public sealed class PauseGate
{
    private readonly object sync = new();
    private TaskCompletionSource? waiting;
    public bool IsPaused { get { lock (sync) return waiting != null; } }
    public void Pause() { lock (sync) waiting ??= new(TaskCreationOptions.RunContinuationsAsynchronously); }
    public void Resume() { lock (sync) { waiting?.TrySetResult(); waiting = null; } }
    public Task WaitAsync(CancellationToken token)
    {
        lock (sync) return waiting?.Task.WaitAsync(token) ?? Task.CompletedTask;
    }
}
