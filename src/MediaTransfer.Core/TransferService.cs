using System.Buffers;
using System.Diagnostics;

namespace MediaTransfer.Core;

public sealed class TransferService(IMediaSource source, IBackupIndex index, IStorageProbe storage, ITransferLog log)
{
    public async Task<bool> IsBackedUpAsync(MediaAsset asset, string root, CancellationToken token) =>
        await FindBackedUpCopyAsync(asset, root, token) != null;

    public async Task<bool> IsBackedUpAsync(MediaAsset asset, TransferOptions options, CancellationToken token) =>
        await FindBackedUpCopyAsync(asset, options, token) != null;

    public Task<string?> FindBackedUpCopyAsync(MediaAsset asset, TransferOptions options, CancellationToken token) =>
        FindBackedUpCopyAsync(asset, DestinationPaths.BackupScope(options), token, directChildrenOnly: options.AlbumFolderName != null);

    private async Task<string?> FindBackedUpCopyAsync(MediaAsset asset, string root, CancellationToken token, bool directChildrenOnly = false)
    {
        if (!asset.StrongIdentity) return null;
        var entry = await index.FindAsync(asset.StableKey, root, token, directChildrenOnly);
        if (entry == null || !File.Exists(entry.Destination)) return null;
        DestinationPaths.EnsureUnderRoot(root, entry.Destination);
        DestinationPaths.RejectReparseAncestors(entry.Destination);
        var file = new FileInfo(entry.Destination);
        if (file.Length != asset.Size) return null;
        // Indexed metadata match is the fast mode. Detecting same-size, same-mtime
        // external corruption requires a separate hash audit, not a metadata claim.
        if (file.LastWriteTimeUtc.Ticks == entry.DestinationWriteTicks) return entry.Destination;
        return entry.Sha256 != null && await StreamVerification.HashFileAsync(entry.Destination, token) == entry.Sha256
            ? entry.Destination : null;
    }

    public async Task<IReadOnlyList<TransferResult>> RunAsync(IReadOnlyList<MediaAsset> selection,
        TransferOptions options, PauseGate pause, IProgress<TransferProgress>? progress,
        Func<string, Task<CollisionChoice>>? ask, CancellationToken token, Action<TransferResult>? onFileFinished = null,
        IReadOnlyList<MediaAsset>? duplicateContext = null)
    {
        if (!options.OriginalsConfirmed) throw new InvalidOperationException("ConfirmKeepOriginals");
        if (options.BufferBytes is < 65536 or > 4194304 || options.MaxAttempts is < 1 or > 3 || options.ReserveBytes < 0)
            throw new ArgumentException("InvalidTransferSettings");
        var assets = selection.DistinctBy(a => a.StableKey).ToList();
        var context = duplicateContext == null ? assets : duplicateContext.Concat(assets).DistinctBy(a => a.StableKey).ToList();
        var retainedKeys = options.IncludeDuplicateMediaCopies ? null :
            DuplicateSelection.Apply(context, false).Select(a => a.StableKey).ToHashSet();
        var toCopy = retainedKeys == null ? assets : assets.Where(a => retainedKeys.Contains(a.StableKey)).ToList();
        if (toCopy.Any(a => a.Kind is not ("Photo" or "Video"))) throw new IOException("UnsupportedMediaType");
        if (toCopy.Any(a => a.Size == null || a.Size < 0)) throw new IOException("SizeUnavailable");
        long total = 0;
        foreach (var a in toCopy) total = checked(total + a.Size!.Value);
        // Validate all paths before any writes.
        foreach (var a in toCopy) _ = DestinationPaths.Resolve(a, options);
        DestinationPaths.RejectReparseAncestors(options.Destination);
        Directory.CreateDirectory(options.Destination);
        DestinationPaths.RejectReparseAncestors(Path.Combine(options.Destination, ".imt-import.lock"));
        using var destinationLock = new FileStream(Path.Combine(options.Destination, ".imt-import.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var volume = storage.Inspect(options.Destination);
        if (volume.Format.Equals("FAT32", StringComparison.OrdinalIgnoreCase) && toCopy.Any(a => a.Size > uint.MaxValue))
            throw new IOException("Fat32FileLimit");
        if (volume.AvailableBytes < checked(total + options.ReserveBytes)) throw new IOException("InsufficientSpace");

        var results = new List<TransferResult>();
        var duplicateGroups = context.GroupBy(DuplicateSelection.LogicalKey, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
        var job = Guid.NewGuid().ToString("N");
        var clock = Stopwatch.StartNew();
        long wire = 0, resolved = 0, sampleWire = 0;
        double sampleSeconds = 0, currentSpeed = 0;
        int done = 0, skipped = 0, failed = 0, alreadyCopied = 0;
        foreach (var a in assets) await index.JournalAsync(job, a, TransferStatus.Pending, null, null, token);
        for (int i = 0; i < assets.Count; i++)
        {
            var asset = assets[i];
            var fileClock = Stopwatch.StartNew();
            string? final = null;
            var status = TransferStatus.Failed;
            TransferOutcomeReason? reason = null;
            string? error = null;
            long accepted = 0;
            void Report(long fileBytes, string stage, bool force = false)
            {
                var now = clock.Elapsed.TotalSeconds;
                if (!force && now - sampleSeconds < 0.2) return;
                var delta = now - sampleSeconds;
                if (delta > 0) currentSpeed = (wire - sampleWire) / delta / 1_000_000;
                sampleWire = wire; sampleSeconds = now;
                double average = now > 0 ? wire / now / 1_000_000 : 0;
                var remaining = Math.Max(0, total - resolved - fileBytes);
                progress?.Report(new(asset.FileName, i + 1, assets.Count, fileBytes, asset.Size.GetValueOrDefault(),
                    resolved, total, wire, currentSpeed, average,
                    average > 0 ? remaining / (average * 1_000_000) : null, done, skipped, failed, stage, alreadyCopied));
            }
            try
            {
                Report(0, pause.IsPaused ? "Paused between files" : "Preparing", true);
                await pause.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (retainedKeys != null && !retainedKeys.Contains(asset.StableKey))
                {
                    status = TransferStatus.Skipped;
                    reason = TransferOutcomeReason.DuplicateMediaPolicy;
                }
                else if (options.Duplicates == DuplicateMode.Smart && await FindBackedUpCopyAsync(asset, options, token) is string indexedCopy)
                {
                    status = TransferStatus.Skipped;
                    reason = TransferOutcomeReason.IndexedCopy;
                    final = indexedCopy;
                }
                else
                {
                    final = DestinationPaths.Resolve(asset, options);
                    var choice = options.Duplicates switch
                    {
                        DuplicateMode.SkipExisting => CollisionChoice.Skip,
                        DuplicateMode.Replace => CollisionChoice.Replace,
                        _ => CollisionChoice.Rename
                    };
                    var exists = File.Exists(final);
                    if (exists && options.Duplicates == DuplicateMode.Ask)
                        choice = ask == null ? throw new IOException("CollisionRequiresChoice") : await ask(final);
                    if (exists && choice == CollisionChoice.Cancel) throw new OperationCanceledException(token);
                    if (exists && choice == CollisionChoice.Skip)
                    {
                        status = TransferStatus.Skipped;
                        reason = options.Duplicates == DuplicateMode.Ask ? TransferOutcomeReason.UserSkipped : TransferOutcomeReason.ExistingFilePolicy;
                    }
                    else
                    {
                        // Compare unindexed collision bytes while importing. A cheap size
                        // match alone must not suppress a distinct photo with a reused name.
                        string? comparePath = null;
                        if (exists && options.Duplicates == DuplicateMode.Smart && new FileInfo(final).Length == asset.Size)
                        {
                            var keepSeparate = options.IncludeDuplicateMediaCopies &&
                                duplicateGroups.TryGetValue(DuplicateSelection.LogicalKey(asset), out var group) &&
                                await NeedsSeparateCopyAsync(asset, group, final, options, token);
                            if (!keepSeparate) comparePath = final;
                        }
                        if (exists && choice == CollisionChoice.Rename && comparePath == null)
                            final = DestinationPaths.UnusedName(final);
                        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
                        DestinationPaths.RejectReparseAncestors(final);
                        for (int attempt = 1; attempt <= options.MaxAttempts; attempt++)
                        {
                            var partial = Path.Combine(Path.GetDirectoryName(final)!, $".imt-{Guid.NewGuid():N}.partial");
                            try
                            {
                                await index.JournalAsync(job, asset, TransferStatus.Running, final, null, token);
                                log.Event("transfer_attempt", new { job, item = i, attempt, bytes = asset.Size });
                                var state = storage.Inspect(options.Destination);
                                if (state.AvailableBytes < checked(asset.Size!.Value + options.ReserveBytes)) throw new IOException("InsufficientSpace");
                                using var verify = new StreamVerification(asset.Size.Value, options.Verification, comparePath != null);
                                await using (var input = await source.OpenAsync(asset, token))
                                {
                                    await using var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                        options.BufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);
                                    var buffer = ArrayPool<byte>.Shared.Rent(options.BufferBytes);
                                    long bytes = 0;
                                    try
                                    {
                                        long nextDiskCheck = 64L * 1024 * 1024;
                                        while (true)
                                        {
                                            token.ThrowIfCancellationRequested();
                                            int count = await input.Stream.ReadAsync(buffer.AsMemory(0, options.BufferBytes), token);
                                            if (count == 0) break;
                                            wire = checked(wire + count);
                                            if (count > asset.Size.Value - bytes) throw new IOException("SourceLargerThanExpected");
                                            await output.WriteAsync(buffer.AsMemory(0, count), token);
                                            verify.Append(buffer.AsSpan(0, count));
                                            bytes += count;
                                            if (bytes >= nextDiskCheck)
                                            {
                                                if (storage.Inspect(options.Destination).AvailableBytes < options.ReserveBytes)
                                                    throw new IOException("ReserveSpaceReached");
                                                nextDiskCheck = checked(bytes + 64L * 1024 * 1024);
                                            }
                                            Report(bytes, "Copying");
                                        }
                                        await input.CompleteAsync(token);
                                        if (bytes != asset.Size.Value) throw new IOException("SizeMismatch");
                                        await output.FlushAsync(token);
                                        output.Flush(flushToDisk: true);
                                    }
                                    finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
                                }
                                Report(asset.Size.Value, "Verifying", true);
                                var hash = await verify.VerifyAsync(partial, asset.Size.Value, options.Verification, token);
                                bool identical = comparePath != null && File.Exists(comparePath) &&
                                    new FileInfo(comparePath).Length == asset.Size &&
                                    await StreamVerification.HashFileAsync(comparePath, token) == hash;
                                token.ThrowIfCancellationRequested();
                                if (identical)
                                {
                                    File.Delete(partial);
                                    final = comparePath!;
                                    status = TransferStatus.Skipped;
                                    reason = TransferOutcomeReason.IdenticalContent;
                                }
                                else
                                {
                                    if (comparePath != null) final = DestinationPaths.UnusedName(final);
                                    DestinationPaths.RejectReparseAncestors(final);
                                    if (choice == CollisionChoice.Replace && File.Exists(final)) File.Replace(partial, final, null);
                                    else File.Move(partial, final); // Atomic collision check: no overwrite by default.
                                    status = TransferStatus.Completed;
                                    accepted = asset.Size.Value;
                                }
                                // Finalize/index section intentionally finishes after cancellation.
                                await index.RecordAsync(new(asset.StableKey, asset, final, asset.Size.Value,
                                    File.GetLastWriteTimeUtc(final).Ticks, hash, DateTimeOffset.UtcNow), CancellationToken.None);
                                break;
                            }
                            catch (SourceFailure e) when (e.Transient && attempt < options.MaxAttempts && !token.IsCancellationRequested)
                            {
                                log.Event("transfer_retry", new { job, item = i, attempt, code = e.Code });
                                Report(0, "Retrying file from beginning", true);
                                await Task.Delay(TimeSpan.FromSeconds(attempt), token);
                            }
                            finally
                            {
                                if (!options.KeepPartialFiles && File.Exists(partial))
                                {
                                    try { File.Delete(partial); }
                                    catch (IOException) { log.Event("partial_cleanup_failed", new { job, item = i }); }
                                    catch (UnauthorizedAccessException) { log.Event("partial_cleanup_failed", new { job, item = i }); }
                                }
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) { status = TransferStatus.Cancelled; error = "Cancelled"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                status = TransferStatus.Failed;
                error = e is SourceFailure sf ? sf.Code : e is UnauthorizedAccessException ? "PermissionDenied" :
                    e is IOException && (e.HResult & 0xffff) is 112 or 39 ? "DiskFull" :
                    KnownErrors.Contains(e.Message) ? e.Message : "TransferFailed";
                log.Event("transfer_failed", new { job, item = i, code = error, hresult = e.HResult });
            }
            if (status == TransferStatus.Completed) done++;
            if (status == TransferStatus.Skipped) skipped++;
            else reason = null;
            if (reason is TransferOutcomeReason.IndexedCopy or TransferOutcomeReason.IdenticalContent) alreadyCopied++;
            if (status == TransferStatus.Failed) failed++;
            if ((status is TransferStatus.Completed or TransferStatus.Skipped) && reason != TransferOutcomeReason.DuplicateMediaPolicy)
                resolved += asset.Size!.Value;
            await index.JournalAsync(job, asset, status, final, error, CancellationToken.None);
            var result = new TransferResult(asset, status, final, accepted, error, fileClock.Elapsed.TotalSeconds, reason);
            results.Add(result);
            onFileFinished?.Invoke(result);
            Report(0, status.ToString(), true);
            if (status == TransferStatus.Cancelled) break;
            if (error is "InsufficientSpace" or "ReserveSpaceReached" or "DiskFull" or "PermissionDenied") break;
        }
        log.Event("job_finished", new { job, done, skipped, failed, wireBytes = wire, seconds = clock.Elapsed.TotalSeconds });
        return results;
    }

    // A retry may contain just one member of an intentional duplicate group. The
    // first member may also retry after another member already took its basename.
    private async Task<bool> NeedsSeparateCopyAsync(MediaAsset asset, IReadOnlyList<MediaAsset> group,
        string final, TransferOptions options, CancellationToken token)
    {
        if (asset.StableKey != group[0].StableKey) return true;
        var scope = DestinationPaths.BackupScope(options);
        foreach (var other in group.Skip(1))
        {
            var entry = await index.FindAsync(other.StableKey, scope, token);
            if (entry?.Destination.Equals(final, StringComparison.OrdinalIgnoreCase) == true) return true;
        }
        return false;
    }
    private static readonly HashSet<string> KnownErrors = ["InsufficientSpace", "ReserveSpaceReached", "SizeMismatch",
        "SourceLargerThanExpected", "ChecksumMismatch", "SampleMismatch", "CollisionRequiresChoice"];
}
