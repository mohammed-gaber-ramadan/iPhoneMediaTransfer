using System.Globalization;
using System.IO;
using System.Windows;
using MediaTransfer.Core;
using MediaTransfer.Infrastructure;
using Microsoft.Win32;

namespace MediaTransfer.Desktop;

public partial class MainWindow
{
    private sealed record LoadedAlbum(string Path, AlbumManifest Manifest);

    private readonly Dictionary<string, LoadedAlbum> importedAlbums = new(StringComparer.OrdinalIgnoreCase);
    private LoadedAlbum? activeAlbum;
    private AlbumManifest? albumManifest => activeAlbum?.Manifest;
    private HashSet<string> albumManifestMatches = [];
    private bool albumsOpening;

    private async void OpenAlbums(object sender, RoutedEventArgs e)
    {
        if (operation != null || albumsOpening) return;
        albumsOpening = true;
        UpdateButtons();
        try
        {
            var scannedDevice = scanComplete ? scannedDeviceId : null;
            var initial = await GetAlbumRowsAsync();
            if (lifetime.IsCancellationRequested || operation != null) return;
            var dialog = new AlbumsWindow(initial, async owner =>
            {
                await LoadAlbumListsAsync(owner);
                return await GetAlbumRowsAsync();
            }, scannedDevice != null, activeAlbum?.Path) { Owner = this };
            if (dialog.ShowDialog() != true) return;

            var requestedId = dialog.RequestedExportAlbumId ?? dialog.RequestedBrowseAlbumId;
            if (requestedId == null || !importedAlbums.TryGetValue(requestedId, out var album)) return;
            if (!scanComplete || scannedDeviceId != scannedDevice)
            {
                ManifestStatus.Text = "Scan your iPhone again to see the matches for this album.";
                return;
            }
            ActivateAlbum(album);
            if (dialog.RequestedExportAlbumId != null)
                await Import(assets.Where(asset => albumManifestMatches.Contains(asset.StableKey)).ToList(), false);
        }
        catch (Exception ex)
        {
            ManifestStatus.Text = "The Albums screen could not finish. Your imported album lists are still available in this session.";
            Services.Log("albums_view_failed", new { error = ErrorCode(ex) });
        }
        finally
        {
            albumsOpening = false;
            UpdateButtons();
        }
    }

    private async void ImportAlbumManifest(object sender, RoutedEventArgs e)
    {
        if (operation != null || albumsOpening) return;
        albumsOpening = true;
        UpdateButtons();
        try
        {
            var imported = await LoadAlbumListsAsync(this);
            if (imported.Count > 0 && !lifetime.IsCancellationRequested && operation == null)
                ActivateAlbum(imported[0]);
        }
        catch (Exception ex)
        {
            ManifestStatus.Text = "The album lists could not be imported.";
            Services.Log("manifest_failed", new { error = ErrorCode(ex) });
        }
        finally
        {
            albumsOpening = false;
            UpdateButtons();
        }
    }

    private async Task<IReadOnlyList<LoadedAlbum>> LoadAlbumListsAsync(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose one or more IMT album manifests",
            Filter = "IMT album manifests (*.imt-album.txt)|*.imt-album.txt|Text files (*.txt)|*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true,
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
        if (dialog.ShowDialog(owner) != true) return [];

        var paths = dialog.FileNames;
        var token = lifetime.Token;
        var (accepted, errors) = await Task.Run(() =>
        {
            var loaded = new List<LoadedAlbum>();
            var rejected = new List<string>();
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                try { loaded.Add(new LoadedAlbum(path, AlbumManifest.Load(path))); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    rejected.Add($"{Path.GetFileName(path)} — {ExplainManifest(ex)}");
                    Services.Log("manifest_failed", new { error = ErrorCode(ex) });
                }
            }
            return (loaded, rejected);
        }, token);
        token.ThrowIfCancellationRequested();
        foreach (var album in accepted)
        {
            importedAlbums[album.Path] = album;
            if (string.Equals(activeAlbum?.Path, album.Path, StringComparison.OrdinalIgnoreCase))
            {
                activeAlbum = album;
                RefreshAlbumManifestMatches();
                RefreshMediaView();
            }
            Services.Log("manifest_loaded", new { records = album.Manifest.RecordCount, uniqueRecords = album.Manifest.UniqueRecordCount });
        }
        if (errors.Count > 0)
        {
            var remaining = errors.Count > 5 ? $"\n\nPlus {errors.Count - 5:N0} other unreadable lists." : "";
            MessageBox.Show(owner, string.Join("\n\n", errors.Take(5)) + remaining, "Some album lists could not be read",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        return accepted;
    }

    private Task<IReadOnlyList<AlbumViewRow>> GetAlbumRowsAsync()
    {
        var saved = importedAlbums.Values.ToArray();
        var evaluated = scanComplete;
        var catalog = evaluated ? assets.ToArray() : [];
        var copyDuplicates = IncludeDuplicates.IsChecked == true;
        var token = lifetime.Token;
        return Task.Run<IReadOnlyList<AlbumViewRow>>(() =>
        {
            var rows = new List<AlbumViewRow>(saved.Length);
            foreach (var album in saved)
            {
                token.ThrowIfCancellationRequested();
                var records = album.Manifest.ResolveMatches(catalog, copyDuplicates).Records
                    .Select(record => new AlbumRecordRow(record.BaseName,
                        record.DateTaken.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        evaluated ? record.Status.ToString() : "Not checked",
                        evaluated ? record.Reason : "Scan your iPhone to check this record.")).ToArray();
                rows.Add(new AlbumViewRow(album.Path, album.Manifest.AlbumName, Path.GetFileName(album.Path), records,
                    evaluated, album.Manifest.DuplicateRecordCount));
            }
            return rows;
        }, token);
    }

    private void ActivateAlbum(LoadedAlbum album)
    {
        activeAlbum = album;
        RefreshAlbumManifestMatches();
        ResetMediaFilters(collectionIndex: 5, resetSort: false);
        MediaGrid.SelectAll();
        UpdateSelection();
        if (scanComplete)
        {
            try { album.Manifest.EnsureExportFolder(Destination.Text); }
            catch (Exception ex)
            {
                ManifestStatus.Text += " The folder will be created when transfer starts.";
                Services.Log("album_folder_prepare_failed", new { error = ErrorCode(ex) });
            }
        }
    }

    private void ClearAlbumManifest(object sender, RoutedEventArgs e)
    {
        activeAlbum = null;
        albumManifestMatches.Clear();
        ManifestStatus.Text = "";
        ResetMediaFilters(collectionIndex: 0, resetSort: false);
        MediaGrid.UnselectAll();
        UpdateSelection();
    }

    private void RefreshAlbumManifestMatches()
    {
        albumManifestMatches.Clear();
        if (albumManifest is not { } album) return;
        if (!scanComplete)
        {
            ManifestStatus.Text = $"{album.AlbumName} · Scan your iPhone to check the album matches.";
            return;
        }
        var result = album.ResolveMatches(assets, IncludeDuplicates.IsChecked == true);
        albumManifestMatches = result.Assets.Select(asset => asset.StableKey).ToHashSet(StringComparer.Ordinal);
        var missing = result.Records.Count(record => record.Status == AlbumRecordStatus.Missing);
        var ambiguous = result.Records.Count(record => record.Status == AlbumRecordStatus.Ambiguous);
        var repeated = album.DuplicateRecordCount > 0 ? $" · {album.DuplicateRecordCount:N0} repeated list entries" : "";
        ManifestStatus.Text = $"{album.AlbumName} · {result.Assets.Count:N0} files for export · {missing:N0} missing · {ambiguous:N0} ambiguous{repeated}";
    }
}
