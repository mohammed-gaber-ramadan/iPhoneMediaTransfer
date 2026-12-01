using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MediaTransfer.Core;
using MediaTransfer.Infrastructure;

namespace MediaTransfer.Desktop;

public partial class MainWindow
{
    private string? lastJobId;
    private bool IsManifestView => (CollectionFilter.SelectedItem as ComboBoxItem)?.Content as string == "Imported album" && albumManifest != null;

    private async void CopySelected(object sender, RoutedEventArgs e) =>
        await Import(MediaGrid.SelectedItems.Cast<MediaAsset>().ToList(), false);

    private async void ImportNew(object sender, RoutedEventArgs e) =>
        await Import(assets.ToList(), true);

    private async Task Import(IReadOnlyList<MediaAsset> selected, bool onlyNew)
    {
        if (!scanComplete || operation != null || Devices.SelectedItem is not DeviceInfo device) return;
        var album = IsManifestView ? albumManifest : null;
        if (Originals.IsChecked != true)
        {
            MessageBox.Show(this, "Enable Keep Originals on the iPhone, then tick the confirmation.", "Preserve original formats");
            return;
        }
        if (!Path.IsPathFullyQualified(Destination.Text))
        {
            SetTransferStatus("Choose a destination", "Enter a full Windows folder path or choose one with Browse.");
            return;
        }
        var options = new TransferOptions(Destination.Text, StandardPattern,
            (VerificationMode)Verification.SelectedItem, (DuplicateMode)Duplicates.SelectedItem,
            OriginalsConfirmed: true, IncludeDuplicateMediaCopies: IncludeDuplicates.IsChecked == true,
            AlbumFolderName: album?.ExportFolderName);
        var catalog = (album == null ? assets : assets.Where(a => albumManifestMatches.Contains(a.StableKey))).ToList();
        var chosen = album == null ? selected : selected.Where(a => albumManifestMatches.Contains(a.StableKey));
        var selection = CompanionSelection.Expand(chosen, catalog).DistinctBy(a => a.StableKey).ToList();
        if (selection.Count == 0)
        {
            SetTransferStatus("Nothing to transfer", "Choose items or scan your iPhone and check the album matches.", 0, 0, 0, 0);
            return;
        }
        await Operate(async token =>
        {
            options = options with { Destination = Path.GetFullPath(options.Destination) };
            var destination = JobDestination(options);
            var action = onlyNew ? "Check for existing copies and transfer new files" : "Transfer selected files";
            var duplicates = options.IncludeDuplicateMediaCopies
                ? "Intentional duplicate media will be copied as separate files."
                : "Matching duplicate media may be skipped by your settings.";
            var summary = $"{action} ({selection.Count:N0} files) to\n{destination}\n\n{duplicates}\nOriginal files stay on the iPhone.";
            if (MessageBox.Show(this, summary, "Review transfer", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Directory.CreateDirectory(Services.DataDirectory);
            await File.WriteAllTextAsync(SettingsPath, JsonSerializer.Serialize(options with { OriginalsConfirmed = false }), token);
            var id = await Task.Run(() => history.Value.Create(device, options, selection, album?.AlbumName), token);
            lastJobId = id;
            await ExecuteJob(id, device, options, selection, selection, onlyNew, token);
        });
    }

    private async void OpenTransferHistory(object sender, RoutedEventArgs e)
    {
        if (operation != null) return;
        try
        {
            HistoryButton.IsEnabled = false;
            var jobs = await Task.Run(() => history.Value.List());
            if (operation != null || lifetime.IsCancellationRequested) return;
            var rows = jobs.Select(job => new HistoryJobRow(job.Id, job.Device.Name,
                JobDestination(job.Options), job.CreatedAt, JobState(job), [],
                CanRetryOnCurrentDevice: !job.IsActive && scanComplete && job.Device.Id == scannedDeviceId)).ToArray();
            var dialog = new HistoryWindow(rows, scanComplete, lastJobId, LoadHistoryFiles) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.RequestedRetryJobId is { } id)
                await RetryHistoryJob(id);
        }
        catch (Exception ex)
        {
            SetTransferStatus("History unavailable", "The local transfer history could not be opened.");
            Services.Log("transfer_history_failed", new { error = ErrorCode(ex) });
        }
        finally { UpdateButtons(); }
    }

    private IReadOnlyList<HistoryFileRow> LoadHistoryFiles(string id) =>
        history.Value.Read(id)?.Items.Select(item =>
        {
            var result = item.Result;
            var (status, detail) = DescribeOutcome(result);
            return new HistoryFileRow(item.Asset.FileName, status, detail, result?.Destination,
                CanOpenCopy: result != null && (result.Status == TransferStatus.Completed || IsAlreadyCopied(result)),
                CanRetry: CanRetry(item.Status));
        }).ToArray() ?? [];

    private async Task RetryHistoryJob(string id)
    {
        if (!scanComplete || operation != null || Devices.SelectedItem is not DeviceInfo device) return;
        var job = history.Value.Read(id);
        if (job == null || job.Summary.IsActive || job.Summary.Device.Id != device.Id) return;
        var pending = job.Items.Where(item => CanRetry(item.Status)).Select(item => item.Asset).ToArray();
        var catalog = assets.ToArray();
        var options = job.Summary.Options;
        if (pending.Length == 0) return;
        if (MessageBox.Show(this, $"Retry {pending.Length:N0} failed or interrupted file(s) using the original options?\n\n{JobDestination(options)}",
            "Retry transfer", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        await Operate(async token =>
        {
            await Task.Run(() => history.Value.StartRetry(id), token);
            lastJobId = id;
            await ExecuteJob(id, device, options, pending, catalog, false, token);
        });
    }

    private async Task ExecuteJob(string id, DeviceInfo device, TransferOptions options, IReadOnlyList<MediaAsset> originals,
        IReadOnlyList<MediaAsset> catalog, bool onlyNew, CancellationToken token)
    {
        var counts = new JobCounts();
        var active = true;
        var resolved = 0;
        Overall.Value = 0;
        SetTransferStatus("Preparing transfer", $"Checking {originals.Count:N0} file(s).", 0, 0, 0, 0);
        var report = new Progress<TransferProgress>(p =>
        {
            if (!active) return;
            var withinFile = p.FileSize == 0 ? 0 : Math.Clamp((double)p.FileBytes / p.FileSize, 0, 1);
            Overall.Value = Math.Clamp((resolved + withinFile) * 100d / counts.Total, 0, 100);
            var eta = p.EtaSeconds is { } seconds ? TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 3599999)).ToString(@"hh\:mm\:ss") : "—";
            SetTransferStatus(p.Stage, $"{p.FileName}\n{p.FileBytes / 1_000_000d:N1} of {p.FileSize / 1_000_000d:N1} MB\nSpeed {p.CurrentMBps:N1} MB/s · Batch remaining {eta}");
        });

        void Record(MediaAsset original, TransferResult result)
        {
            var key = original.StableKey;
            history.Value.Record(id, result, key);
            counts.Record(key, result);
            var (completed, alreadyCopied, skipped, failed) = counts.Values;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!active) return;
                SetTransferStatus(ProgressTitle.Text, ProgressText.Text, completed, skipped, failed, alreadyCopied);
                resolved = completed + alreadyCopied + skipped;
                Overall.Value = resolved * 100d / counts.Total;
            });
        }

        try
        {
            var snapshot = await Task.Run(() => history.Value.Read(id), token)
                ?? throw new IOException("TransferHistoryUnavailable");
            counts.Total = snapshot.Items.Count;
            foreach (var item in snapshot.Items)
                if (item.Result is { } result) counts.Record(item.Asset.StableKey, result);
            resolved = counts.Completed + counts.AlreadyCopied + counts.Skipped;
            Overall.Value = resolved * 100d / counts.Total;
            DisplayCounts(counts, "Preparing transfer", $"Checking {originals.Count:N0} file(s).");
            PauseButton.IsEnabled = true;
            using var sleep = new SleepGuard(options.PreventSleep);
            await Task.Run(async () =>
            {
                var duplicateContext = snapshot.Items.Select(item => item.Asset).ToList();
                var allowed = DuplicateSelection.Apply(duplicateContext, options.IncludeDuplicateMediaCopies)
                    .Select(a => a.StableKey).ToHashSet();
                var work = new List<(MediaAsset Original, MediaAsset Current)>();
                var lookup = new ScanLookup(catalog);
                foreach (var original in originals)
                {
                    token.ThrowIfCancellationRequested();
                    if (!allowed.Contains(original.StableKey))
                    {
                        Record(original, new(original, TransferStatus.Skipped, null, 0, null, 0, TransferOutcomeReason.DuplicateMediaPolicy));
                        continue;
                    }
                    var current = lookup.Find(original);
                    if (current == null)
                    {
                        Record(original, new(original, TransferStatus.Failed, null, 0, "MediaUnavailableRescan", 0));
                        continue;
                    }
                    if (onlyNew && await transfer.FindBackedUpCopyAsync(current, options, token) is { } existing)
                    {
                        Record(original, new(current, TransferStatus.Skipped, existing, 0, null, 0, TransferOutcomeReason.IndexedCopy));
                        continue;
                    }
                    work.Add((original, current));
                }
                var groups = work.GroupBy(pair => pair.Current.StableKey).ToList();
                foreach (var group in groups.Where(group => group.Count() > 1))
                    foreach (var pair in group)
                        Record(pair.Original, new(pair.Original, TransferStatus.Failed, null, 0, "MediaUnavailableRescan", 0));
                await RunWithAutomaticRecoveryAsync(groups.Where(group => group.Count() == 1).Select(group => group.Single()).ToList(),
                    device, options, duplicateContext, report, Record, token);
            }, token);
        }
        finally
        {
            active = false;
            await Task.Run(() => history.Value.Finish(id));
            var snapshot = await Task.Run(() => history.Value.Read(id));
            if (snapshot != null)
            {
                var results = snapshot.Items.Where(item => item.Result != null).Select(item => item.Result).ToList();
                await File.WriteAllTextAsync(Services.LastReportPath, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                var (completed, alreadyCopied, skipped, failed) = counts.Values;
                var unfinished = snapshot.Summary.Unfinished;
                var detail = unfinished > 0 ? $"{unfinished:N0} file(s) were interrupted. Open History and retry when ready."
                    : failed > 0 ? "Open History and retry for file details, recovery steps and the option to retry."
                    : "All selected files were processed. Open History and retry to review files and existing copies.";
                var title = token.IsCancellationRequested ? "Transfer cancelled"
                    : unfinished > 0 ? "Transfer interrupted"
                    : failed > 0 ? "Transfer finished with failures" : "Transfer complete";
                DisplayCounts(counts, title, detail);
                Overall.Value = counts.Total == 0 ? 0 : (completed + alreadyCopied + skipped + failed) * 100d / counts.Total;
                Services.Log("transfer_completed", new { completed, alreadyCopied, skipped, failed, unfinished });
            }
        }
    }

    private async Task RunWithAutomaticRecoveryAsync(IReadOnlyList<(MediaAsset Original, MediaAsset Current)> work,
        DeviceInfo device, TransferOptions options, IReadOnlyList<MediaAsset> duplicateContext,
        IProgress<TransferProgress> report, Action<MediaAsset, TransferResult> record,
        CancellationToken token)
    {
        for (var attempt = 0; attempt <= 2 && work.Count != 0; attempt++)
        {
            var originalByKey = work.ToDictionary(pair => pair.Current.StableKey, pair => pair.Original);
            var results = await transfer.RunAsync(work.Select(pair => pair.Current).ToList(), options, pause, report,
                path => Dispatcher.InvokeAsync(() => AskCollision(path)).Task, token,
                result => record(originalByKey[result.Asset.StableKey], result), duplicateContext);
            var failed = results.Where(result => result.Status == TransferStatus.Failed && IsUsbReadError(result.ErrorCode)).ToList();
            if (failed.Count == 0 || attempt == 2 || token.IsCancellationRequested) break;
            var wait = attempt == 0 ? 3 : 8;
            await Dispatcher.InvokeAsync(() => SetTransferStatus("Recovering iPhone access",
                $"The app will rescan and retry {failed.Count:N0} file(s) in {wait} seconds. Keep the iPhone connected and unlocked."));
            await Task.Delay(TimeSpan.FromSeconds(wait), token);
            var fresh = new List<MediaAsset>();
            await foreach (var item in source.ScanAsync(device, token))
                if (item.Kind is "Photo" or "Video") fresh.Add(item);
            var lookup = new ScanLookup(fresh);
            work = failed.Select(item => (Original: originalByKey[item.Asset.StableKey], Current: lookup.Find(item.Asset)))
                .Where(pair => pair.Current != null).Select(pair => (pair.Original, pair.Current!))
                .GroupBy(pair => pair.Item2.StableKey).Where(group => group.Count() == 1).Select(group => group.Single()).ToList();
        }
    }

    private void DisplayCounts(JobCounts counts, string title, string detail)
    {
        var (completed, alreadyCopied, skipped, failed) = counts.Values;
        SetTransferStatus(title, detail, completed, skipped, failed, alreadyCopied);
    }

    private static string JobDestination(TransferOptions options) => options.AlbumFolderName is { } album
        ? Path.Combine(options.Destination, album) : options.Destination;

    private static string JobState(TransferJobSummary job) => job.IsActive ? "In progress" : job.Unfinished > 0 ? "Interrupted"
        : job.Failed > 0 ? "Finished with failures" : "Complete";

    private static bool CanRetry(TransferStatus status) => status is TransferStatus.Failed or TransferStatus.Cancelled
        or TransferStatus.Interrupted or TransferStatus.Pending or TransferStatus.Running;

    private static bool IsAlreadyCopied(TransferResult result) => result.Status == TransferStatus.Skipped &&
        result.Reason is TransferOutcomeReason.IndexedCopy or TransferOutcomeReason.IdenticalContent;

    private static bool IsUsbReadError(string? error) => error is "DeviceReadFailedReconnectAndRescan" or
        "DisconnectedReconnectAndRescan" or "DeviceTimeout" or "SourceReadFailed" or "MediaUnavailableRescan" or "AccessUnavailableUnlockTrust";

    private static (string Label, string Detail) DescribeOutcome(TransferResult? result)
    {
        if (result == null || result.Status is TransferStatus.Pending or TransferStatus.Interrupted or TransferStatus.Running)
            return ("Interrupted", "This file did not finish. Scan the original iPhone, then retry.");
        if (result.Status == TransferStatus.Completed)
            return ("Copied", "Saved to Windows and passed the selected verification checks.");
        if (IsAlreadyCopied(result))
            return ("Already copied", result.Reason == TransferOutcomeReason.IdenticalContent
                ? "An identical file is already present." : "A verified prior copy is already in this destination.");
        if (result.Status == TransferStatus.Skipped)
            return ("Skipped by settings", result.Reason switch
            {
                TransferOutcomeReason.UserSkipped => "You chose to keep the existing file.",
                TransferOutcomeReason.DuplicateMediaPolicy => "The option to copy intentional duplicates was off.",
                _ => "Your existing-file setting kept the file already in the destination."
            });
        if (result.Status == TransferStatus.Cancelled)
            return ("Interrupted", "The transfer was cancelled before this file finished.");
        var detail = IsUsbReadError(result.ErrorCode)
            ? "The file could not be read over USB. Unlock the iPhone, confirm Trust, open the original in Photos to download it if needed, then reconnect and scan again."
            : result.ErrorCode switch
            {
                "InsufficientSpace" or "ReserveSpaceReached" or "DiskFull" => "Free space on the original destination drive, then retry.",
                "SizeMismatch" or "SourceLargerThanExpected" => "The bytes received differ from the iPhone’s reported size. Reconnect and scan again.",
                "PermissionDenied" => "Windows could not write to the original destination. Check its permissions.",
                "ChecksumMismatch" or "SampleMismatch" => "The copy failed verification. Retry after checking the device connection and destination drive.",
                _ => "The transfer could not finish. Check the USB connection and original destination, then retry."
            };
        return ("Failed", detail);
    }

    private sealed class ScanLookup(IReadOnlyList<MediaAsset> catalog)
    {
        private readonly ILookup<string, MediaAsset> exact = catalog.ToLookup(item => item.StableKey);
        private readonly ILookup<(string Device, string Identity, long? Size, string? Created, string? Modified), MediaAsset> fallback =
            catalog.ToLookup(FallbackKey);

        public MediaAsset? Find(MediaAsset original)
        {
            var match = exact[original.StableKey].FirstOrDefault();
            if (match == null)
            {
                var alternatives = fallback[FallbackKey(original)].Take(2).ToArray();
                if (alternatives.Length != 1) return null;
                match = alternatives[0];
            }
            return match with { OrganizationKind = original.OrganizationKind, OrganizationDate = original.OrganizationDate };
        }

        private static (string, string, long?, string?, string?) FallbackKey(MediaAsset item) =>
            (item.DeviceId, string.IsNullOrEmpty(item.PersistentId) ? "path:" + item.SourcePath.ToUpperInvariant()
                : "puid:" + item.PersistentId + "\u001f" + item.FileName.ToUpperInvariant(), item.Size, item.Created, item.Modified);
    }

    private sealed class JobCounts
    {
        private readonly Dictionary<string, TransferResult> recorded = [];
        public int Total { get; set; }
        public int Completed { get; private set; }
        public int AlreadyCopied { get; private set; }
        public int Skipped { get; private set; }
        public int Failed { get; private set; }
        public (int Completed, int AlreadyCopied, int Skipped, int Failed) Values => (Completed, AlreadyCopied, Skipped, Failed);

        public void Record(string key, TransferResult result)
        {
            if (recorded.TryGetValue(key, out var previous)) Adjust(previous, -1);
            recorded[key] = result;
            Adjust(result, 1);
        }

        private void Adjust(TransferResult result, int amount)
        {
            if (result.Status == TransferStatus.Completed) Completed += amount;
            else if (IsAlreadyCopied(result)) AlreadyCopied += amount;
            else if (result.Status == TransferStatus.Skipped) Skipped += amount;
            else if (result.Status == TransferStatus.Failed) Failed += amount;
        }
    }
}
