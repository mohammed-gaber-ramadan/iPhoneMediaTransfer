using System.Security.Cryptography;

namespace MediaTransfer.Core;

public sealed class StreamVerification : IDisposable
{
    private readonly IncrementalHash? full;
    private readonly List<(long Start, int Length, IncrementalHash Hash)> windows = [];
    private long position;
    public StreamVerification(long length, VerificationMode mode, bool needFullHash)
    {
        if (mode == VerificationMode.Maximum || needFullHash)
            full = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (mode == VerificationMode.Standard)
        {
            int size = (int)Math.Min(length, 64 * 1024);
            foreach (long start in new[] { 0L, Math.Max(0, length / 2 - size / 2), Math.Max(0, length - size) }.Distinct())
                windows.Add((start, size, IncrementalHash.CreateHash(HashAlgorithmName.SHA256)));
        }
    }
    public void Append(ReadOnlySpan<byte> bytes)
    {
        full?.AppendData(bytes);
        foreach (var window in windows)
        {
            long first = Math.Max(position, window.Start);
            long end = Math.Min(position + bytes.Length, window.Start + window.Length);
            if (end > first) window.Hash.AppendData(bytes.Slice((int)(first - position), (int)(end - first)));
        }
        position = checked(position + bytes.Length);
    }
    public async Task<string?> VerifyAsync(string path, long expected, VerificationMode mode, CancellationToken token)
    {
        if (position != expected || new FileInfo(path).Length != expected) throw new IOException("SizeMismatch");
        await using var disk = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        foreach (var window in windows)
        {
            disk.Position = window.Start;
            var buffer = new byte[window.Length];
            await disk.ReadExactlyAsync(buffer, token);
            if (!CryptographicOperations.FixedTimeEquals(window.Hash.GetHashAndReset(), SHA256.HashData(buffer)))
                throw new IOException("SampleMismatch");
        }
        string? incoming = full == null ? null : Convert.ToHexString(full.GetHashAndReset());
        if (mode == VerificationMode.Maximum)
        {
            disk.Position = 0;
            var local = Convert.ToHexString(await SHA256.HashDataAsync(disk, token));
            if (!string.Equals(incoming, local, StringComparison.Ordinal)) throw new IOException("ChecksumMismatch");
        }
        return incoming;
    }
    public static async Task<string> HashFileAsync(string path, CancellationToken token)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token));
    }
    public void Dispose() { full?.Dispose(); foreach (var w in windows) w.Hash.Dispose(); }
}

public sealed class SourceFailure(string code, bool transient = true) : IOException(code)
{
    public string Code { get; } = code;
    public bool Transient { get; } = transient;
}
