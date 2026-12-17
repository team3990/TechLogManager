using System.IO.Compression;

namespace TechLogManager;

/// <summary>Logs already downloaded on this computer, to share them in a zip file.</summary>
public static class DownloadedLogs
{
    /// <summary>Files that are already compressed: trying again takes time for nothing.</summary>
    private static readonly string[] CompressedExtensions = [".avi", ".gz"];

    /// <summary>
    /// Finds the logs in a folder of downloads, or in a folder that contains several of them, newest first. In the
    /// entries, <see cref="LogEntry.RemotePath"/> is the local file (or folder, for Limelight). A log downloaded several
    /// times is only there once.
    /// </summary>
    public static List<LogEntry> Find(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 8, IgnoreInaccessible = true };
        var entries = new DirectoryInfo(folder).EnumerateFiles("*", options)
            .Where(f => !IsHidden(Path.GetRelativePath(folder, f.FullName)))
            .Select(CreateEntry)
            .OfType<LogEntry>()
            .OrderBy(e => e.RemotePath, StringComparer.Ordinal)
            .DistinctBy(e => (e.Source, e.Name, e.Size));
        return LogManager.SortAndNameLogs(entries);
    }

    /// <summary>
    /// .git and others: <see cref="EnumerationOptions"/> already skips them on Linux and macOS, but for Windows a dot does
    /// not mean hidden.
    /// </summary>
    private static bool IsHidden(string relativePath)
    {
        return relativePath.Split(Path.DirectorySeparatorChar).Any(name => name.StartsWith('.'));
    }

    private static LogEntry? CreateEntry(FileInfo file)
    {
        switch (file.Extension.ToLowerInvariant())
        {
            case ".wpilog":
                var source = file.Name.StartsWith("FIRST_DS_", StringComparison.Ordinal)
                    ? LogSource.DriverStation
                    : LogSource.Wpilog;
                return LogFileNames.CreateEntry(source, file.Name, file.FullName, file.Name, file.LastWriteTimeUtc, file.Length);
            case ".hoot":
                return LogFileNames.CreateEntry(LogSource.Hoot, file.Name, file.FullName, file.Name, file.LastWriteTimeUtc, file.Length);
            // limelight/{limelight}/{recording}/video.avi
            case ".avi" when file is { Name: "video.avi", Directory: { Parent: { } limelight } recording } &&
                             limelight.Parent?.Name == RobotLogs.SubfolderName(LogSource.Limelight):
                return new LogEntry(LogSource.Limelight, $"{limelight.Name}_{recording.Name}", recording.FullName, null,
                    recording.EnumerateFiles().Sum(f => f.Length), LogFileNames.FindMatch(recording.Name), limelight.Name);
            default:
                return null;
        }
    }

    /// <summary>
    /// Writes logs of this computer in a zip file, organized like the downloads (wpilog/, hoot/...). The file is replaced
    /// if it exists, and is only there once it is complete.
    /// </summary>
    /// <param name="logs">Logs with their local path, as returned by <see cref="Find"/>.</param>
    /// <param name="finished">Reports how many logs are done.</param>
    public static Task ZipAsync(IReadOnlyList<LogEntry> logs, string zipPath, IProgress<int>? finished = null,
        CancellationToken ct = default)
    {
        return LocalFile.WriteAsync(zipPath, stream => Task.Run(() =>
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, true);
            for (var i = 0; i < logs.Count; i++)
            {
                foreach (var (path, name) in GetFiles(logs[i]))
                {
                    ct.ThrowIfCancellationRequested();
                    var isCompressed = CompressedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
                    zip.CreateEntryFromFile(path, name, isCompressed ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                }

                finished?.Report(i + 1);
            }
        }, ct));
    }

    /// <summary>The files of a log, with their names in the zip file.</summary>
    private static IEnumerable<(string Path, string Name)> GetFiles(LogEntry log)
    {
        var folder = RobotLogs.SubfolderName(log.Source);
        if (log.Source != LogSource.Limelight) return [(log.RemotePath, $"{folder}/{log.Name}")];

        // The name starts with the Limelight, and is unique
        var recording = log.Name[(log.Device!.Length + 1)..];
        return Directory.GetFiles(log.RemotePath)
            .Select(f => (f, $"{folder}/{log.Device}/{recording}/{Path.GetFileName(f)}"));
    }
}
