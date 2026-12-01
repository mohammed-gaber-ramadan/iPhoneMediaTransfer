using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using MediaTransfer.Core;
using MediaTransfer.Infrastructure;
using Microsoft.Win32;

namespace MediaTransfer.Desktop;

public partial class MainWindow : Window
{
    private const string StandardPattern = "{MediaType}\\{Year}\\{Month} {MonthName}";
    private const string AppleDeviceHelpUrl = "https://support.apple.com/en-us/120267";
    private readonly ObservableCollection<MediaAsset> assets = [];
    private readonly ObservableCollection<string> sourceFolders = [];
    private readonly ListCollectionView view;
    private readonly IMediaSource source;
    private readonly Lazy<TransferHistoryStore> history = new(() => new(Path.Combine(Services.DataDirectory, "transfer-history.sqlite3")));
    private readonly TransferService transfer;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly PauseGate pause = new();
    private AlbumManifest? albumManifest;
    private HashSet<string> albumManifestMatches = [];
    private CancellationTokenSource? operation;
    private readonly CancellationTokenSource lifetime = new();
    private bool refreshing, initialized, closingAfterCancel, scanComplete, updatingSelectAll;
    private string? scannedDeviceId;
    private string SettingsPath => Path.Combine(Services.DataDirectory, "settings.json");

    public MainWindow()
    {
        InitializeComponent();
        (source, _, transfer) = Services.Create();
        view = (ListCollectionView)CollectionViewSource.GetDefaultView(assets);
        view.Filter = Matches;
        MediaGrid.ItemsSource = view;
        Verification.ItemsSource = Enum.GetValues<VerificationMode>(); Verification.SelectedItem = VerificationMode.Standard;
        Duplicates.ItemsSource = Enum.GetValues<DuplicateMode>(); Duplicates.SelectedItem = DuplicateMode.Smart;
        VersionText.Text = $"Version {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0"} · Portable";
        Destination.Text = @"D:\";
        try
        {
            if (File.Exists(SettingsPath))
            {
                var saved = JsonSerializer.Deserialize<TransferOptions>(File.ReadAllText(SettingsPath));
                if (saved != null) { Verification.SelectedItem = saved.Verification; Duplicates.SelectedItem = saved.Duplicates; }
            }
        }
        catch (Exception e) when (e is IOException or JsonException) { SetTransferStatus("Defaults restored", "Saved settings could not be loaded; defaults are active."); }
        // The user requested a selected default; it is still not persisted as a claim about another phone.
        Originals.IsChecked = true;
        IncludeDuplicates.IsChecked = true;
        initialized = true;
        UpdateFilterStatus();
        UpdateDestinationStatus();
        Services.Log("app_start", new { version = VersionText.Text, windows = Environment.OSVersion.VersionString });
        Loaded += async (_, _) => await RefreshAsync();
        timer.Tick += async (_, _) => { if (operation == null) await RefreshAsync(); };
        timer.Start();
        Closing += OnClosing;
        UpdateButtons();
    }
    private async Task RefreshAsync()
    {
        if (refreshing || operation != null) return;
        refreshing = true;
        var selected = (Devices.SelectedItem as DeviceInfo)?.Id;
        try
        {
            var list = new List<DeviceInfo>();
            await foreach (var d in source.DiscoverAsync(lifetime.Token)) list.Add(d);
            var previousIds = (Devices.ItemsSource as IEnumerable<DeviceInfo>)?.Select(d => d.Id).ToArray() ?? [];
            if (!previousIds.SequenceEqual(list.Select(d => d.Id)))
            {
                Devices.ItemsSource = list;
                Devices.SelectedItem = list.FirstOrDefault(d => d.Id == selected) ??
                    (list.Count == 1 ? list[0] : null);
            }
            if (list.Count == 0)
            {
                scanComplete = false;
                DeviceStatus.Text = "No iPhone found. Connect and unlock it, then tap Trust if prompted.";
                DeviceDetail.Text = HasAppleDeviceSupport()
                    ? "Apple device support is available. Check the USB cable and reconnect the unlocked iPhone."
                    : "Apple device support could not be detected. Use Apple device help to install Apple Devices, then reconnect the iPhone.";
            }
            else if (Devices.SelectedItem == null) DeviceStatus.Text = "Choose the iPhone you want to scan.";
            else if (!scanComplete)
            {
                DeviceStatus.Text = "Connected and ready to scan.";
                DeviceDetail.Text = $"{((DeviceInfo)Devices.SelectedItem).Name} · iOS version is not provided by the Windows USB interface.";
            }
            Services.Log("device_refresh", new { count = list.Count, selected = Devices.SelectedItem != null, appleSupportDetected = HasAppleDeviceSupport() });
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { DeviceStatus.Text = Explain(e); Services.Log("device_refresh_failed", new { error = ErrorCode(e) }); }
        finally { refreshing = false; UpdateButtons(); }
    }
    private async void RefreshDevices(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void DeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized) return;
        var id = (Devices.SelectedItem as DeviceInfo)?.Id;
        if (id != scannedDeviceId) { assets.Clear(); scanComplete = false; scannedDeviceId = null; }
        UpdateButtons();
    }
    private async void ScanMedia(object sender, RoutedEventArgs e)
    {
        if (Devices.SelectedItem is not DeviceInfo device || operation != null) return;
        await Operate(async token =>
        {
            scanComplete = false; assets.Clear(); scannedDeviceId = device.Id;
            DeviceStatus.Text = "Scanning… unlock the phone and keep it connected.";
            // Batch UI additions. Metadata enumeration and pipe I/O never run on the UI thread.
            await Task.Run(async () =>
            {
                var batch = new List<MediaAsset>(100);
                await foreach (var a in source.ScanAsync(device, token))
                {
                    if (a.Kind is "Photo" or "Video") batch.Add(a);
                    if (batch.Count >= 100)
                    {
                        var ready = batch.ToArray(); batch.Clear();
                        await Dispatcher.InvokeAsync(() => { foreach (var item in ready) assets.Add(item); DeviceStatus.Text = $"Scanning {assets.Count:N0} resources…"; });
                    }
                }
                if (batch.Count > 0) await Dispatcher.InvokeAsync(() => { foreach (var item in batch) assets.Add(item); });
            }, token);
            scanComplete = true;
            sourceFolders.Clear();
            foreach (var folder in assets.Select(a => a.SourceFolder).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
                sourceFolders.Add(folder);
            SourceFolderFilter.ItemsSource = sourceFolders;
            DeviceStatus.Text = assets.Count == 0 ? "No photos or videos were exposed. Check unlock, Trust, and locally downloaded originals." : $"Scan complete · {assets.Count:N0} photos and videos ready";
            DeviceDetail.Text = $"{device.Name} · Read-only USB scan · iOS version unavailable through Windows";
            Services.Log("scan_completed", new { mediaCount = assets.Count, photos = assets.Count(a => a.Kind == "Photo"), videos = assets.Count(a => a.Kind == "Video") });
            RefreshAlbumManifestMatches();
            view.Refresh();
            UpdateSelection();
        });
    }
    private bool Matches(object item)
    {
        if (item is not MediaAsset a) return false;
        var collection = (CollectionFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (collection == "Photos" && a.Kind != "Photo") return false;
        if (collection == "Videos" && a.Kind != "Video") return false;
        if (collection == "Recent media" && (a.SourceDate == null || a.SourceDate < DateTime.Today.AddDays(-30))) return false;
        if (collection == "Source folders" && SourceFolderFilter.SelectedItem is string folder && !a.SourceFolder.Equals(folder, StringComparison.OrdinalIgnoreCase)) return false;
        if (collection == "Imported album" && (albumManifest == null || !albumManifestMatches.Contains(a.StableKey))) return false;
        if (!string.IsNullOrWhiteSpace(Search.Text) && !a.FileName.Contains(Search.Text, StringComparison.OrdinalIgnoreCase) && !a.SourcePath.Contains(Search.Text, StringComparison.OrdinalIgnoreCase)) return false;
        var type = (TypeFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (type == "Photos only" && a.Kind != "Photo") return false;
        if (type == "Videos only" && a.Kind != "Video") return false;
        if (FromDate.SelectedDate is { } from && (a.SourceDate == null || a.SourceDate < from)) return false;
        if (ToDate.SelectedDate is { } to && (a.SourceDate == null || a.SourceDate >= to.AddDays(1))) return false;
        if (double.TryParse(MinSize.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var mb) && (a.Size == null || a.Size < mb * 1_000_000)) return false;
        return true;
    }
    private void FilterChanged(object sender, RoutedEventArgs e) { if (initialized) { view.Refresh(); UpdateSelection(); UpdateFilterStatus(); UpdateButtons(); } }
    private void LargeVideos(object sender, RoutedEventArgs e) { TypeFilter.SelectedIndex = 2; MinSize.Text = "1000"; UpdateFilterStatus(); }
    private void ClearFilters(object sender, RoutedEventArgs e)
    {
        CollectionFilter.SelectedIndex = 0;
        SourceFolderFilter.SelectedItem = null;
        Search.Clear();
        TypeFilter.SelectedIndex = 0;
        FromDate.SelectedDate = null;
        ToDate.SelectedDate = null;
        MinSize.Clear();
        view.Refresh();
        UpdateSelection();
        UpdateFilterStatus();
    }
    private void UpdateFilterStatus()
    {
        if (!initialized) return;
        var active = new List<string>();
        if (CollectionFilter.SelectedIndex > 0) active.Add((CollectionFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "media view");
        if (SourceFolderFilter.SelectedItem is string) active.Add("source folder");
        if (!string.IsNullOrWhiteSpace(Search.Text)) active.Add("search");
        if (TypeFilter.SelectedIndex > 0) active.Add((TypeFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "media type");
        if (FromDate.SelectedDate != null || ToDate.SelectedDate != null) active.Add("date range");
        if (double.TryParse(MinSize.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var mb)) active.Add($"minimum {mb:N0} MB");
        FilterStatus.Text = active.Count == 0 ? "No additional filters" : "Active: " + string.Join(" · ", active);
    }
    private void SelectMatching(object sender, RoutedEventArgs e) { MediaGrid.SelectAll(); UpdateSelection(); }
    private void ClearSelection(object sender, RoutedEventArgs e) { MediaGrid.UnselectAll(); UpdateSelection(); }
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) { if (initialized) { UpdateSelection(); UpdateButtons(); } }
    private void RowSelectionCheckBoxMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not CheckBox checkBox || ItemsControl.ContainerFromElement(MediaGrid, checkBox) is not DataGridRow row) return;
        row.IsSelected = !row.IsSelected;
        e.Handled = true;
    }
    private void RowSelectionCheckBoxClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox || ItemsControl.ContainerFromElement(MediaGrid, checkBox) is not DataGridRow row) return;
        row.IsSelected = checkBox.IsChecked == true;
        e.Handled = true;
    }
    private void UpdateSelection()
    {
        var selected = MediaGrid.SelectedItems.Cast<MediaAsset>().ToList();
        var matching = view.Cast<MediaAsset>().ToList();
        updatingSelectAll = true;
        try
        {
            SelectAllCheckBox.IsChecked = matching.Count == 0 ? false : matching.All(selected.Contains) ? true :
                matching.Any(selected.Contains) ? null : false;
        }
        finally { updatingSelectAll = false; }
        SelectionSummary.Text = $"{selected.Count:N0} selected · {selected.Sum(a => a.Size ?? 0) / 1_000_000d:N1} MB · {matching.Count:N0} matching";
        UpdateDestinationStatus();
    }
    private void SelectAllToggled(object sender, RoutedEventArgs e)
    {
        if (updatingSelectAll || !initialized) return;
        if (SelectAllCheckBox.IsChecked == true) MediaGrid.SelectAll();
        else MediaGrid.UnselectAll();
        UpdateSelection();
    }
    private CollisionChoice AskCollision(string path)
    {
        var choice = MessageBox.Show(this, $"{Path.GetFileName(path)} exists.\nYes: replace it after verification.\nNo: keep both with a new filename.\nCancel: stop this import.", "Existing file", MessageBoxButton.YesNoCancel);
        return choice == MessageBoxResult.Yes ? CollisionChoice.Replace : choice == MessageBoxResult.No ? CollisionChoice.Rename : CollisionChoice.Cancel;
    }
    private async Task Operate(Func<CancellationToken, Task> action)
    {
        if (operation != null) return;
        operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); UpdateButtons();
        try { await action(operation.Token); }
        catch (OperationCanceledException) { SetTransferStatus("Transfer cancelled", "Completed files were kept. Scan again before retrying."); Services.Log("operation_cancelled", new { }); }
        catch (Exception ex) { SetTransferStatus("Transfer stopped", Explain(ex)); Services.Log("operation_failed", new { error = ErrorCode(ex) }); }
        finally
        {
            operation.Dispose(); operation = null; pause.Resume(); PauseButton.Content = "Pause after file"; PauseButton.IsEnabled = false;
            UpdateButtons(); if (closingAfterCancel) Close();
        }
    }
    private void UpdateButtons()
    {
        if (!initialized) return;
        bool idle = operation == null;
        Devices.IsEnabled = idle; RefreshButton.IsEnabled = idle; ScanButton.IsEnabled = idle && Devices.SelectedItem != null;
        TransferSettings.IsEnabled = idle;
        CopyButton.IsEnabled = idle && scanComplete && MediaGrid.SelectedItems.Count > 0;
        ImportButton.IsEnabled = idle && scanComplete;
        ImportButton.Content = IsManifestView ? "Export new from album" : "Import new media";
        HistoryButton.IsEnabled = idle;
        ManifestButton.IsEnabled = idle && scanComplete;
        ClearManifestButton.IsEnabled = idle && albumManifest != null;
        CancelButton.IsEnabled = !idle;
    }
    private void PauseResume(object sender, RoutedEventArgs e)
    {
        if (pause.IsPaused) { pause.Resume(); PauseButton.Content = "Pause after file"; }
        else { pause.Pause(); PauseButton.Content = "Resume"; }
    }
    private void CancelOperation(object sender, RoutedEventArgs e) => operation?.Cancel();
    private void BrowseDestination(object sender, RoutedEventArgs e)
    {
        var initial = Directory.Exists(Destination.Text) ? Path.GetFullPath(Destination.Text) : @"D:\";
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose the exact destination folder",
            InitialDirectory = initial,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        var fullPath = Path.GetFullPath(dialog.FolderName);
        var root = Path.GetPathRoot(fullPath);
        var selected = root?.Equals(fullPath, StringComparison.OrdinalIgnoreCase) == true
            ? fullPath
            : Path.TrimEndingDirectorySeparator(fullPath);
        Destination.Text = selected;
        Destination.CaretIndex = Destination.Text.Length;
        DestinationStatus.Text = $"Selected folder: {selected}";
        Services.Log("destination_selected", new { destination = selected });
    }
    private void DestinationChanged(object sender, TextChangedEventArgs e) { if (initialized) UpdateDestinationStatus(); }
    private void ImportAlbumManifest(object sender, RoutedEventArgs e)
    {
        if (!scanComplete) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose an IMT album manifest",
            Filter = "IMT album manifest (*.imt-album.txt)|*.imt-album.txt|Text files (*.txt)|*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
        if (dialog.ShowDialog(this) != true) return;
        AlbumManifest loadedManifest;
        try
        {
            loadedManifest = AlbumManifest.Load(dialog.FileName);
        }
        catch (Exception ex)
        {
            ManifestStatus.Text = ExplainManifest(ex);
            Services.Log("manifest_failed", new { error = ErrorCode(ex) });
            return;
        }

        albumManifest = loadedManifest;
        try
        {
            CollectionFilter.SelectedIndex = 5;
            RefreshAlbumManifestMatches();
            view.Refresh();
            MediaGrid.SelectAll();
            UpdateSelection();
            UpdateButtons();
            Services.Log("manifest_loaded", new { records = albumManifest.RecordCount, uniqueRecords = albumManifest.UniqueRecordCount, repeatedRecords = albumManifest.DuplicateRecordCount, includeDuplicateMedia = IncludeDuplicates.IsChecked == true, matched = albumManifestMatches.Count });
        }
        catch (Exception ex)
        {
            ManifestStatus.Text = "The album list was read, but its matches could not be displayed. Scan the iPhone again and retry.";
            Services.Log("manifest_match_failed", new { error = ErrorCode(ex) });
            return;
        }

        try
        {
            var albumFolder = albumManifest.EnsureExportFolder(Destination.Text);
            ManifestStatus.Text += $" Album folder ready: {albumFolder}.";
        }
        catch (Exception ex)
        {
            ManifestStatus.Text += " The album is ready; its destination folder will be created when transfer starts.";
            Services.Log("album_folder_prepare_failed", new { error = ErrorCode(ex) });
        }
    }
    private void ClearAlbumManifest(object sender, RoutedEventArgs e)
    {
        albumManifest = null;
        albumManifestMatches.Clear();
        CollectionFilter.SelectedIndex = 0;
        ManifestStatus.Text = "Album manifest cleared. All media views remain available.";
        if (IsManifestView) MediaGrid.SelectAll(); else MediaGrid.UnselectAll();
        view.Refresh();
        UpdateSelection();
        UpdateButtons();
    }
    private void RefreshAlbumManifestMatches()
    {
        if (albumManifest == null) { albumManifestMatches.Clear(); return; }
        var includeDuplicates = IncludeDuplicates.IsChecked == true;
        var result = albumManifest.ResolveMatches(assets, includeDuplicates);
        albumManifestMatches = result.Assets.Select(a => a.StableKey).ToHashSet(StringComparer.Ordinal);
        var fallbackDetails = new List<string>();
        if (result.UniqueNameFallbackMatches > 0) fallbackDetails.Add($"{result.UniqueNameFallbackMatches:N0} matched by unique file name after a date mismatch");
        if (result.ImportedNameTimestampFallbackMatches > 0) fallbackDetails.Add($"{result.ImportedNameTimestampFallbackMatches:N0} imported items matched by a unique nearby timestamp");
        var fallback = fallbackDetails.Count == 0 ? "" : $" ({string.Join("; ", fallbackDetails)})";
        var repeatedLabel = albumManifest.DuplicateRecordCount == 1 ? "entry" : "entries";
        var copyLabel = albumManifest.DuplicateRecordCount == 1 ? "an intentional copy" : "intentional copies";
        var duplicates = albumManifest.DuplicateRecordCount == 0 ? "" : includeDuplicates
            ? $" {albumManifest.DuplicateRecordCount:N0} repeated album {repeatedLabel} will be treated as {copyLabel}."
            : $" {albumManifest.DuplicateRecordCount:N0} repeated album {repeatedLabel} will be skipped by your duplicate setting.";
        var missing = Math.Max(0, albumManifest.UniqueRecordCount - result.MatchedUniqueRecords);
        var recovery = missing == 0 ? "All album items were found." : $"{missing:N0} item(s) were not found on this scan. If the phone was reset or media changed, create a new album list and scan again.";
        ManifestStatus.Text = $"{albumManifest.AlbumName}: {result.Assets.Count:N0} transfer files matched from {albumManifest.UniqueRecordCount:N0} unique album entries.{duplicates}{fallback} {recovery}";
    }
    private void DuplicateMediaOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        RefreshAlbumManifestMatches();
        view.Refresh();
        if (IsManifestView) MediaGrid.SelectAll(); else MediaGrid.UnselectAll();
        UpdateSelection();
        SetTransferStatus("Transfer option updated", IncludeDuplicates.IsChecked == true
            ? "Intentional duplicate media will be copied as separate files with collision-safe names."
            : "One deterministic copy will be used for media with matching filename and metadata.");
    }
    private void OpenAppleDeviceHelp(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(AppleDeviceHelpUrl) { UseShellExecute = true }); }
        catch (Exception ex) { SetTransferStatus("Unable to open help", Explain(ex)); }
    }
    private void OpenDestination(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Directory.Exists(Destination.Text)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Path.GetFullPath(Destination.Text) }, UseShellExecute = false });
        }
        catch (Exception ex) { SetTransferStatus("Unable to open destination", Explain(ex)); }
    }
    private void OpenLogs(object sender, RoutedEventArgs e) => OpenSupportPath(Services.LogPath);
    private void OpenLastReport(object sender, RoutedEventArgs e) => OpenSupportPath(Services.LastReportPath);
    private void OpenSupportPath(string path)
    {
        try
        {
            Directory.CreateDirectory(Services.DataDirectory);
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path }, UseShellExecute = false });
            else Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Services.DataDirectory }, UseShellExecute = false });
        }
        catch (Exception ex) { SetTransferStatus("Unable to open support file", Explain(ex)); }
    }
    private void SetTransferStatus(string title, string detail, int? completed = null, int? skipped = null, int? failed = null, int? alreadyCopied = null)
    {
        ProgressTitle.Text = title;
        ProgressText.Text = detail;
        if (completed is { } copied) CompletedStatus.Text = $"Copied: {copied:N0}";
        if (skipped is { } ignored) SkippedStatus.Text = $"Skipped by settings: {ignored:N0}";
        if (alreadyCopied is { } existing) AlreadyCopiedStatus.Text = $"Already copied: {existing:N0}";
        if (failed is { } unavailable) FailedStatus.Text = $"Failed: {unavailable:N0}";
    }
    private void UpdateDestinationStatus()
    {
        try
        {
            if (!Path.IsPathFullyQualified(Destination.Text)) { DestinationStatus.Text = "Choose a full folder path."; return; }
            var root = Path.GetPathRoot(Path.GetFullPath(Destination.Text));
            if (string.IsNullOrEmpty(root)) { DestinationStatus.Text = "Choose a valid destination."; return; }
            var drive = new DriveInfo(root);
            if (!drive.IsReady) { DestinationStatus.Text = "This drive is not ready."; return; }
            var selected = MediaGrid.SelectedItems.Cast<MediaAsset>().Sum(a => a.Size ?? 0);
            DestinationStatus.Text = $"{drive.AvailableFreeSpace / 1_000_000_000d:N1} GB available" +
                (selected > 0 ? $" · selection needs {selected / 1_000_000_000d:N2} GB plus safety reserve" : "");
        }
        catch (Exception) { DestinationStatus.Text = "This destination is currently unavailable."; }
    }
    private static string RecommendedDestination()
    {
        var drives = DriveInfo.GetDrives().Select(d =>
        {
            try { return new DestinationDrive(d.RootDirectory.FullName, d.IsReady, d.DriveType == DriveType.Fixed, d.IsReady ? d.AvailableFreeSpace : 0); }
            catch (IOException) { return new DestinationDrive(d.Name, false, d.DriveType == DriveType.Fixed, 0); }
        });
        return DestinationRecommendation.Choose(drives, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
    }
    private static bool IsUsableDestination(string path)
    {
        try { var root = Path.GetPathRoot(Path.GetFullPath(path)); return !string.IsNullOrEmpty(root) && new DriveInfo(root).IsReady; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
    private static bool HasAppleDeviceSupport()
    {
        try
        {
            if (File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "drivers", "usbaapl64.sys"))) return true;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                foreach (var service in new[] { "usbaapl64", "usbaapl", "Apple Mobile Device Service" })
                {
                    using var key = machine.OpenSubKey($"SYSTEM\\CurrentControlSet\\Services\\{service}");
                    if (key != null) return true;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return false;
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (operation != null) { e.Cancel = true; closingAfterCancel = true; operation.Cancel(); return; }
        timer.Stop(); lifetime.Cancel();
        if (history.IsValueCreated) history.Value.Dispose();
    }
    private static string Explain(Exception e) => e is SourceFailure sf ? sf.Code switch
    {
        "AccessUnavailableUnlockTrust" => "Access unavailable. Unlock iPhone, tap Trust, and scan again.",
        "WorkerMissing" => "A required USB component is missing. Extract the complete portable folder again, then reopen the app.",
        "DeviceTimeout" => "The device stopped responding. Check the cable, unlock the phone, then reconnect and rescan.",
        _ => "The iPhone stopped responding. Reconnect it, unlock it, and scan again."
    } : e is IOException && e.Message == "InsufficientSpace" ? "Not enough free space for the selection plus the 2 GiB reserve." :
        e is IOException && e.Message == "Fat32FileLimit" ? "The destination uses FAT32. Use an NTFS or exFAT drive for files larger than 4 GB." :
        e is IOException && e.Message == "SizeUnavailable" ? "The iPhone did not report a file size. Open the original in Photos, then reconnect and scan again." :
        e is UnauthorizedAccessException ? "Destination access denied. Choose a writable folder." :
        e is IOException && e.Message == "UnsupportedMediaType" ? "Only photos and videos can be transferred." :
        "The operation could not be completed. Check the iPhone connection and destination, then try again.";
    private static string ExplainManifest(Exception e)
    {
        if (e is not IOException io) return "Unable to read this album list. Select an accessible text file created by the iPhone Shortcut.";
        var separator = io.Message.IndexOf(':');
        var line = separator >= 0 ? io.Message[(separator + 1)..] : null;
        return io.Message.Split(':')[0] switch
        {
            "ManifestHeaderInvalid" => "Unable to read this album list. Its header is missing or it is not an IMT album manifest.",
            "ManifestAlbumMissing" => "Unable to read this album list. The album name is missing.",
            "ManifestRecordInvalid" => $"Unable to read this album list. Line {line} has an invalid filename or date.",
            "ManifestHasNoRecords" => "This album list contains no media records. Create it again from the iPhone Shortcut.",
            _ => "Unable to read this album list. Check the file and try again."
        };
    }
    private static string ErrorCode(Exception e) => e is SourceFailure sf ? sf.Code : e is IOException io ? io.Message.Split(':')[0] : e.GetType().Name;
}
