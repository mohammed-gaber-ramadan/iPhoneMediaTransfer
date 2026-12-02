using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using MediaTransfer.Core;
using MediaTransfer.Infrastructure;

namespace MediaTransfer.Tests;

internal static partial class Program
{
    private static int passed;
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "imt-tests-" + Guid.NewGuid().ToString("N"));
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task Test(string name, Func<Task> action)
    { await action(); passed++; Console.WriteLine("PASS " + name); }
    private static async Task Throws<T>(Func<Task> action) where T : Exception
    {
        try { await action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static MediaAsset Asset(string file = "IMG_0001.MOV", long size = 200003, string puid = "stable-1") =>
        new("device-1", "iPhone", "session-id", puid, "Internal Storage/DCIM/100APPLE/" + file,
            file, size, "2026-09-09T10:30:00.000", "2026-09-09T10:30:00.000", file.EndsWith("MOV") ? "Video" : "Photo", null, null, null);
    private static TransferOptions Options(string suffix, VerificationMode mode = VerificationMode.Standard, DuplicateMode duplicate = DuplicateMode.Smart) =>
        new(Path.Combine(Root, suffix), Verification: mode, Duplicates: duplicate, ReserveBytes: 0, MaxAttempts: 1, OriginalsConfirmed: true);
    private static async Task<IReadOnlyList<TransferResult>> Run(MediaAsset a, TransferOptions options, FakeSource source, IBackupIndex index, CancellationToken token = default, IStorageProbe? storage = null) =>
        await new TransferService(source, index, storage ?? new FakeStorage(), new NullLog()).RunAsync([a], options, new(), null, null, token);
    public static async Task<int> Main(string[] args)
    {
        Directory.CreateDirectory(Root);
        try
        {
            await RunTransferOutcomeTests();
            await RunAlbumDiagnosticTests();
            await Test("full verification preserves exact bytes", async () =>
            {
                var a = Asset(); var source = new FakeSource(); var result = await Run(a, Options("hash", VerificationMode.Maximum), source, new MemoryIndex());
                Check(result.Single().Status == TransferStatus.Completed, "not completed");
                Check(await StreamVerification.HashFileAsync(result[0].Destination!, default) == Convert.ToHexString(SHA256.HashData(source.Bytes(a))), "bytes changed");
            });
            await Test("short source cannot finalize", async () =>
            {
                var o = Options("short"); var source = new FakeSource { LengthDelta = -1 };
                var result = await Run(Asset(), o, source, new MemoryIndex());
                Check(result[0].Status == TransferStatus.Failed && !File.Exists(DestinationPaths.Resolve(Asset(), o)), "short read finalized");
                Check(!Directory.EnumerateFiles(o.Destination, "*.partial", SearchOption.AllDirectories).Any(), "partial leaked");
            });
            await Test("oversized source cannot finalize", async () =>
            { var r = await Run(Asset(), Options("long"), new() { LengthDelta = 1 }, new MemoryIndex()); Check(r[0].Status == TransferStatus.Failed, "oversize accepted"); });
            await Test("worker failure after complete byte count prevents finalize", async () =>
            { var r = await Run(Asset(), Options("exit"), new() { FailOnComplete = true }, new MemoryIndex()); Check(r[0].Status == TransferStatus.Failed, "bad worker exit accepted"); });
            await Test("transient device failure retries automatically", async () =>
            {
                var source = new FakeSource { FailingCompletions = 1 };
                var result = await Run(Asset(), Options("automatic-retry") with { MaxAttempts = 2 }, source, new MemoryIndex());
                Check(result.Single().Status == TransferStatus.Completed && source.Opens == 2, "transient read was not recovered automatically");
            });
            await Test("cancellation keeps final path absent", async () =>
            {
                using var cancel = new CancellationTokenSource();
                var o = Options("cancel"); var r = await Run(Asset(), o, new() { CancelAtOpen = cancel }, new MemoryIndex(), cancel.Token);
                Check(r[0].Status == TransferStatus.Cancelled && !File.Exists(DestinationPaths.Resolve(Asset(), o)), "cancel finalized");
            });
            await Test("low disk space rejects before source open", async () =>
            {
                var source = new FakeSource();
                await Throws<IOException>(() => Run(Asset(), Options("space"), source, new MemoryIndex(), storage: new FakeStorage { Available = 10 }));
                Check(source.Opens == 0, "read despite inadequate storage");
            });
            await Test("FAT32 rejects over 4 GiB before source open", async () =>
            {
                var source = new FakeSource();
                await Throws<IOException>(() => Run(Asset(size: 5L * 1024 * 1024 * 1024), Options("fat"), source, new MemoryIndex(), storage: new FakeStorage { Format = "FAT32" }));
                Check(source.Opens == 0, "large FAT32 read started");
            });
            await Test("original-format confirmation is mandatory", async () =>
            { await Throws<InvalidOperationException>(() => Run(Asset(), Options("original") with { OriginalsConfirmed = false }, new(), new MemoryIndex())); });
            await Test("indexed unchanged backup skips without opening source", async () =>
            {
                var source = new FakeSource(); var index = new MemoryIndex(); var o = Options("twice");
                await Run(Asset(), o, source, index); var r = await Run(Asset(), o, source, index);
                Check(source.Opens == 1 && r[0].Status == TransferStatus.Skipped, "incremental read duplicate");
            });
            await Test("missing destination is copied again", async () =>
            {
                var source = new FakeSource(); var index = new MemoryIndex(); var o = Options("missing");
                var r = await Run(Asset(), o, source, index); File.Delete(r[0].Destination!);
                await Run(Asset(), o, source, index); Check(source.Opens == 2, "missing target skipped");
            });
            await Test("same name and size with different bytes keeps both", async () =>
            {
                var o = Options("collision"); var a = Asset(); var target = DestinationPaths.Resolve(a, o);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); await File.WriteAllBytesAsync(target, new byte[(int)a.Size!.Value]);
                var r = await Run(a, o, new(), new MemoryIndex());
                Check(r[0].Status == TransferStatus.Completed && r[0].Destination != target, "collision overwritten/skipped");
                Check(File.ReadAllBytes(target).All(b => b == 0), "original collision modified");
            });
            await Test("unindexed identical collision compared before skip", async () =>
            {
                var o = Options("identical"); var a = Asset(); var source = new FakeSource();
                var first = await Run(a, o, source, new MemoryIndex());
                var second = await Run(a, o, source, new MemoryIndex());
                Check(source.Opens == 2 && second[0].Status == TransferStatus.Skipped && first[0].Destination == second[0].Destination, "comparison failed");
            });
            await Test("intentional duplicate media follows the selected copy option", async () =>
            {
                var first = Asset("IMG_0219.JPG", puid: "copy-a") with { SourcePath = "Internal Storage/202609_a/IMG_0219.JPG" };
                var second = first with { ObjectId = "copy-b", PersistentId = "copy-b", SourcePath = "Internal Storage/202609_b/IMG_0219.JPG" };
                var service = new TransferService(new FakeSource(), new MemoryIndex(), new FakeStorage(), new NullLog());
                var included = await service.RunAsync([first, second], Options("intentional-duplicates"), new(), null, null, default);
                Check(included.Count == 2 && included.All(r => r.Status == TransferStatus.Completed), "duplicate copies were not both transferred");
                Check(included.Select(r => r.Destination).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2, "duplicate copies collided at destination");
                var skipped = await service.RunAsync([first, second], Options("skip-intentional-duplicates") with
                    { IncludeDuplicateMediaCopies = false }, new(), null, null, default);
                Check(skipped.Count == 2 && skipped[0].Status == TransferStatus.Completed &&
                    skipped[0].Asset.SourcePath.EndsWith("202609_a/IMG_0219.JPG", StringComparison.Ordinal) &&
                    skipped[1].Reason == TransferOutcomeReason.DuplicateMediaPolicy && skipped[1].Destination == null,
                    "skip-duplicate selection was not deterministic");
            });
            await Test("explicit skip does not mark unrelated collision backed up", async () =>
            {
                var o = Options("skip", duplicate: DuplicateMode.SkipExisting); var a = Asset(); var index = new MemoryIndex();
                var target = DestinationPaths.Resolve(a, o); Directory.CreateDirectory(Path.GetDirectoryName(target)!); await File.WriteAllTextAsync(target, "unrelated");
                var r = await Run(a, o, new(), index);
                Check(r[0].Status == TransferStatus.Skipped && index.Entries.Count == 0, "unverified file indexed");
            });
            await Test("failed replacement preserves old file", async () =>
            {
                var o = Options("replace", duplicate: DuplicateMode.Replace); var a = Asset(); var target = DestinationPaths.Resolve(a, o);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); await File.WriteAllTextAsync(target, "original");
                await Run(a, o, new() { FailOnComplete = true }, new MemoryIndex());
                Check(await File.ReadAllTextAsync(target) == "original", "replacement destroyed original");
            });
            await Test("ask mode without callback fails safely", async () =>
            {
                var o = Options("ask", duplicate: DuplicateMode.Ask); var a = Asset(); var target = DestinationPaths.Resolve(a, o);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); await File.WriteAllTextAsync(target, "original");
                var r = await Run(a, o, new(), new MemoryIndex()); Check(r[0].Status == TransferStatus.Failed, "missing choice accepted");
            });
            await Test("unknown size refuses transfer", async () =>
            { await Throws<IOException>(() => Run(Asset() with { Size = null }, Options("unknown"), new(), new MemoryIndex())); });
            await Test("traversal and absolute folder patterns rejected", async () =>
            {
                foreach (var pattern in new[] { "../escape", "{Year}/../escape", "/absolute", "C:\\escape" })
                    await Throws<IOException>(() => { DestinationPaths.Resolve(Asset(), Options("path") with { Pattern = pattern }); return Task.CompletedTask; });
            });
            await Test("unsupported album token rejected", async () =>
            { await Throws<IOException>(() => { DestinationPaths.Resolve(Asset(), Options("album") with { Pattern = "{Album}" }); return Task.CompletedTask; }); });
            await Test("album manifest matches base names without trusting file extensions", () =>
            {
                var manifest = AlbumManifest.Parse("""
                    IMT-ALBUM-MANIFEST-V1
                    Album|العلمين ٢٠٢٦

                    IMG_1306 |2026-07-10T15:47:52
                    """);
                var shortcutTxt = Asset("IMG_1306.txt") with { Kind = "Photo", Created = "2026-07-10T15:47:52.000" };
                Check(manifest.RecordCount == 1, "manifest record count");
                Check(manifest.ExportFolderName == "العلمين ٢٠٢٦", "manifest folder name");
                Check(manifest.Matches(shortcutTxt), "base name/date did not match");
                Check(!manifest.Matches(shortcutTxt with { Kind = "Metadata" }), "non-media resource appeared in manifest media");
                Check(!manifest.Matches(shortcutTxt with { Created = "2026-07-10T15:47:53" }), "wrong capture time matched");
                return Task.CompletedTask;
            });
            await Test("album manifest uses a unique-name fallback for imported media date mismatch", () =>
            {
                var manifest = AlbumManifest.Parse("""
                    IMT-ALBUM-MANIFEST-V1
                    Album|Imported
                    IMG_0001|2026-07-10T15:47:52
                    CHATGPT_IMAGE|2026-07-10T15:47:52
                    DUPLICATE|2026-07-10T15:47:52
                    """);
                var exact = Asset("IMG_0001.HEIC") with { Kind = "Photo", Created = "2026-07-10T15:47:52" };
                var imported = Asset("CHATGPT_IMAGE.png", puid: "chatgpt") with { Kind = "Photo", Created = "2026-09-10T12:00:00" };
                var duplicateOne = Asset("DUPLICATE.jpg", puid: "duplicate-one") with { Kind = "Photo", Created = "2026-09-10T12:00:00" };
                var duplicateTwo = Asset("DUPLICATE.png", puid: "duplicate-two") with { Kind = "Photo", Created = "2026-09-10T12:00:01" };
                var result = manifest.ResolveMatches([exact, imported, duplicateOne, duplicateTwo]);
                Check(result.Assets.SetEquals([exact, imported]), "unique fallback did not preserve exact matches or excluded duplicate names");
                Check(result.ExactDateMatches == 1 && result.UniqueNameFallbackMatches == 1, "match accounting wrong");
                return Task.CompletedTask;
            });
            await Test("album manifest maps UUID imported names through one nearby WPD timestamp", () =>
            {
                var manifest = AlbumManifest.Parse("""
                    IMT-ALBUM-MANIFEST-V1
                    Album|Imported
                    077C2BD0-781C-4257-B1F2-A09FA130B0A3|2026-08-28T19:38:26
                    """);
                var wpdName = Asset("JILC3550.PNG", puid: "imported") with { Kind = "Photo", Created = "2026-08-28T19:38:01" };
                var result = manifest.ResolveMatches([wpdName]);
                Check(result.Assets.SetEquals([wpdName]), "UUID imported asset did not match its unique nearby timestamp");
                Check(result.ImportedNameTimestampFallbackMatches == 1, "UUID fallback was not reported");
                var ambiguity = manifest.ResolveMatches([wpdName, wpdName with { PersistentId = "second", Created = "2026-08-28T19:38:30" }]);
                Check(ambiguity.Assets.Count == 0, "ambiguous nearby timestamp was accepted");
                return Task.CompletedTask;
            });
            await Test("album manifest preserves repeated records and reports them", async () =>
            {
                await Throws<IOException>(() => Task.Run(() => AlbumManifest.Parse("IMT-ALBUM-MANIFEST-V1\nAlbum|A\nIMG_1|not-a-date")));
                var manifest = AlbumManifest.Parse("IMT-ALBUM-MANIFEST-V1\nAlbum|A\nIMG_1|2026-01-01T00:00:00\nIMG_1|2026-01-01T00:00:00");
                Check(manifest.RecordCount == 2 && manifest.UniqueRecordCount == 1 && manifest.DuplicateRecordCount == 1,
                    "repeated record was not preserved and reported");
            });
            await Test("album manifest creates its named destination folder", () =>
            {
                var manifest = AlbumManifest.Parse("IMT-ALBUM-MANIFEST-V1\nAlbum|Family Album\nIMG_0001|2026-09-09T10:30:00\n");
                var root = Path.Combine(Root, "manifest-folder");
                var folder = manifest.EnsureExportFolder(root);
                Check(Directory.Exists(folder) && Path.GetFileName(folder) == "Family Album", "album folder was not created under the destination");
                return Task.CompletedTask;
            });
            await Test("drive root is accepted as a safe destination root", () =>
            {
                var driveRoot = Path.GetPathRoot(Root) ?? throw new IOException("TestDriveRootMissing");
                DestinationPaths.EnsureUnderRoot(driveRoot, Path.Combine(driveRoot, "Album"));
                return Task.CompletedTask;
            });
            await Test("Alexandria tournament manifest duplicate is harmless", () =>
            {
                var manifest = AlbumManifest.Parse("""
                    IMT-ALBUM-MANIFEST-V1
                    Album|بطولة إسكندرية تايكواندو احمد سبتمبر٢٠٢٦ 

                    IMG_0210 |2026-09-26T18:40:00
                    IMG_0219 |2026-09-26T18:45:42
                    IMG_0219 |2026-09-26T18:45:42
                    IMG_0221 |2026-09-26T18:46:03
                    """);
                Check(manifest.RecordCount == 4 && manifest.UniqueRecordCount == 3, "repeated record count was not preserved");
                Check(manifest.DuplicateRecordCount == 1, "duplicate count was not reported");
                Check(manifest.ExportFolderName == "بطولة إسكندرية تايكواندو احمد سبتمبر٢٠٢٦", "album folder name was not trimmed safely");
                var firstFolder = Asset("IMG_0219.JPG", puid: "first-folder") with
                    { SourcePath = "Internal Storage/202609_a/IMG_0219.JPG", Size = 3_923_146, Created = "2026-09-26T18:45:42.000", Modified = "2026-09-26T18:45:42.000" };
                var secondFolder = firstFolder with
                    { ObjectId = "second", PersistentId = "second-folder", SourcePath = "Internal Storage/202609_b/IMG_0219.JPG" };
                var included = manifest.ResolveMatches([firstFolder, secondFolder], includeDuplicateMediaCopies: true);
                Check(included.Assets.Count == 2 && included.ExactDateMatches == 2, "intentional duplicate media was collapsed");
                var skipped = manifest.ResolveMatches([firstFolder, secondFolder], includeDuplicateMediaCopies: false);
                Check(skipped.Assets.Count == 1 && skipped.ExactDateMatches == 1 && skipped.SkippedRepeatedRecords == 1,
                    "skip duplicate option did not choose one deterministic copy");
                return Task.CompletedTask;
            });
            await Test("destination recommendation prefers a ready fixed D drive", () =>
            {
                var preferred = DestinationRecommendation.Choose([
                    new(@"C:\", true, true, 100), new(@"D:\", true, true, 200)], @"C:\Users\Test\Pictures");
                Check(preferred == @"D:\iPhone Media", "ready D drive not preferred");
                var fallback = DestinationRecommendation.Choose([new(@"D:\", false, true, 0)], @"C:\Users\Test\Pictures");
                Check(fallback == @"C:\Users\Test\Pictures\iPhone Media", "unready D drive did not fall back");
                return Task.CompletedTask;
            });
            await Test("source folder token preserves the driver folder name", () =>
            {
                var path = DestinationPaths.Resolve(Asset(), Options("source-folder") with { Pattern = "{SourceFolder}" });
                Check(path.Contains("100APPLE"), "source folder token missing"); return Task.CompletedTask;
            });
            await Test("Windows reserved names and invalid characters sanitized", () =>
            {
                Check(DestinationPaths.Segment("CON.jpg") == "_CON.jpg", "reserved name");
                Check(DestinationPaths.Segment("../a:b?.MOV") == ".._a_b_.MOV", "invalid name"); return Task.CompletedTask;
            });
            await Test("unknown date never becomes today's date", () =>
            { Check(DestinationPaths.Resolve(Asset() with { Created = null }, Options("date")).Contains("Unknown"), "invented capture date"); return Task.CompletedTask; });
            await Test("stable key excludes session object ID", () =>
            { Check(Asset().StableKey == (Asset() with { ObjectId = "new-session-id" }).StableKey, "session ID persisted as stable"); return Task.CompletedTask; });
            await Test("source metadata change invalidates backup identity", () =>
            { Check(Asset().StableKey != (Asset() with { Modified = "2026-09-10T00:00:00" }).StableKey, "modification ignored"); return Task.CompletedTask; });
            await Test("companion expansion is folder scoped and bidirectional", () =>
            {
                var video = Asset(); var photo = Asset("IMG_0001.HEIC", puid: "photo");
                var unrelated = photo with { SourcePath = "Other/IMG_0001.HEIC", PersistentId = "other" };
                var metadata = Asset("IMG_0001.bin", puid: "metadata") with { Kind = "Metadata" };
                Check(CompanionSelection.Expand([video], [video, photo, unrelated, metadata]).Count == 2, "wrong companion or non-media included");
                Check(CompanionSelection.Expand([photo], [video, photo, unrelated]).Count == 2, "one-way companion"); return Task.CompletedTask;
            });
            await Test("transfer rejects non-photo and non-video resources", async () =>
            {
                await Throws<IOException>(() => Run(Asset("IMG_0001.bin") with { Kind = "Metadata" }, Options("metadata"), new(), new MemoryIndex()));
            });
            await Test("pause gate blocks and cancellation releases wait", async () =>
            {
                var pause = new PauseGate(); pause.Pause(); using var cancel = new CancellationTokenSource();
                var waiting = pause.WaitAsync(cancel.Token); Check(!waiting.IsCompleted, "pause ignored"); cancel.Cancel();
                await Throws<OperationCanceledException>(() => waiting); pause.Resume(); await pause.WaitAsync(default);
            });
            await Test("possible Live Photo files share destination folder", () =>
            {
                var pair = CompanionSelection.Expand([Asset()], [Asset(), Asset("IMG_0001.HEIC", puid: "photo")]);
                var dirs = pair.Select(a => Path.GetDirectoryName(DestinationPaths.Resolve(a, Options("pair")))).Distinct().ToList();
                Check(dirs.Count == 1, "companions split across Photos and Videos folders"); return Task.CompletedTask;
            });
            await Test("sample validation detects window corruption", async () =>
            {
                byte[] data = new FakeSource().Bytes(Asset()); var path = Path.Combine(Root, "sample.bin");
                using var verifier = new StreamVerification(data.Length, VerificationMode.Standard, false); verifier.Append(data);
                data[data.Length / 2] ^= 255; await File.WriteAllBytesAsync(path, data);
                await Throws<IOException>(() => verifier.VerifyAsync(path, data.Length, VerificationMode.Standard, default));
            });
            await Test("transfer history survives interruption and retries the original job", () => TransferHistoryTests.Run(Root));
            await Test("SQLite survives reopen and exposes only latest incomplete status", async () =>
            {
                var path = Path.Combine(Root, "db", "index.sqlite3"); var db = new SqliteBackupIndex(path); var a = Asset();
                await db.JournalAsync("job", a, TransferStatus.Running, null, null, default);
                var reopened = new SqliteBackupIndex(path); Check((await reopened.IncompleteAsync(a.DeviceId, default)).Count == 1, "interrupted lost");
                await reopened.JournalAsync("job", a, TransferStatus.Completed, "target", null, default);
                Check((await reopened.IncompleteAsync(a.DeviceId, default)).Count == 0, "completed stays incomplete");
            });
            await Test("SQLite backs up multiple destination profiles", async () =>
            {
                var db = new SqliteBackupIndex(Path.Combine(Root, "profiles.sqlite3")); var a = Asset();
                foreach (var name in new[] { "A", "B" }) await db.RecordAsync(new(a.StableKey, a, Path.Combine(Root, name, a.FileName), a.Size!.Value, 0, null, DateTimeOffset.UtcNow), default);
                Check(await db.FindAsync(a.StableKey, Path.Combine(Root, "A"), default) != null, "profile A lost");
                Check(await db.FindAsync(a.StableKey, Path.Combine(Root, "B"), default) != null, "profile B lost");
            });
            if (args.Contains("--large")) await Test("real local 10 GiB streaming write and SHA256", async () =>
            {
                var a = Asset(size: 10L * 1024 * 1024 * 1024); var o = Options("real-large", VerificationMode.Maximum);
                var source = new FakeSource { UseGeneratedStream = true };
                var r = await Run(a, o, source, new MemoryIndex(), storage: new DiskStorageProbe());
                Check(r[0].Status == TransferStatus.Completed && new FileInfo(r[0].Destination!).Length == a.Size, "large file failed");
            });
            Console.WriteLine($"{passed} managed tests passed. Fake source tests do not qualify WPD hardware."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(Root, recursive: true); } catch (IOException) { } }
    }
}

internal sealed class FakeSource : IMediaSource
{
    public int Opens, LengthDelta, FailingCompletions;
    public bool FailOnComplete, UseGeneratedStream;
    public CancellationTokenSource? CancelAtOpen;
    public byte[] Bytes(MediaAsset a) => Enumerable.Range(0, checked((int)a.Size!.Value + LengthDelta)).Select(i => (byte)(i * 31 + 7)).ToArray();
    public Task<SourceRead> OpenAsync(MediaAsset a, CancellationToken token)
    {
        Opens++; CancelAtOpen?.Cancel();
        Stream stream = UseGeneratedStream ? new GeneratedStream(a.Size!.Value) : new MemoryStream(Bytes(a));
        var fail = FailOnComplete || FailingCompletions-- > 0;
        return Task.FromResult<SourceRead>(new FakeRead(stream, fail));
    }
    public async IAsyncEnumerable<DeviceInfo> DiscoverAsync([EnumeratorCancellation] CancellationToken token) { await Task.CompletedTask; yield break; }
    public async IAsyncEnumerable<MediaAsset> ScanAsync(DeviceInfo device, [EnumeratorCancellation] CancellationToken token) { await Task.CompletedTask; yield break; }
    private sealed class FakeRead(Stream stream, bool fail) : SourceRead
    {
        public override Stream Stream => stream;
        public override Task CompleteAsync(CancellationToken token) => fail ? throw new SourceFailure("DisconnectedReconnectAndRescan") : Task.CompletedTask;
        public override ValueTask DisposeAsync() => stream.DisposeAsync();
    }
}
internal sealed class GeneratedStream(long length) : Stream
{
    private long position;
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => length; public override long Position { get => position; set => throw new NotSupportedException(); }
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); int n = (int)Math.Min(buffer.Length, length - position);
        buffer.Span[..n].Fill(0x5a); position += n; return ValueTask.FromResult(n);
    }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
internal sealed class FakeStorage : IStorageProbe
{ public long Available = long.MaxValue; public string Format = "NTFS"; public StorageState Inspect(string path) => new(Available, Format); }
internal sealed class NullLog : ITransferLog { public void Event(string name, object fields) { } }
internal sealed class MemoryIndex : IBackupIndex
{
    public Dictionary<string, BackupEntry> Entries { get; } = [];
    public Task<BackupEntry?> FindAsync(string key, string root, CancellationToken token, bool directChildrenOnly = false)
    {
        var entry = Entries.GetValueOrDefault(key);
        if (entry != null)
        {
            try { DestinationPaths.EnsureUnderRoot(root, entry.Destination); }
            catch (IOException) { entry = null; }
            if (entry != null && directChildrenOnly && !string.Equals(Path.GetDirectoryName(entry.Destination),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase)) entry = null;
        }
        return Task.FromResult(entry);
    }
    public Task RecordAsync(BackupEntry entry, CancellationToken token) { Entries[entry.Key] = entry; return Task.CompletedTask; }
    public Task JournalAsync(string jobId, MediaAsset asset, TransferStatus status, string? destination, string? errorCode, CancellationToken token) => Task.CompletedTask;
    public Task<IReadOnlyList<MediaAsset>> IncompleteAsync(string deviceId, CancellationToken token) => Task.FromResult<IReadOnlyList<MediaAsset>>([]);
}
