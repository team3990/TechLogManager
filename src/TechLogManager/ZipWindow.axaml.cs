using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace TechLogManager;

/// <param name="IsFromRobot">The logs are the discovered ones, to download. Otherwise they are on this computer.</param>
/// <param name="SuggestedName">Name for the zip file.</param>
public sealed record ZipRequest(List<LogEntry> Logs, bool IsFromRobot, string SuggestedName);

/// <summary>Asks which logs to put in a zip file. Returns a <see cref="ZipRequest"/>, or null if cancelled.</summary>
public partial class ZipWindow : Window
{
    private const string AllEvents = "All events";

    /// <summary>In the order of the list.</summary>
    private static readonly (bool MatchesOnly, MatchType? Type, string Suffix)[] MatchChoices =
    [
        (false, null, ""),
        (true, null, "-matches"),
        (true, MatchType.Practice, "-practice"),
        (true, MatchType.Qualification, "-quals"),
        (true, MatchType.Elimination, "-elims")
    ];

    private List<LogEntry> _discovered = [];
    private string? _folder;
    private List<LogEntry> _folderLogs = [];
    private bool _isLoading = true;
    private string _suggestedFolderName = "logs";

    public ZipWindow()
    {
        InitializeComponent();
    }

    private bool IsFromRobot => RobotRadioButton.IsChecked ?? false;

    /// <param name="discovered">The logs of the last discovery.</param>
    /// <param name="repository">The logs repo location, may be empty.</param>
    /// <param name="downloadFolder">Where the app downloads now.</param>
    public void Load(List<LogEntry> discovered, string repository, string? downloadFolder)
    {
        _discovered = discovered;
        _suggestedFolderName = Path.GetFileName(downloadFolder) ?? "logs";
        _folder = FindFolder(repository, downloadFolder);
        RobotRadioButton.IsEnabled = discovered.Count > 0;
        (discovered.Count > 0 ? RobotRadioButton : FolderRadioButton).IsChecked = true;

        Opened += async (_, _) => await LoadFolder();
    }

    /// <summary>The folder of the last downloads.</summary>
    private static string? FindFolder(string repository, string? downloadFolder)
    {
        if (string.IsNullOrWhiteSpace(repository) || !Directory.Exists(repository)) return null;
        if (Directory.Exists(downloadFolder)) return downloadFolder;
        try
        {
            return new DirectoryInfo(repository).GetDirectories()
                .Where(d => !d.Name.StartsWith('.'))
                .MaxBy(d => d.LastWriteTimeUtc)?.FullName ?? repository;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return repository;
        }
    }

    private async Task LoadFolder()
    {
        FolderTextBox.Text = _folder;
        _folderLogs = [];
        string? error = null;
        if (_folder is { } folder)
        {
            _isLoading = true;
            UpdateSummary();
            List<LogEntry> logs = [];
            try
            {
                logs = await Task.Run(() => DownloadedLogs.Find(folder));
            }
            catch (Exception ex)
            {
                error = $"Could not read the folder: {ex.Message}";
            }

            if (_folder != folder) return; // another one was selected in the meantime
            _folderLogs = logs;
        }

        _isLoading = false;
        UpdateEvents();
        if (error != null && !IsFromRobot) SummaryTextBlock.Text = error;
    }

    private async void BrowseButton_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select a folder of downloaded logs",
            SuggestedStartLocation = _folder == null ? null : await StorageProvider.TryGetFolderFromPathAsync(_folder)
        });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } folder) return;
        _folder = folder;
        FolderRadioButton.IsChecked = true;
        await LoadFolder();
    }

    private void Origin_Changed(object? sender, RoutedEventArgs e)
    {
        // Called for both buttons: the first time, the other one is not unchecked yet
        if (EventComboBox != null) UpdateEvents();
    }

    private void Filter_Changed(object? sender, RoutedEventArgs e)
    {
        UpdateSummary();
    }

    /// <summary>Proposes the events of the logs, and keeps the selected one if it is still there.</summary>
    private void UpdateEvents()
    {
        var selected = EventComboBox.SelectedItem as string;
        string[] events =
        [
            AllEvents,
            ..(IsFromRobot ? _discovered : _folderLogs).Select(l => l.Match?.Event).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)
        ];
        EventComboBox.ItemsSource = events;
        EventComboBox.SelectedItem = events.Contains(selected) ? selected : AllEvents;
        UpdateSummary();
    }

    private string? SelectedEvent => EventComboBox.SelectedItem is string name and not AllEvents ? name : null;

    private List<LogEntry> SelectLogs()
    {
        var sources = new List<LogSource>();
        if (WpilogCheckbox.IsChecked ?? false) sources.Add(LogSource.Wpilog);
        if (HootCheckbox.IsChecked ?? false) sources.Add(LogSource.Hoot);
        if (LimelightCheckbox.IsChecked ?? false) sources.Add(LogSource.Limelight);
        if (DriverStationCheckbox.IsChecked ?? false) sources.Add(LogSource.DriverStation);

        var (matchesOnly, type, _) = MatchChoices[Math.Max(0, MatchesComboBox.SelectedIndex)];
        var filter = LogFilter.Create(matchesOnly, SelectedEvent, type: type);
        return LogSelection.Select((IsFromRobot ? _discovered : _folderLogs).Where(l => sources.Contains(l.Source)),
            filter: filter);
    }

    private void UpdateSummary()
    {
        // Also called while the window is being created
        if (SummaryTextBlock == null || OkButton == null || EventComboBox == null) return;

        if (_isLoading && !IsFromRobot)
        {
            SummaryTextBlock.Text = "Looking for logs...";
            OkButton.IsEnabled = false;
            return;
        }

        var logs = SelectLogs();
        OkButton.IsEnabled = logs.Count > 0;
        SummaryTextBlock.Text = $"{Display.Number(logs.Count)} log(s), {Display.Size(logs.Sum(l => l.Size ?? 0))} before compression";
    }

    private void OkButton_Click(object? sender, RoutedEventArgs e)
    {
        var folderName = IsFromRobot ? _suggestedFolderName : new DirectoryInfo(_folder!).Name;
        var eventSuffix = SelectedEvent is { } name ? $"-{name}" : "";
        var suffix = MatchChoices[Math.Max(0, MatchesComboBox.SelectedIndex)].Suffix;
        Close(new ZipRequest(SelectLogs(), IsFromRobot, $"{folderName}{eventSuffix}{suffix}.zip"));
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }
}
