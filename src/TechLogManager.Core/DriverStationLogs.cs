namespace TechLogManager;

/// <summary>
/// Logs of the 2027 Driver Station (FIRST_DS_*.wpilog). It writes them on the computer it runs on, so they are only found
/// if it is also this one, and the robot is not needed.
/// </summary>
public static class DriverStationLogs
{
    /// <summary>
    /// The Driver Station writes to its current log many times per second, until a few seconds after the robot is
    /// disconnected.
    /// </summary>
    private static readonly TimeSpan RecordingDelay = TimeSpan.FromSeconds(30);

    /// <summary>Where the Driver Station may write its logs on this OS. The folders may not exist.</summary>
    public static IReadOnlyList<string> Directories { get; } = FindDirectories();

    private static List<string> FindDirectories()
    {
        // Linux: ~/.local/share, macOS: ~/Library/Application Support (not checked on a real Mac).
        // ~/.firstds is in the documentation of the Driver Station, but the Linux version does not use it.
        (Environment.SpecialFolder Folder, string Name)[] candidates = OperatingSystem.IsWindows()
            ? [(Environment.SpecialFolder.CommonDocuments, "FIRSTDriverStation")]
            :
            [
                (Environment.SpecialFolder.LocalApplicationData, "FIRSTDriverStation"),
                (Environment.SpecialFolder.UserProfile, ".firstds")
            ];

        return candidates
            .Select(c => (Root: Environment.GetFolderPath(c.Folder), c.Name))
            .Where(c => c.Root != "") // the folder does not exist
            .Select(c => Path.Combine(c.Root, c.Name, "Logs"))
            .ToList();
    }

    internal static List<LogEntry> List(IEnumerable<string> directories, Action<string> log)
    {
        var entries = new List<LogEntry>();
        foreach (var directory in directories.Select(d => new DirectoryInfo(d)).Where(d => d.Exists))
        {
            var files = directory.GetFiles("FIRST_DS_*.wpilog");
            log($"Found {Display.Number(files.Length)} Driver Station log(s) in {directory.FullName}");
            entries.AddRange(files.Select(CreateEntry));
        }

        if (entries.Count == 0) log("No Driver Station logs on this computer (they are on the one that runs the Driver Station)");
        return entries;
    }

    private static LogEntry CreateEntry(FileInfo file)
    {
        if (!LogFileNames.TryParseDriverStation(file.Name, out var date, out var match))
            date = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
        return new LogEntry(LogSource.DriverStation, file.Name, file.FullName, date, file.Length, match);
    }

    /// <summary>
    /// Copies to "{dest}/driverstation/{name}" and returns the local path. The log that the Driver Station is writing is
    /// copied as it is now.
    /// </summary>
    internal static async Task<string> DownloadAsync(LogEntry entry, string dest, IProgress<long>? bytesDownloaded = null,
        CancellationToken ct = default)
    {
        await using var input = new FileStream(entry.RemotePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1 << 16, true);
        var directory = Directory.CreateDirectory(Path.Combine(dest, RobotLogs.SubfolderName(entry.Source))).FullName;
        var localPath = Path.Combine(directory, entry.Name);
        await LocalFile.WriteAsync(localPath, output => input.CopyToAsync(output, ct));
        bytesDownloaded?.Report(new FileInfo(localPath).Length);
        return localPath;
    }

    /// <exception cref="IOException">The Driver Station is writing this log.</exception>
    internal static void Delete(LogEntry entry)
    {
        if (IsRecording(entry.RemotePath))
            throw new IOException("the Driver Station is still writing it. Disconnect the robot or close the Driver " +
                                  $"Station, then try again after {RecordingDelay.TotalSeconds} s");
        File.Delete(entry.RemotePath);
    }

    private static bool IsRecording(string path)
    {
        if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < RecordingDelay) return true;
        if (!OperatingSystem.IsWindows()) return false;

        // Windows may only update the modification time when the file is closed, but it knows that the file is open
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }
}
