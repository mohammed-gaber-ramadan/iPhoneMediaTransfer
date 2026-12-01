using MediaTransfer.Core;
using MediaTransfer.Infrastructure;

namespace MediaTransfer.Tests;

internal static class TransferHistoryTests
{
    public static Task Run(string root)
    {
        var path = Path.Combine(root, "transfer-history", "history.sqlite3");
        var device = new DeviceInfo("phone", "iPhone", "Apple");
        var album = "صور العائلة";
        var options = new TransferOptions(root, Verification: VerificationMode.Maximum,
            Duplicates: DuplicateMode.Ask, OriginalsConfirmed: true, AlbumFolderName: album);
        MediaAsset Asset(string id) => new(device.Id, device.Name, id, id, "DCIM/" + id + ".jpg",
            id + ".jpg", 17, "2026-10-01", null, "Photo", null, null, null);
        var a = Asset("a");
        var b = Asset("b");
        var c = Asset("c");
        string id;
        using var monitor = new TransferHistoryStore(path);
        using (var writer = new TransferHistoryStore(path))
        {
            id = writer.Create(device, options, [a, b, c], album);
            writer.Record(id, new(a, TransferStatus.Completed, Path.Combine(options.Destination, a.FileName), 17, null, 1));
            writer.Record(id, new(b, TransferStatus.Failed, null, 0, "DeviceDisconnected", 2));
            var live = monitor.Read(id)!;
            Require(live.Summary.IsActive && live.Items[2].Status == TransferStatus.Pending, "live job marked interrupted");
            Require(live.Summary.Completed == 1 && live.Summary.Failed == 1 && live.Summary.Retryable == 2, "wrong live totals");
            bool rejected = false;
            try { monitor.StartRetry(id); }
            catch (IOException) { rejected = true; }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "concurrent writer accepted");
            // Disposing without Finish simulates loss of the process and its exclusive lock.
        }
        using var recovered = new TransferHistoryStore(path);
        var interrupted = recovered.Read(id)!;
        Require(!interrupted.Summary.IsActive && interrupted.Items[2].Status == TransferStatus.Interrupted, "crash lost");
        Require(interrupted.Summary.Options == options && interrupted.Summary.Device == device && interrupted.Summary.AlbumName == album,
            "original job context lost");
        Require(interrupted.Items[1].Result?.ErrorCode == "DeviceDisconnected", "original failure lost");
        recovered.StartRetry(id);
        var rebound = b with { ObjectId = "new-session", PersistentId = "rebound" };
        recovered.Record(id, new(rebound, TransferStatus.Skipped, "already verified.jpg", 0, null, 0,
            TransferOutcomeReason.IdenticalContent), b.StableKey);
        recovered.Record(id, new(a, TransferStatus.Failed, null, 0, "StaleResult", 1));
        recovered.Finish(id);
        var partial = recovered.Read(id)!;
        Require(partial.Items[2].Status == TransferStatus.Interrupted && partial.Summary.FinishedAt.HasValue, "unattempted file lost");
        Require(partial.Items[0].Status == TransferStatus.Completed && partial.Items[1].Asset == b &&
            partial.Items[1].Result!.Asset == rebound && partial.Items[1].Result!.Reason == TransferOutcomeReason.IdenticalContent &&
            partial.Summary.Retryable == 1, "retry damaged job membership or skip reason");
        recovered.StartRetry(id);
        recovered.Record(id, new(c, TransferStatus.Completed, "last.jpg", 17, null, 3));
        recovered.Finish(id);
        var finished = monitor.List().Single();
        Require(finished.Total == 3 && finished.Completed == 2 && finished.Skipped == 1 && finished.Retryable == 0 &&
            finished.UpdatedAt >= finished.CreatedAt && finished.FinishedAt.HasValue, "final totals wrong");
        var intentionalCopy = a with { PersistentId = "a-copy", ObjectId = "a-copy" };
        var deduplicated = recovered.Create(device, options with { IncludeDuplicateMediaCopies = false },
            [a, a, intentionalCopy]);
        Require(recovered.Read(deduplicated)!.Items.Count == 2, "selected intentional duplicate omitted from history");
        recovered.Finish(deduplicated);
        return Task.CompletedTask;
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
