using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using Raphdf201.FileUtils;
using static TechLogManager.Utils;

namespace TechLogManager;

public partial class MainWindow : Window
{
    private const string InvalidFolderName = "Invalid name: no dots, slashes or special characters";

    private readonly List<LogEntryViewModel> _allLogEntries = [];
    private readonly ObservableCollection<LogEntryViewModel> _logEntries = [];
    private readonly SettingsManager _settings = SettingsManager.Load();
    private LogManager? _logManager;
    private bool _isBusy;

    /// <summary>The last name applied, even if it was refused. The text box can have a newer one.</summary>
    private string _folderName = "";

    /// <summary>The name is a date chosen by the app: each discovery replaces it.</summary>
    private bool _isFolderDated;

    /// <summary>The folder of the downloads, null if <see cref="_folderName"/> was refused.</summary>
    private string? _realDestFolder;

    public MainWindow()
    {
        InitializeComponent();

        UseCurrentDate();
        RobotHostTextBox.Text = _settings.RobotHost;

        LogListBox.ItemsSource = _logEntries;
        UpdateLogCountDisplay();
        SetProgress("Progress", 0, 0);

        Closing += (_, _) => DisposeLogManager();
        Opened += async (_, _) => await ProposeUpdate();
    }

    private async Task ProposeUpdate()
    {
        var version = await App.Updater.CheckAsync();
        if (version != null) UpdatePopup.Show(version, App.Updater.DownloadAsync);
    }

    private void DisposeLogManager()
    {
        _logManager?.Dispose();
        _logManager = null;
    }

    /// <summary>Names the folder of the downloads after the current time.</summary>
    private void UseCurrentDate()
    {
        SetFolderName(SettingsManager.NewFolderName());
        _isFolderDated = true;
    }

    private bool IsFolderNamePending => FolderNameInput != _folderName;

    private string FolderNameInput => DestinationFolderTextBox.Text?.Trim() ?? "";

    /// <summary>
    /// Uses the name in the text box. It is called when the user is done typing, never during: an empty name becomes the
    /// current date. Nothing can be downloaded while the name is refused, instead of using another folder silently.
    /// </summary>
    private void ApplyFolderName()
    {
        if (!IsFolderNamePending) return;
        if (FolderNameInput == "") UseCurrentDate();
        else SetFolderName(FolderNameInput);
    }

    private void SetFolderName(string name)
    {
        _folderName = name;
        _isFolderDated = false;
        _realDestFolder = SettingsManager.IsValidFolderName(name)
            ? Path.Combine(_settings.RepositoryLocation, name)
            : null;
        DestinationFolderTextBox.Text = name;
        ShowFolderName();
    }

    /// <summary>Shows if the name in the text box is the one that the downloads will use.</summary>
    private void ShowFolderName()
    {
        var pending = IsFolderNamePending;
        var (icon, color, tip) = pending ? ("…", Brushes.Orange, "Not applied yet: press Enter or click Apply")
            : _realDestFolder == null ? ("✗", Brushes.Red, InvalidFolderName)
            : ("✓", Brushes.LimeGreen, "Applied: the downloads go to this folder");

        FolderNameStatusIcon.Text = icon;
        FolderNameStatusIcon.Foreground = color;
        ToolTip.SetTip(FolderNameStatus, tip);

        DestinationFolderText.Text = _realDestFolder?.WrapPath() ?? InvalidFolderName;
        DestinationFolderText.Opacity = pending ? 0.5 : 1;

        FolderNameButton.Content = pending ? "Apply" : "Update";
        ToolTip.SetTip(FolderNameButton, pending ? "Use this folder name" : "Use the current date and time");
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

        // The logs repo location may have changed
        var isDated = _isFolderDated;
        SetFolderName(_folderName);
        _isFolderDated = isDated;
    }

    private void DestinationFolderTextBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        ShowFolderName();
    }

    private void DestinationFolderTextBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        ApplyFolderName();
    }

    private void DestinationFolderTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyFolderName();
    }

    private void FolderNameButton_Click(object? sender, RoutedEventArgs e)
    {
        if (IsFolderNamePending) ApplyFolderName();
        else UseCurrentDate();
    }

    private void UpdateLogCountDisplay()
    {
        LogCountTextBlock.Text = $"Visible logs: {Display.Number(_logEntries.Count)} / {Display.Number(_allLogEntries.Count)}";
    }

    private void SetProgress(string label, int completed, int total, int failed = 0)
    {
        SharedProgressBar.Minimum = 0;
        SharedProgressBar.Maximum = Math.Max(1, total);
        SharedProgressBar.Value = Math.Min(completed, SharedProgressBar.Maximum);

        var percent = total == 0 ? 100 : (int)Math.Round(completed * 100.0 / total);
        SharedProgressTextBlock.Text = $"{label}: {Display.Number(completed)}/{Display.Number(total)} ({percent}%)" +
                                       (failed > 0 ? $", {Display.Number(failed)} failed" : "");
    }

    /// <summary>Shows the discovered logs that match the filter. Selected logs stay selected.</summary>
    private void ApplyFilter()
    {
        var sources = CheckedSources(WpilogFilterCheckbox, HootFilterCheckbox, LimelightFilterCheckbox,
            DriverStationFilterCheckbox);

        _logEntries.Clear();
        foreach (var log in _allLogEntries.Where(log => sources.Contains(log.Entry.Source))) _logEntries.Add(log);

        UpdateLogCountDisplay();
    }

    private static List<LogSource> CheckedSources(CheckBox wpilog, CheckBox hoot, CheckBox limelight,
        CheckBox driverStation)
    {
        var sources = new List<LogSource>();
        if (wpilog.IsChecked ?? false) sources.Add(LogSource.Wpilog);
        if (hoot.IsChecked ?? false) sources.Add(LogSource.Hoot);
        if (limelight.IsChecked ?? false) sources.Add(LogSource.Limelight);
        if (driverStation.IsChecked ?? false) sources.Add(LogSource.DriverStation);
        return sources;
    }

    private async void StartButton_Click(object? sender, RoutedEventArgs e)
    {
        var sources = CheckedSources(WpilogCheckbox, HootCheckbox, LimelightCheckbox, DriverStationCheckbox);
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

            ApplyFolderName();
            if (_isFolderDated) UseCurrentDate();

            Log($"Starting log discovery on {_logManager.Host}...");

            ListResult result;
            try
            {
                result = await _logManager.ConnectAndListAsync(sources);
            }
            catch (Exception exception)
            {
                Log(exception.Message);
                DisposeLogManager();
                await this.ShowMessageDialog("Error", exception.Message);
                return;
            }

            _allLogEntries.AddRange(result.Entries.Select(entry => new LogEntryViewModel(entry)));
            ApplyFilter();

            Log("");
            Log($"Found {Display.Number(_allLogEntries.Count)} log(s)!");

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

    private void FilterFlyout_Closed(object? sender, EventArgs e)
    {
        ApplyFilter();
    }

    private async Task DownloadLogs(List<LogEntryViewModel> logs)
    {
        if (await GetDownloadFolder() is not { } dest) return;
        var failures = await RunOnLogs("Download", logs.Select(log => log.Entry).ToList(), (manager, entries, finished) =>
            manager.DownloadManyAsync(entries, dest, finished: (entry, result) => finished(entry, result.Error)));
        await ShowFailures("Download", failures, logs.Count);
    }

    /// <summary>The folder of the downloads, or null (after telling why) if it is not set or not valid.</summary>
    private async Task<string?> GetDownloadFolder()
    {
        ApplyFolderName();
        var hasRepository = !string.IsNullOrWhiteSpace(_settings.RepositoryLocation);
        if (hasRepository && _realDestFolder != null) return _realDestFolder;
        await this.ShowMessageDialog("Error", hasRepository
            ? "Please enter a valid folder name"
            : "Please set the logs repo location in the settings first!");
        return null;
    }

    private async void ZipButton_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await ZipLogs();
        }
        catch (Exception ex)
        {
            Log($"Zip failed: {ex}");
            await this.ShowMessageDialog("Error", $"Could not create the zip file: {ex.Message}");
        }
    }

    /// <summary>
    /// Puts logs in a zip file: logs of the robot, which are downloaded first like with the other buttons, or logs already
    /// downloaded.
    /// </summary>
    private async Task ZipLogs()
    {
        var window = new ZipWindow();
        window.Load(_allLogEntries.Select(log => log.Entry).ToList(), _settings.RepositoryLocation, _realDestFolder);
        if (await window.ShowDialog<ZipRequest?>(this) is not { } request) return;

        // Everything is asked before the download, which can be long
        var dest = "";
        if (request.IsFromRobot)
        {
            if (await GetDownloadFolder() is not { } folder) return;
            dest = folder;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the zip file",
            SuggestedFileName = request.SuggestedName,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("Zip file") { Patterns = ["*.zip"] }]
        });
        if (file == null) return;
        if (file.TryGetLocalPath() is not { } zipPath)
        {
            await this.ShowMessageDialog("Error", "The zip file must be in a folder of this computer.");
            return;
        }

        var logs = request.Logs;
        List<string> failures = [];
        if (request.IsFromRobot)
        {
            List<LogEntry> downloaded = [];
            failures = await RunOnLogs("Download", logs, (manager, entries, finished) =>
                manager.DownloadManyAsync(entries, dest, finished: (entry, result) =>
                {
                    if (result.Path != null) downloaded.Add(entry with { RemotePath = result.Path });
                    finished(entry, result.Error);
                }));
            logs = downloaded;
        }

        if (logs.Count > 0)
        {
            SetBusy(true);
            try
            {
                Log($"Writing {zipPath}...");
                SetProgress("Zip progress", 0, logs.Count);
                await DownloadedLogs.ZipAsync(logs, zipPath,
                    new Progress<int>(done => SetProgress("Zip progress", done, logs.Count)));
            }
            finally
            {
                SetBusy(false);
            }

            Log($"Zipped {Display.Number(logs.Count)} log(s)");
            if (failures.Count == 0)
                await this.ShowMessageDialog("Zip file ready",
                    $"{Display.Number(logs.Count)} log(s), {Display.Size(new FileInfo(zipPath).Length)}:\n{zipPath.WrapPath()}");
        }

        await ShowFailures("Download", failures, request.Logs.Count, logs.Count > 0
            ? "The zip file only has the other logs."
            : "There is no zip file.");
    }

    private async Task DeleteLogs(List<LogEntryViewModel> logs)
    {
        if (logs.Count == 0) return;
        var what = logs.Count == 1 ? logs[0].Name : $"{Display.Number(logs.Count)} logs";
        var where = logs.All(l => l.Entry.Source.IsLocal()) ? "this computer"
            : logs.Any(l => l.Entry.Source.IsLocal()) ? "the robot and this computer"
            : "the robot";
        if (!await this.ShowConfirmDialog("Delete logs", $"Delete {what} from {where}? This cannot be undone.",
                "Delete"))
            return;

        var failures = await RunOnLogs("Delete", logs.Select(log => log.Entry).ToList(), (manager, entries, finished) =>
            manager.DeleteManyAsync(entries, (entry, result) =>
            {
                if (result.Error == null)
                {
                    var log = logs.First(l => l.Entry == entry);
                    _logEntries.Remove(log);
                    _allLogEntries.Remove(log);
                    UpdateLogCountDisplay();
                }

                finished(entry, result.Error);
            }));
        await ShowFailures("Delete", failures, logs.Count);
    }

    /// <summary>Runs an action on logs and returns why some of them failed, for <see cref="ShowFailures"/>.</summary>
    /// <param name="action">Receives a callback to call after each log, with the error (or null).</param>
    private async Task<List<string>> RunOnLogs(string label, List<LogEntry> logs,
        Func<LogManager, List<LogEntry>, Action<LogEntry, string?>, Task> action)
    {
        if (logs.Count == 0 || _isBusy) return [];
        if (_logManager is not { } manager) return ["Not connected to the robot, please discover the logs again."];

        var failures = new List<string>();
        SetBusy(true);
        SetProgress($"{label} progress", 0, logs.Count);

        var completed = 0;

        try
        {
            await action(manager, logs, (entry, error) =>
            {
                completed++;
                if (error != null) failures.Add($"{entry.Name}: {error}");
                SetProgress($"{label} progress", completed, logs.Count, failures.Count);
            });
        }
        catch (Exception ex)
        {
            Log($"{label} failed: {ex}");
            failures.Add(ex.Message);
        }

        SetBusy(false);
        Log($"{label} finished: {Display.Number(logs.Count - failures.Count)}/{Display.Number(logs.Count)} succeeded");
        return failures;
    }

    /// <summary>Shows the logs that failed, if any, in a single dialog.</summary>
    private async Task ShowFailures(string label, List<string> failures, int total, string? note = null)
    {
        if (failures.Count == 0) return;
        var message = $"{label} failed for {Display.Number(failures.Count)} of {Display.Number(total)} log(s):\n{string.Join("\n", failures)}";
        await this.ShowMessageDialog("Error", note == null ? message : $"{message}\n\n{note}");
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
        SelectionPanel.IsEnabled = !busy;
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
        Entry.Date is { } date ? Display.Date(date) : null,
        Entry.Size is { } size ? Display.Size(size) : null,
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
