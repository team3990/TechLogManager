namespace TechLogManager;

/// <summary>WPILib (.wpilog) and CTRE (.hoot) logs stored on the Systemcore.</summary>
public static class RobotLogs
{
    /// <summary>Where logs are written: internal storage, then the USB stick (if any).</summary>
    public static readonly string[] LogDirectories = ["/home/systemcore/logs", "/U/logs"];

    public static async Task<List<LogEntry>> ListAsync(RobotConnection conn, LogSource source, Action<string> log,
        CancellationToken ct = default)
    {
        var extension = source switch
        {
            LogSource.Wpilog => ".wpilog",
            LogSource.Hoot => ".hoot",
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a robot log source")
        };

        var entries = new List<LogEntry>();
        foreach (var directory in LogDirectories)
        {
            var files = (await conn.ListFilesAsync(directory, ct: ct))
                .Where(f => f.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                .ToList();
            log($"Found {Display.Number(files.Count)} {extension} file(s) in {directory}");

            foreach (var file in files)
            {
                if (source == LogSource.Wpilog && LogFileNames.IsTemporaryWpilog(file.Name))
                {
                    log($"Skipping {file.FullName} (not renamed yet: DS never connected or still recording)");
                    continue;
                }

                entries.Add(CreateEntry(source, file, directory));
            }
        }

        return entries;
    }

    private static LogEntry CreateEntry(LogSource source, RemoteFile file, string logDirectory)
    {
        DateTimeOffset? date = null;
        MatchInfo? match = null;

        switch (source)
        {
            case LogSource.Wpilog when LogFileNames.TryParseWpilog(file.Name, out var wpilogDate, out match):
                date = wpilogDate;
                break;
            case LogSource.Hoot when LogFileNames.TryParseHoot(file.Name, out var hootDate):
                date = hootDate.ToUniversalTime();
                break;
        }

        // Also look in the folder names: CTRE names the folder of a session after the match
        match ??= LogFileNames.FindMatch(file.FullName[logDirectory.Length..]);

        // Fall back to the modification time when the name has no date in it
        date ??= new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);

        return new LogEntry(source, file.Name, file.FullName, date, file.Length, match);
    }

    /// <summary>Downloads to "{dest}/wpilog/{name}" or "{dest}/hoot/{name}" and returns the local path.</summary>
    public static async Task<string> DownloadAsync(RobotConnection conn, LogEntry entry, string dest,
        IProgress<long>? bytesDownloaded = null, CancellationToken ct = default)
    {
        var directory = Directory.CreateDirectory(Path.Combine(dest, SubfolderName(entry.Source))).FullName;
        var localPath = Path.Combine(directory, entry.Name);
        // .wpilog files become 2 to 3 times smaller. CTRE does not document the content of .hoot files.
        await conn.DownloadAsync(entry.RemotePath, localPath, entry.Size ?? 0, entry.Source == LogSource.Wpilog,
            bytesDownloaded, ct);
        return localPath;
    }

    private static async Task DeleteAsync(RobotConnection conn, LogEntry entry, CancellationToken ct = default)
    {
        await conn.DeleteFileAsync(entry.RemotePath, ct);

        if (SessionDirectory(entry) is { } directory) await conn.DeleteDirectoryIfEmptyAsync(directory, ct);
    }

    /// <summary>Deletes several logs, at once if the robot allows it.</summary>
    /// <param name="deleted">Called for each log, with the error (or null if it was deleted).</param>
    public static async Task DeleteManyAsync(RobotConnection conn, IReadOnlyList<LogEntry> entries,
        Action<LogEntry, string?> deleted, CancellationToken ct = default)
    {
        if (entries.Count > 1 && await conn.CanDeleteManyAsync(ct))
        {
            var byPath = entries.ToDictionary(e => e.RemotePath);
            await conn.DeleteFilesAsync(entries.Select(e => (e.RemotePath, SessionDirectory(e))),
                (path, error) => deleted(byPath[path], error), ct);
            return;
        }

        foreach (var entry in entries)
            try
            {
                await DeleteAsync(conn, entry, ct);
                deleted(entry, null);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                deleted(entry, ex.Message);
            }
    }

    /// <summary>Hoot logs are in one folder per session, to delete once it is empty.</summary>
    internal static string? SessionDirectory(LogEntry entry)
    {
        var parent = ParentDirectory(entry.RemotePath);
        return entry.Source == LogSource.Hoot && !LogDirectories.Contains(parent) ? parent : null;
    }

    internal static string SubfolderName(LogSource source)
    {
        return source.ToString().ToLowerInvariant();
    }

    private static string? ParentDirectory(string remotePath)
    {
        var index = remotePath.TrimEnd('/').LastIndexOf('/');
        return index > 0 ? remotePath[..index] : null;
    }
}
