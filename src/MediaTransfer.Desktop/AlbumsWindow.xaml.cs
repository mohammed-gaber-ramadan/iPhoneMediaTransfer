using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace MediaTransfer.Desktop;

public sealed record AlbumRecordRow(string BaseName, string DateTaken, string Status, string Detail);

public sealed record AlbumViewRow(string Id, string Name, string SourceFile, IReadOnlyList<AlbumRecordRow> Records,
    bool IsEvaluated = true, int RepeatedRecordCount = 0)
{
    public int TotalRecords => Records.Count + RepeatedRecordCount;
}

public partial class AlbumsWindow : Window
{
    private const string Matched = "Matched";
    private const string Missing = "Missing";
    private const string Ambiguous = "Ambiguous";
    private const string NotChecked = "Not checked";
    private readonly Func<Window, Task<IReadOnlyList<AlbumViewRow>>> importAlbums;
    private readonly bool canExport;
    private IReadOnlyList<AlbumRecordRow> displayedRecords = [];
    private int matchedCount;
    private bool ready;
    private bool updatingRecords;
    private bool importing;
    private bool closed;
    private string? importError;

    public AlbumsWindow(IReadOnlyList<AlbumViewRow> albums, Func<Window, Task<IReadOnlyList<AlbumViewRow>>> importAlbums,
        bool canExport, string? selectedAlbumId = null)
    {
        this.importAlbums = importAlbums;
        this.canExport = canExport;
        InitializeComponent();
        Closed += (_, _) => closed = true;
        ready = true;
        ReplaceAlbums(albums, selectedAlbumId);
    }

    public string? RequestedExportAlbumId { get; private set; }
    public string? RequestedBrowseAlbumId { get; private set; }

    private AlbumViewRow? SelectedAlbum => AlbumsList.SelectedItem as AlbumViewRow;

    private void ReplaceAlbums(IReadOnlyList<AlbumViewRow> albums, string? selectedAlbumId)
    {
        AlbumsList.ItemsSource = albums;
        NoAlbumsText.Visibility = albums.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AlbumsList.Visibility = albums.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AlbumsList.SelectedItem = albums.FirstOrDefault(album => album.Id == selectedAlbumId) ?? albums.FirstOrDefault();
        ShowSelectedAlbum();
    }

    private async void ImportAlbums(object sender, RoutedEventArgs e)
    {
        if (importing) return;
        importing = true;
        importError = null;
        ImportButton.IsEnabled = false;
        UpdateActions();

        var selectedId = SelectedAlbum?.Id;
        var priorIds = ((IEnumerable<AlbumViewRow>)AlbumsList.ItemsSource).Select(album => album.Id).ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<AlbumViewRow>? albums = null;
        string? error = null;
        try { albums = await importAlbums(this); }
        catch (Exception) { error = "The album lists could not be loaded. Try importing them again."; }

        await Dispatcher.InvokeAsync(() =>
        {
            if (closed) return;
            importing = false;
            importError = error;
            ImportButton.IsEnabled = true;
            if (albums != null)
            {
                var newAlbum = albums.FirstOrDefault(album => !priorIds.Contains(album.Id));
                if (newAlbum != null) WorkspaceTabs.SelectedIndex = 0;
                ReplaceAlbums(albums, newAlbum?.Id ?? selectedId);
            }
            UpdateActions();
        });
    }

    private void AlbumChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready) ShowSelectedAlbum();
    }

    private void ShowSelectedAlbum()
    {
        var album = SelectedAlbum;
        AlbumDetails.DataContext = album;
        AlbumDetails.Visibility = album is null ? Visibility.Collapsed : Visibility.Visible;
        NoDetails.Visibility = album is null ? Visibility.Visible : Visibility.Collapsed;
        matchedCount = 0;
        displayedRecords = album?.Records ?? [];
        if (album is { IsEvaluated: false })
        {
            displayedRecords = displayedRecords.Select(record => record with
            {
                Status = NotChecked,
                Detail = "Scan your iPhone to check this record."
            }).ToList();
        }

        UpdateCounts(album);
        updatingRecords = true;
        SearchBox.Clear();
        StatusFilter.ItemsSource = album is { IsEvaluated: true }
            ? new[] { "All records", Matched, Missing, Ambiguous }
            : new[] { "All records" };
        StatusFilter.SelectedIndex = 0;
        StatusFilter.IsEnabled = album is { IsEvaluated: true };
        updatingRecords = false;
        ApplyFilters();
        UpdateActions();
    }

    private void UpdateCounts(AlbumViewRow? album)
    {
        RecordCount.Text = CountLabel(album?.TotalRecords ?? 0);
        var repeated = album?.RepeatedRecordCount ?? 0;
        RepeatedRecordsNote.Visibility = repeated > 0 ? Visibility.Visible : Visibility.Collapsed;
        RepeatedRecordsNote.Text = repeated == 1 ? "One repeated entry shares its match result with the original."
            : $"{CountLabel(repeated)} repeated entries share match results with their originals.";
        MatchCount.Text = MissingCount.Text = AmbiguousCount.Text = "—";
        if (album is not { IsEvaluated: true }) return;

        matchedCount = displayedRecords.Count(record => record.Status == Matched);
        MatchCount.Text = CountLabel(matchedCount);
        MissingCount.Text = CountLabel(displayedRecords.Count(record => record.Status == Missing));
        AmbiguousCount.Text = CountLabel(displayedRecords.Count(record => record.Status == Ambiguous));
    }

    private static string CountLabel(int count) => count.ToString("N0", CultureInfo.CurrentCulture);

    private void SearchChanged(object sender, TextChangedEventArgs e) => ApplyFilters();
    private void StatusChanged(object sender, SelectionChangedEventArgs e) => ApplyFilters();

    private void ApplyFilters()
    {
        if (!ready || updatingRecords) return;

        var search = SearchBox.Text.Trim();
        var status = StatusFilter.SelectedIndex > 0 ? (string?)StatusFilter.SelectedItem : null;
        var filtered = search.Length == 0 && status is null ? displayedRecords
            : displayedRecords.Where(record => (status is null || record.Status == status) &&
                record.BaseName.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var previous = RecordsGrid.SelectedItem as AlbumRecordRow;
        RecordsGrid.ItemsSource = filtered;
        RecordsGrid.SelectedItem = previous != null && filtered.Contains(previous) ? previous : filtered.FirstOrDefault();
        NoRecordsText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecordDetail.Text = (RecordsGrid.SelectedItem as AlbumRecordRow)?.Detail ?? "";
    }

    private void RecordChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready) RecordDetail.Text = (RecordsGrid.SelectedItem as AlbumRecordRow)?.Detail ?? "";
    }

    private void UpdateActions()
    {
        var album = SelectedAlbum;
        var showingAlbums = WorkspaceTabs.SelectedIndex == 0;
        var hasMatches = album is { IsEvaluated: true } && matchedCount > 0;
        BrowseButton.IsEnabled = showingAlbums && !importing && canExport && hasMatches;
        ExportButton.IsEnabled = BrowseButton.IsEnabled;
        ActionNote.Text = importing ? "Importing album lists…"
            : importError ?? (!showingAlbums || album is null ? ""
                : !album.IsEvaluated ? "Scan your iPhone to check the imported records."
                : !hasMatches ? "Scan the iPhone that contains this album's media, then check the results again."
                : !canExport ? "Album export is unavailable while a transfer is running."
                : "Export album copies matched items. Browse matches to select individual items.");
    }

    private void WorkspaceTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && ReferenceEquals(e.Source, WorkspaceTabs)) UpdateActions();
    }

    private void OpenGuide(object sender, RoutedEventArgs e) => GuideTab.IsSelected = true;

    private void BrowseMatches(object sender, RoutedEventArgs e)
    {
        if (!BrowseButton.IsEnabled || SelectedAlbum is not { } album) return;
        RequestedBrowseAlbumId = album.Id;
        DialogResult = true;
    }

    private void ExportAlbum(object sender, RoutedEventArgs e)
    {
        if (!ExportButton.IsEnabled || SelectedAlbum is not { } album) return;
        RequestedExportAlbumId = album.Id;
        DialogResult = true;
    }
}
