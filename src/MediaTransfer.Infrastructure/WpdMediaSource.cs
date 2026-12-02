using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MediaTransfer.Core;

namespace MediaTransfer.Infrastructure;

public interface IMediaThumbnailSource
{
    Task<byte[]> ReadThumbnailAsync(MediaAsset asset, CancellationToken token);
}

public sealed class WpdMediaSource(string workerPath) : IMediaSource, IMediaThumbnailSource
{
    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private Process Start(params string[] arguments)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("WPD requires Windows.");
        if (!File.Exists(workerPath)) throw new SourceFailure("WorkerMissing", false);
        var info = new ProcessStartInfo(Path.GetFullPath(workerPath))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = false
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        var process = Process.Start(info) ?? throw new SourceFailure("WorkerStartFailed", false);
        try { WorkerJob.Attach(process); }
        catch { Kill(process); process.Dispose(); throw; }
        return process;
    }
    internal static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
    private async IAsyncEnumerable<T> Lines<T>(string[] args, [EnumeratorCancellation] CancellationToken token)
    {
        using var process = Start(args);
        using var registration = token.Register(() => Kill(process));
        // Error output is drained concurrently to avoid full-pipe deadlocks.
        var errors = process.StandardError.ReadToEndAsync(token);
        try
        {
            while (true)
            {
                string? line;
                try { line = await process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(60), token); }
                catch (TimeoutException) { throw new SourceFailure("DeviceTimeout"); }
                if (line == null) break;
                if (line.Length > 256 * 1024) throw new SourceFailure("InvalidWorkerResponse", false);
                var value = JsonSerializer.Deserialize<T>(line, Json);
                if (value == null) throw new SourceFailure("InvalidWorkerResponse", false);
                yield return value;
            }
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(15), token);
            var errorText = await errors;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw Failure(errorText);
        }
        finally
        {
            Kill(process);
            try { await errors; } catch (OperationCanceledException) { }
        }
    }
    public IAsyncEnumerable<DeviceInfo> DiscoverAsync(CancellationToken token) => Lines<DeviceInfo>(["devices"], token);
    public IAsyncEnumerable<MediaAsset> ScanAsync(DeviceInfo device, CancellationToken token) =>
        Lines<MediaAsset>(["scan", device.Id, device.Name], token);

    public Task<SourceRead> OpenAsync(MediaAsset asset, CancellationToken token) =>
        OpenReadAsync(asset, ["stream", asset.DeviceId, asset.PersistentId, asset.SourcePath, asset.DeviceName], token);

    public async Task<byte[]> ReadThumbnailAsync(MediaAsset asset, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            await using var read = await OpenReadAsync(asset,
                ["thumbnail", asset.DeviceId, asset.PersistentId, asset.SourcePath, asset.DeviceName, asset.ObjectId], timeout.Token);
            using var bytes = new MemoryStream();
            byte[] buffer = new byte[32768];
            int count;
            while ((count = await read.Stream.ReadAsync(buffer.AsMemory(), timeout.Token)) != 0)
            {
                if (bytes.Length + count > 4 * 1024 * 1024) throw new SourceFailure("ThumbnailTooLarge", false);
                bytes.Write(buffer, 0, count);
            }
            await read.CompleteAsync(timeout.Token);
            return bytes.ToArray();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new SourceFailure("DeviceTimeout"); }
    }

    private async Task<SourceRead> OpenReadAsync(MediaAsset asset, string[] args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var process = Start(args);
        using var waitingForHeader = token.Register(() => Kill(process));
        try
        {
            var header = await process.StandardError.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(60), token);
            if (header == null) throw new SourceFailure("SourceUnavailable");
            using var document = JsonDocument.Parse(header);
            if (document.RootElement.TryGetProperty("error", out _)) throw Failure(header);
            var current = JsonSerializer.Deserialize<MediaAsset>(header, Json) ?? throw new SourceFailure("InvalidWorkerResponse", false);
            if (current.Size != asset.Size || current.FileName != asset.FileName ||
                current.Created != asset.Created || current.Modified != asset.Modified ||
                current.PersistentId != asset.PersistentId || current.DeviceId != asset.DeviceId)
                throw new SourceFailure("SourceChangedRescanRequired", false);
            return new WorkerRead(process, token);
        }
        catch (TimeoutException) { Kill(process); process.Dispose(); throw new SourceFailure("DeviceTimeout"); }
        catch { Kill(process); process.Dispose(); throw; }
    }
    internal static SourceFailure Failure(string text)
    {
        // Map only known codes, never expose arbitrary device-controlled text.
        if (text.Contains("80070005", StringComparison.OrdinalIgnoreCase)) return new("AccessUnavailableUnlockTrust", false);
        if (text.Contains("8007048F", StringComparison.OrdinalIgnoreCase) || text.Contains("8007001F", StringComparison.OrdinalIgnoreCase))
            return new("DisconnectedReconnectAndRescan");
        if (text.Contains("SourceChanged", StringComparison.Ordinal) || text.Contains("IdentityChanged", StringComparison.Ordinal)) return new("SourceChangedRescanRequired", false);
        if (text.Contains("ThumbnailUnavailable", StringComparison.Ordinal) || text.Contains("ThumbnailTooLarge", StringComparison.Ordinal))
            return new("ThumbnailUnavailable", false);
        if (text.Contains("MediaUnavailable", StringComparison.Ordinal)) return new("MediaUnavailableRescan", false);
        if (text.Contains("SizeUnavailable", StringComparison.Ordinal)) return new("SizeUnavailable", false);
        return new("DeviceReadFailedReconnectAndRescan");
    }
    private sealed class WorkerRead : SourceRead
    {
        private readonly Process process;
        private readonly CancellationTokenRegistration cancellation;
        private readonly Task<string> errors;
        private readonly Stream input;
        public WorkerRead(Process process, CancellationToken token)
        {
            this.process = process;
            cancellation = token.Register(() => Kill(process));
            errors = process.StandardError.ReadToEndAsync();
            input = new TimedReadStream(process.StandardOutput.BaseStream);
        }
        public override Stream Stream => input;
        public override async Task CompleteAsync(CancellationToken token)
        {
            try { await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(30), token); }
            catch (TimeoutException) { throw new SourceFailure("DeviceTimeout"); }
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw Failure(await errors);
        }
        public override async ValueTask DisposeAsync()
        {
            cancellation.Dispose();
            Kill(process);
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
            await input.DisposeAsync();
            process.Dispose();
            // Observe the drain even on failure/cancel.
            try { await errors; } catch (IOException) { }
        }
    }
    private sealed class TimedReadStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try { return await inner.ReadAsync(buffer, timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new SourceFailure("DeviceTimeout"); }
            catch (IOException) { throw new SourceFailure("SourceReadFailed"); }
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
