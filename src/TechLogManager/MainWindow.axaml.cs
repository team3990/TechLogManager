using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using Raphdf201.FileUtils;
using static TechLogManager.Utils;

namespace TechLogManager;

public partial class MainWindow : Window
{
    private readonly List<LogEntry> _allLogEntries = [];
    private readonly ObservableCollection<LogEntryViewModel> _logEntries = [];
    private readonly SettingsManager _settings = SettingsManager.Load();
    private LogManager? _logManager;
    private bool _isBusy;
    private string? _realDestFolder;

    public MainWindow()
    {
        InitializeComponent();

        SetFolderPathDate();
        RobotHostTextBox.Text = _settings.RobotHost;

        LogListBox.ItemsSource = _logEntries;
        UpdateLogCountDisplay();
        SetProgress("Progress", 0, 0);

        Closing += (_, _) => DisposeLogManager();
    }

    private void DisposeLogManager()
    {
        _logManager?.Dispose();
        _logManager = null;
    }

    private void SetFolderPathDate()
    {
        var date = DateTime.Now.ToString("yyyy-MM-dd-HH'h'mm");
        _realDestFolder = Path.Combine(_settings.RepositoryLocation, date);
        DestinationFolderText.Text = _realDestFolder.WrapPath();
        DestinationFolderTextBox.Text = date;
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        // The current connection stays open: the discovered logs can still be downloaded, a new address is only used by
        // the next discovery
        var settingsWindow = new SettingsWindow();
        settingsWindow.LoadSettings(_settings);
        var saved = await settingsWindow.ShowDialog<bool>(this);
        if (!saved) return;
        RobotHostTextBox.Text = _settings.RobotHost;
        UpdateDestinationFolder();
    }

    private void DestinationFolderTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateDestinationFolder();
    }

    private void UpdateDestinationFolder()
    {
        var folderEnd = DestinationFolderTextBox.Text?.Trim();

        if (folderEnd == null
            || folderEnd.IsWhiteSpace()
            || Path.HasExtension(folderEnd)
            || Path.GetInvalidPathChars().Any(ch => folderEnd.Contains(ch))
            || Path.GetInvalidFileNameChars().Any(ch => folderEnd.Contains(ch)))
        {
            SetFolderPathDate();
            return;
        }

        try
        {
            _realDestFolder = Path.Combine(_settings.RepositoryLocation, folderEnd);
            DestinationFolderText.Text = _realDestFolder.WrapPath();
        }
        catch
        {
            SetFolderPathDate();
        }
    }

    private void UpdateLogCountDisplay()
    {
        LogCountTextBlock.Text = $"Visible logs: {_logEntries.Count} / {_allLogEntries.Count}";
    }

    private void SetProgress(string label, int completed, int total, int failed = 0)
    {
        SharedProgressBar.Minimum = 0;
        SharedProgressBar.Maximum = Math.Max(1, total);
        SharedProgressBar.Value = Math.Min(completed, SharedProgressBar.Maximum);

        var percent = total == 0 ? 100 : (int)Math.Round(completed * 100.0 / total);
        SharedProgressTextBlock.Text = $"{label}: {completed}/{total} ({percent}%)" + (failed > 0 ? $", {failed} failed" : "");
    }

    private void RebuildVisibleLogEntries(IEnumerable<LogEntry> entries)
    {
        _logEntries.Clear();

        foreach (var entry in entries) _logEntries.Add(new LogEntryViewModel(entry));

        UpdateLogCountDisplay();
    }

    private static List<LogSource> CheckedSources(CheckBox wpilog, CheckBox hoot, CheckBox limelight)
    {
        var sources = new List<LogSource>();
        if (wpilog.IsChecked ?? false) sources.Add(LogSource.Wpilog);
        if (hoot.IsChecked ?? false) sources.Add(LogSource.Hoot);
        if (limelight.IsChecked ?? false) sources.Add(LogSource.Limelight);
        return sources;
    }

    private async void StartButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_realDestFolder == null)
        {
            await this.ShowMessageDialog("Error", "Please enter a valid folder name");
            return;
        }

        var sources = CheckedSources(WpilogCheckbox, HootCheckbox, LimelightCheckbox);
        if (sources.Count == 0)
        {
            await this.ShowMessageDialog("Error", "Please select at least one log type!");
            return;
        }

        SetBusy(true);

        try
        {
            _allLogEntries.Clear();
            _logEntries.Clear();
            UpdateLogCountDisplay();

            DisposeLogManager();
            _logManager = new LogManager(RobotHostTextBox.Text ?? "", Log);

            Log($"Starting log discovery on {_logManager.Host}...");

            try
            {
                await _logManager.ConnectAsync();
            }
            catch (Exception exception)
            {
                Log(exception.Message);
                DisposeLogManager();
                await this.ShowMessageDialog("Error", exception.Message);
                return;
            }

            var result = await _logManager.ListAsync(sources);
            _allLogEntries.AddRange(result.Entries);

            RebuildVisibleLogEntries(_allLogEntries);

            Log("");
            Log($"Found {_allLogEntries.Count} log(s)!");

            if (result.Errors.Count > 0)
                await this.ShowMessageDialog("Warning", string.Join("\n", result.Errors));
        }
        catch (Exception ex)
        {
            Log($"ERROR: {ex.Message}");
            await this.ShowMessageDialog("Error", $"Operation failed: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void FilterFlyout_Closed(object? sender, EventArgs e)
    {
        try
        {
            FilterButton.IsEnabled = false;
            Log("Filtering logs...");

            var sources = CheckedSources(WpilogFilterCheckbox, HootFilterCheckbox, LimelightFilterCheckbox);
            var filteredEntries = _allLogEntries.Where(entry => sources.Contains(entry.Source)).ToList();

            RebuildVisibleLogEntries(filteredEntries);

            Log($"Filtered to show {filteredEntries.Count} log(s)!");
        }
        catch (Exception ex)
        {
            Log($"Filter failed: {ex.Message}");
            await this.ShowMessageDialog("Error", $"Filter failed: {ex.Message}");
        }
        finally
        {
            FilterButton.IsEnabled = true;
        }
    }

    private async Task DownloadLogs(List<LogEntryViewModel> logs)
    {
        if (string.IsNullOrWhiteSpace(_settings.RepositoryLocation))
        {
            await this.ShowMessageDialog("Error", "Please set the logs repo location in the settings first!");
            return;
        }

        if (_realDestFolder is not { } dest) return;
        await RunOnLogs("Download", logs, (manager, log) => manager.DownloadAsync(log.Entry, dest));
    }

    private async Task DeleteLogs(List<LogEntryViewModel> logs)
    {
        if (logs.Count == 0) return;
        var what = logs.Count == 1 ? logs[0].Name : $"{logs.Count} logs";
        if (!await this.ShowConfirmDialog("Delete logs", $"Delete {what} from the robot? This cannot be undone.",
                "Delete"))
            return;

        await RunOnLogs("Delete", logs, async (manager, log) =>
        {
            await manager.DeleteAsync(log.Entry);
            _logEntries.Remove(log);
            _allLogEntries.Remove(log.Entry);
            UpdateLogCountDisplay();
        });
    }

    /// <summary>Runs an action on each log. The ones that fail are skipped and reported in a single dialog at the end.</summary>
    private async Task RunOnLogs(string label, List<LogEntryViewModel> logs,
        Func<LogManager, LogEntryViewModel, Task> action)
    {
        if (logs.Count == 0 || _isBusy) return;
        if (_logManager is not { } manager)
        {
            await this.ShowMessageDialog("Error", "Not connected to the robot, please discover the logs again.");
            return;
        }

        var failures = new List<string>();
        SetBusy(true);
        SetProgress($"{label} progress", 0, logs.Count);

        for (var i = 0; i < logs.Count; i++)
        {
            try
            {
                await action(manager, logs[i]);
            }
            catch (Exception ex)
            {
                Log($"{label} of {logs[i].Name} failed: {ex.Message}");
                failures.Add($"{logs[i].Name}: {ex.Message}");
            }

            SetProgress($"{label} progress", i + 1, logs.Count, failures.Count);
        }

        SetBusy(false);
        Log($"{label} finished: {logs.Count - failures.Count}/{logs.Count} succeeded");

        if (failures.Count > 0)
            await this.ShowMessageDialog("Error",
                $"{label} failed for {failures.Count} of {logs.Count} log(s):\n{string.Join("\n", failures)}");
    }

    /// <summary>
    /// Only one discovery / download / delete runs at a time: starting a discovery closes the connection that the
    /// others use.
    /// </summary>
    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        StartButton.IsEnabled = !busy;
        BulkActionsPanel.IsEnabled = !busy;
        foreach (var log in _logEntries) log.IsBusy = busy;
    }

    private async void DownloadAllButton_Click(object? sender, RoutedEventArgs e)
    {
        await DownloadLogs(_logEntries.ToList());
    }

    private async void DeleteAllButton_Click(object? sender, RoutedEventArgs e)
    {
        await DeleteLogs(_logEntries.ToList());
    }

    private async void DownloadSelectedButton_Click(object? sender, RoutedEventArgs e)
    {
        await DownloadLogs(_logEntries.Where(x => x.IsSelected).ToList());
    }

    private async void DeleteSelectedButton_Click(object? sender, RoutedEventArgs e)
    {
        await DeleteLogs(_logEntries.Where(x => x.IsSelected).ToList());
    }

    private void SelectAllButton_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var entry in _logEntries) entry.IsSelected = true;
    }

    private void DeselectAllButton_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var entry in _logEntries) entry.IsSelected = false;
    }

    private async void DownloadButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LogEntryViewModel viewModel }) await DownloadLogs([viewModel]);
    }

    private async void DeleteButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LogEntryViewModel viewModel }) await DeleteLogs([viewModel]);
    }
}

public class LogEntryViewModel(LogEntry entry) : ObservableObject
{
    public readonly LogEntry Entry = entry;

    public string Name => Entry.Name;

    /// <summary>"Source · local date · size · match", only with the parts that are known.</summary>
    public string Details => string.Join(" · ", new[]
    {
        Entry.Source.ToString(),
        Entry.Date?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
        Entry.Size is { } size ? $"{size / 1024.0 / 1024.0:0.0} MB" : null,
        Entry.Match is { } match ? $"{match.Event} {match.Type} {match.Number}" : null
    }.Where(part => part != null));

    public bool IsSelected
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>True while any operation is running (not only on this log).</summary>
    public bool IsBusy
    {
        get;
        set => SetProperty(ref field, value);
    }
}
