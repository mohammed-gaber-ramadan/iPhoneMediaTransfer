using MediaTransfer.Core;
using MediaTransfer.Infrastructure;

namespace MediaTransfer.Tests;

internal static partial class Program
{
    private static async Task RunTransferOutcomeTests()
    {
        await Test("partial batches and retry order preserve intentional copies and settle excluded duplicates", async () =>
        {
            var a = Asset("image.jpg", puid: "original");
            var b = a with { PersistentId = "distinct", ObjectId = "other", SourcePath = "B/image.jpg" };
            var source = new FakeSource();
            var index = new SqliteBackupIndex(Path.Combine(Root, "partial-duplicates.db"));
            var service = new TransferService(source, index, new FakeStorage(), new NullLog());
            var context = new[] { a, b };
            foreach (var order in new[] { context, new[] { b, a } })
            {
                var options = Options("partial-" + order[0].PersistentId);
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var member in order)
                {
                    var result = (await service.RunAsync([member], options, new(), null, null, default, duplicateContext: context)).Single();
                    Check(result.Status == TransferStatus.Completed && paths.Add(result.Destination!), "distinct member reused a sibling's copy");
                }
                var repeated = await service.RunAsync(context, options, new(), null, null, default);
                Check(repeated.All(result => result.Reason == TransferOutcomeReason.IndexedCopy), "extra copy created on repeated transfer");
            }
            var opened = source.Opens;
            var skip = Options("excluded-single") with { IncludeDuplicateMediaCopies = false };
            var retained = DuplicateSelection.Apply(context, false).Single();
            var excluded = context.Single(member => member != retained);
            var reported = new List<TransferResult>();
            var resultList = await service.RunAsync([excluded], skip, new(), null, null, default, reported.Add, context);
            Check(resultList.Single().Reason == TransferOutcomeReason.DuplicateMediaPolicy && reported.Single() == resultList[0] &&
                resultList[0].Destination == null && source.Opens == opened, "excluded duplicate did not settle without copying");
        });
        await Test("album copy scope preserves separate exports and finds existing indexed copies", async () =>
        {
            var source = new FakeSource();
            var index = new SqliteBackupIndex(Path.Combine(Root, "album-scope.db"));
            var service = new TransferService(source, index, new FakeStorage(), new NullLog());
            var standard = Options("album-scope");
            var first = standard with { AlbumFolderName = "Videos" };
            var second = standard with { AlbumFolderName = "Album 2 {Year}" };
            var asset = Asset();
            var observed = new List<TransferResult>();
            foreach (var settings in new[] { standard, second, first })
            {
                Check(!await service.IsBackedUpAsync(asset, settings, default), "another folder suppressed an import");
                var copied = await service.RunAsync([asset], settings, new(), null, null, default, observed.Add);
                Check(copied.Single().Status == TransferStatus.Completed && observed[^1] == copied[0],
                    "expected new copy and callback");
            }
            Check(source.Opens == 3, "each destination should have an independent copy");
            foreach (var settings in new[] { first, second })
            {
                var expected = Path.Combine(settings.Destination, settings.AlbumFolderName!, asset.FileName);
                Check(await service.FindBackedUpCopyAsync(asset, settings, default) == expected, "wrong album copy");
                var repeated = await service.RunAsync([asset], settings, new(), null, null, default, observed.Add);
                Check(repeated.Single().Reason == TransferOutcomeReason.IndexedCopy && observed[^1] == repeated[0],
                    "repeated album import should explain indexed copy");
            }
            Check(source.Opens == 3 && observed.Count == 5, "read or callback count incorrect");
            File.Delete(observed[^1].Destination!);
            Check(!await service.IsBackedUpAsync(asset, second, default), "missing file should be imported again");
            Check(await service.IsBackedUpAsync(asset, first, default), "other album lost its valid copy");
            Check(await service.IsBackedUpAsync(asset, standard.Destination, default), "legacy root-scoped lookup lost");
        });
        await Test("identical content, skip policy and user choice have distinct recorded reasons", async () =>
        {
            var asset = Asset();
            var source = new FakeSource();
            var options = Options("outcome-reasons");
            await Run(asset, options, source, new MemoryIndex());
            var reports = new List<TransferResult>();
            foreach (var (mode, expectedReason) in new[]
            {
                (DuplicateMode.Smart, TransferOutcomeReason.IdenticalContent),
                (DuplicateMode.SkipExisting, TransferOutcomeReason.ExistingFilePolicy),
                (DuplicateMode.Ask, TransferOutcomeReason.UserSkipped)
            })
            {
                var index = new MemoryIndex();
                var service = new TransferService(source, index, new FakeStorage(), new NullLog());
                var result = await service.RunAsync([asset], options with { Duplicates = mode }, new(), null,
                    _ => Task.FromResult(CollisionChoice.Skip), default, reports.Add);
                Check(result.Single().Status == TransferStatus.Skipped && result[0].Reason == expectedReason &&
                    reports[^1] == result[0], "skip reason or outcome callback incorrect");
                Check(index.Entries.Count == (mode == DuplicateMode.Smart ? 1 : 0), "unverified skip recorded as backup");
            }
            var broken = new TransferService(new FakeSource { LengthDelta = -1 }, new MemoryIndex(), new FakeStorage(), new NullLog());
            var failed = await broken.RunAsync([asset], options, new(), null, null, default, reports.Add);
            Check(failed[0].Status == TransferStatus.Failed && failed[0].Reason == null && reports[^1] == failed[0] && reports.Count == 4,
                "failure should produce one settled result");
        });
    }
}
