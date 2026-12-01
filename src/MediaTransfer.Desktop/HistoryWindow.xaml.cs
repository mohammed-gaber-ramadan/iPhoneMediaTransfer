using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace MediaTransfer.Desktop;

public sealed record HistoryFileRow(string FileName, string Status, string Detail, string? DestinationPath,
    bool CanOpenCopy = false, bool CanRetry = false);

public sealed record HistoryJobRow(string Id, string Device, string Destination, DateTimeOffset StartedAt,
    string State, IReadOnlyList<HistoryFileRow> Files, bool CanRetryOnCurrentDevice = true)
{
    public string StartedLabel => StartedAt.LocalDateTime.ToString("g");
}

public partial class HistoryWindow : Window
{
    private readonly bool canRetry;
    private readonly Func<string, IReadOnlyList<HistoryFileRow>>? loadFiles;
    private IReadOnlyList<HistoryFileRow> loadedFiles = [];
    private bool updatingFilters;
    private int selectedJobVersion;

    public HistoryWindow(IReadOnlyList<HistoryJobRow> jobs, bool canRetry, string? selectedJobId = null,
        Func<string, IReadOnlyList<HistoryFileRow>>? loadFiles = null)
    {
        this.canRetry = canRetry;
        this.loadFiles = loadFiles;
        updatingFilters = true;
        InitializeComponent();
        updatingFilters = false;
        Closed += (_, _) => selectedJobVersion++;
        var recent = jobs.OrderByDescending(job => job.StartedAt).ToList();
        JobsList.ItemsSource = recent;
        NoJobsText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        JobsList.Visibility = recent.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var initialJob = recent.FirstOrDefault(job => job.Id == selectedJobId) ?? recent.FirstOrDefault();
        Loaded += SelectInitialJob;

        void SelectInitialJob(object sender, RoutedEventArgs e)
        {
            Loaded -= SelectInitialJob;
            JobsList.SelectedItem = initialJob;
        }
    }

    public string? RequestedRetryJobId { get; private set; }

    private async void JobChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingFilters) return;

        var selectionVersion = ++selectedJobVersion;
        var job = JobsList.SelectedItem as HistoryJobRow;
        JobDetails.DataContext = job;
        JobDetails.Visibility = job is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelectionText.Visibility = job is null ? Visibility.Visible : Visibility.Collapsed;
        OpenFolderButton.IsEnabled = job != null && Path.IsPathFullyQualified(job.Destination);
        RetryJobButton.IsEnabled = false;
        ActionNote.Text = "";
        ResetFileView([]);
        if (job is null) return;

        IReadOnlyList<HistoryFileRow> files;
        try
        {
            SummaryText.Text = "Loading transfer results…";
            files = loadFiles is null ? job.Files : await Task.Run(() => loadFiles(job.Id));
        }
        catch (Exception)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (selectionVersion == selectedJobVersion)
                    SummaryText.Text = "The saved results for this transfer could not be loaded.";
            });
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (selectionVersion != selectedJobVersion) return;
            ResetFileView(files);
            var hasUnfinished = files.Any(file => file.CanRetry);
            RetryJobButton.IsEnabled = canRetry && job.CanRetryOnCurrentDevice && hasUnfinished;
            if (hasUnfinished && !RetryJobButton.IsEnabled)
                ActionNote.Text = "Connect and scan the iPhone used for this transfer to retry its unfinished files.";
        });
    }

    private void ResetFileView(IReadOnlyList<HistoryFileRow> files)
    {
        loadedFiles = files;
        var groups = files.GroupBy(file => file.Status).OrderBy(group => group.Key switch
        {
            "Copied" => 0,
            "Already copied" => 1,
            "Skipped by settings" => 2,
            "Failed" => 3,
            _ => 4
        }).ToList();
        SummaryText.Text = groups.Count == 0 ? "There are no file results for this transfer."
            : string.Join("   ·   ", groups.Select(group => $"{group.Key}: {group.Count():N0}"));
        updatingFilters = true;
        try
        {
            FileSearch.Clear();
            ResultFilter.ItemsSource = new[] { "All results" }.Concat(groups.Select(group => group.Key)).ToList();
            ResultFilter.SelectedIndex = 0;
            FileSearch.IsEnabled = files.Count > 0;
            ResultFilter.IsEnabled = files.Count > 0;
        }
        finally { updatingFilters = false; }
        ApplyFileFilters();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => ApplyFileFilters();
    private void FilterChanged(object sender, SelectionChangedEventArgs e) => ApplyFileFilters();

    private void ApplyFileFilters()
    {
        if (updatingFilters) return;

        var search = FileSearch.Text.Trim();
        var status = ResultFilter.SelectedIndex > 0 ? (string?)ResultFilter.SelectedItem : null;
        var previous = FileGrid.SelectedItem as HistoryFileRow;
        var filtered = string.IsNullOrEmpty(search) && status is null ? loadedFiles
            : loadedFiles.Where(file => (status is null || file.Status == status)
                && file.FileName.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToList();
        FileGrid.ItemsSource = filtered;
        FileGrid.SelectedItem = previous != null && filtered.Contains(previous)
            ? previous : filtered.FirstOrDefault();
        UpdateFileActions();
    }

    private void FileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingFilters) UpdateFileActions();
    }

    private void UpdateFileActions()
    {
        var file = FileGrid.SelectedItem as HistoryFileRow;
        SelectedFileDetail.Text = file?.Detail ?? "";
        SelectedFilePath.Text = file?.DestinationPath ?? "";
        SelectedFilePath.Visibility = string.IsNullOrEmpty(file?.DestinationPath)
            ? Visibility.Collapsed : Visibility.Visible;
        OpenCopyButton.IsEnabled = file is { CanOpenCopy: true, DestinationPath: { } path }
            && Path.IsPathFullyQualified(path);
    }

    private void OpenCopy(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is HistoryFileRow { CanOpenCopy: true, DestinationPath: { } path })
            ShowInExplorer(path, selectFile: true);
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        if (JobsList.SelectedItem is HistoryJobRow job)
            ShowInExplorer(job.Destination, selectFile: false);
    }

    private void ShowInExplorer(string path, bool selectFile)
    {
        if (!Path.IsPathFullyQualified(path) || !(selectFile ? File.Exists(path) : Directory.Exists(path)))
        {
            ActionNote.Text = selectFile ? "This copy is no longer at that location." : "The destination folder is unavailable.";
            return;
        }

        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var startInfo = new ProcessStartInfo(explorer) { UseShellExecute = false };
            if (selectFile) startInfo.ArgumentList.Add("/select,");
            startInfo.ArgumentList.Add(path);
            Process.Start(startInfo);
            ActionNote.Text = "";
        }
        catch (Win32Exception)
        {
            ActionNote.Text = "Windows could not open this location.";
        }
    }

    private void RetryJob(object sender, RoutedEventArgs e)
    {
        if (!RetryJobButton.IsEnabled || JobsList.SelectedItem is not HistoryJobRow job) return;
        RequestedRetryJobId = job.Id;
        DialogResult = true;
    }
}
