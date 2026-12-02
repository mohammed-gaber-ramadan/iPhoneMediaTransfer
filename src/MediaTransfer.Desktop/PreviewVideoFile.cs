using System.IO;
using MediaTransfer.Core;

namespace MediaTransfer.Desktop;

internal sealed class PreviewVideoFile : IDisposable
{
    internal const long Limit = 512L * 1024 * 1024;
    private const long Reserve = 128L * 1024 * 1024;
    private static readonly string[] Extensions = [".mp4", ".mov", ".m4v", ".avi", ".wmv", ".mkv", ".mts", ".m2ts", ".3gp"];
    private readonly FileStream lease;
    public string FilePath { get; }
    private PreviewVideoFile(string path, FileStream lease) { FilePath = path; this.lease = lease; }

    public static bool IsSupported(MediaAsset asset) =>
        asset.Kind == "Video" && asset.Size is > 0 and <= Limit &&
        Extensions.Contains(Path.GetExtension(asset.FileName), StringComparer.OrdinalIgnoreCase);

    public static async Task<PreviewVideoFile> PrepareAsync(IMediaSource source, MediaAsset asset, CancellationToken token)
    {
        if (!IsSupported(asset)) throw new IOException("PreviewUnsupported");
        token.ThrowIfCancellationRequested();
        var directory = Path.Combine(Path.GetTempPath(), "iPhoneMediaTransfer.VideoPreview");
        Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, "active.lock");
        DestinationPaths.RejectReparseAncestors(lockPath);
        FileStream lease;
        try { lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33) { throw new IOException("PreviewInUse", e); }

        var path = Path.Combine(directory, "preview" + Path.GetExtension(asset.FileName).ToLowerInvariant());
        var created = false;
        try
        {
            // A single slot bounds disk use across windows. Clean exact preview filenames
            // left by an interrupted player only while holding the slot's exclusive lock.
            foreach (var extension in Extensions)
            {
                var previous = Path.Combine(directory, "preview" + extension);
                DestinationPaths.RejectReparseAncestors(previous);
                File.Delete(previous);
            }
            var expected = asset.Size!.Value;
            var drive = new DriveInfo(Path.GetPathRoot(directory)!);
            if (drive.AvailableFreeSpace < expected + Reserve) throw new IOException("PreviewSpace");
            await using var read = await source.OpenAsync(asset, token).ConfigureAwait(false);
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                byte[] buffer = new byte[128 * 1024];
                long total = 0;
                int count;
                while ((count = await read.Stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
                {
                    if (count > expected - total) throw new IOException("PreviewIncomplete");
                    await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    total += count;
                }
                if (total != expected) throw new IOException("PreviewIncomplete");
            }
            await read.CompleteAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new PreviewVideoFile(path, lease);
        }
        catch
        {
            try { if (created) TryDelete(path); }
            finally { lease.Dispose(); }
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { } // The media decoder may still be releasing its handle.
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        try { TryDelete(FilePath); }
        finally { lease.Dispose(); }
    }
}
