using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MediaTransfer.Core;

namespace MediaTransfer.Desktop;

public partial class MainWindow
{
    private bool changingMediaFilters;
    private bool syncingSort;

    private static readonly (string? Property, ListSortDirection Direction)[] ToolbarSorts =
    [
        (null, ListSortDirection.Ascending),
        (nameof(MediaAsset.SourceDate), ListSortDirection.Descending),
        (nameof(MediaAsset.SourceDate), ListSortDirection.Ascending),
        (nameof(MediaAsset.FileName), ListSortDirection.Ascending),
        (nameof(MediaAsset.FileName), ListSortDirection.Descending),
        (nameof(MediaAsset.Size), ListSortDirection.Descending),
        (nameof(MediaAsset.Size), ListSortDirection.Ascending)
    ];

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (initialized && !changingMediaFilters) RefreshMediaView();
    }

    private void RefreshMediaView()
    {
        view.Refresh();
        UpdateSelection();
        UpdateFilterStatus();
        UpdateButtons();
        UpdateMediaPreview();
    }

    private void LargeVideos(object sender, RoutedEventArgs e)
    {
        TypeFilter.SelectedIndex = 2;
        MinSize.Text = "1000";
    }

    private void ClearFilters(object sender, RoutedEventArgs e) =>
        ResetMediaFilters(collectionIndex: IsManifestView ? 5 : 0, resetSort: true);

    private void ResetMediaFilters(int collectionIndex, bool resetSort)
    {
        changingMediaFilters = true;
        try
        {
            CollectionFilter.SelectedIndex = collectionIndex;
            SourceFolderFilter.SelectedItem = null;
            Search.Clear();
            TypeFilter.SelectedIndex = 0;
            FormatFilter.SelectedIndex = 0;
            FromDate.SelectedDate = null;
            ToDate.SelectedDate = null;
            MinSize.Clear();
            if (resetSort) SortFiles.SelectedIndex = 0;
        }
        finally { changingMediaFilters = false; }
        RefreshMediaView();
    }

    private static string FileFormat(MediaAsset asset) => Path.GetExtension(asset.FileName).TrimStart('.').ToUpperInvariant();

    private void UpdateFormats()
    {
        var previous = FormatFilter.SelectedItem as string;
        var formats = assets.Select(FileFormat).Where(format => format.Length != 0).Distinct().Order().Prepend("All formats").ToArray();
        changingMediaFilters = true;
        try
        {
            FormatFilter.ItemsSource = formats;
            FormatFilter.SelectedItem = previous != null && formats.Contains(previous) ? previous : formats[0];
        }
        finally { changingMediaFilters = false; }
    }

    private void SortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || syncingSort || SortFiles.SelectedIndex < 0) return;
        var (property, direction) = ToolbarSorts[SortFiles.SelectedIndex];
        SortMedia(property, direction);
    }

    private void SortByColumn(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var property = e.Column.SortMemberPath;
        if (string.IsNullOrEmpty(property)) return;
        var direction = e.Column.SortDirection == ListSortDirection.Ascending
            ? ListSortDirection.Descending : ListSortDirection.Ascending;
        syncingSort = true;
        try { SortFiles.SelectedIndex = Array.IndexOf(ToolbarSorts, (property, direction)); }
        finally { syncingSort = false; }
        SortMedia(property, direction);
    }

    private void SortMedia(string? property, ListSortDirection direction)
    {
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            if (property != null) view.SortDescriptions.Add(new SortDescription(property, direction));
        }
        foreach (var column in MediaGrid.Columns)
            column.SortDirection = property != null && column.SortMemberPath == property ? direction : null;
    }

    private void CurrentMediaChanged(object sender, EventArgs e) => UpdateMediaPreview();

    private void UpdateMediaPreview()
    {
        if (!initialized) return;
        MediaAsset? media = null;
        if (scanComplete && operation == null)
        {
            media = MediaGrid.CurrentItem as MediaAsset;
            if (media == null || !MediaGrid.SelectedItems.Contains(media))
                media = MediaGrid.SelectedItem as MediaAsset;
        }
        PreviewPane.SetSelection(source, media);
    }
}
