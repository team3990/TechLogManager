namespace TechLogManager;

/// <summary>Lists, downloads and deletes every kind of log. This is the entry point used by the GUI, the CLI and the MCP server.</summary>
public sealed class LogManager(string host, Action<string>? log = null) : IDisposable
{
    private readonly Limelight _limelight = new();
    private readonly Action<string> _log = log ?? (_ => { });
    private readonly RobotConnection _robot = new(host);

    public string Host => _robot.Host;

    public void Dispose()
    {
        _robot.Dispose();
        _limelight.Dispose();
    }

    /// <summary>Connects to the robot. Required before anything else (the Limelight list is also read from the robot).</summary>
    public Task ConnectAsync(CancellationToken ct = default)
    {
        return _robot.ConnectAsync(ct);
    }

    /// <summary>
    /// Lists the logs of the given sources, newest first. A source (or a single Limelight) that fails is
    /// reported in <see cref="ListResult.Errors"/> and does not prevent the others from being listed.
    /// </summary>
    public async Task<ListResult> ListAsync(IEnumerable<LogSource> sources, CancellationToken ct = default)
    {
        var entries = new List<LogEntry>();
        var errors = new List<string>();

        foreach (var source in sources.Distinct())
            try
            {
                _log($"Listing {source} logs...");
                if (source == LogSource.Limelight)
                {
                    var result = await _limelight.ListAsync(_robot, _log, ct);
                    entries.AddRange(result.Entries);
                    errors.AddRange(result.Errors);
                }
                else
                {
                    entries.AddRange(await RobotLogs.ListAsync(_robot, source, _log, ct));
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var error = $"Error listing {source} logs: {ex.Message}";
                _log(error);
                errors.Add(error);
            }

        // Stable sort: entries without a date keep their relative order, after the dated ones
        var sorted = MakeNamesUnique(entries)
            .OrderBy(e => e.Date == null)
            .ThenByDescending(e => e.Date)
            .ToList();
        return new ListResult(sorted, errors);
    }

    /// <summary>
    /// Adds "_2", "_3"... to the names already used by a previous entry (e.g. the same log name in the internal storage
    /// and on the USB stick). Names select logs in the CLI and are the local file names, so duplicates would make
    /// downloads overwrite each other.
    /// </summary>
    internal static List<LogEntry> MakeNamesUnique(IEnumerable<LogEntry> entries)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<LogEntry>();
        foreach (var entry in entries)
        {
            var name = entry.Name;
            for (var i = 2; !used.Add(name); i++)
                name = $"{Path.GetFileNameWithoutExtension(entry.Name)}_{i}{Path.GetExtension(entry.Name)}";
            unique.Add(entry with { Name = name });
        }

        return unique;
    }

    /// <summary>Downloads a log under <paramref name="dest"/> and returns the local file (or folder, for Limelight).</summary>
    public async Task<string> DownloadAsync(LogEntry entry, string dest, IProgress<long>? bytesDownloaded = null,
        CancellationToken ct = default)
    {
        _log($"Downloading {entry.Name}...");
        var path = entry.Source == LogSource.Limelight
            ? await _limelight.DownloadAsync(entry, dest, bytesDownloaded, ct)
            : await RobotLogs.DownloadAsync(_robot, entry, dest, bytesDownloaded, ct);
        _log($"Downloaded {entry.Name} to {path}");
        return path;
    }

    /// <summary>Downloads several logs. One that fails is reported in its result and does not stop the others.</summary>
    /// <param name="bytesDownloaded">Reports the log being downloaded and how many bytes of it are done.</param>
    public async Task<List<DownloadResult>> DownloadManyAsync(IEnumerable<LogEntry> entries, string dest,
        Action<LogEntry, long>? bytesDownloaded = null, CancellationToken ct = default)
    {
        var results = new List<DownloadResult>();
        foreach (var entry in entries)
            try
            {
                var progress = bytesDownloaded == null
                    ? null
                    : new Progress<long>(bytes => bytesDownloaded(entry, bytes));
                var path = await DownloadAsync(entry, dest, progress, ct);
                results.Add(new DownloadResult(entry.Name, entry.Source, path, null));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _log($"Error downloading {entry.Name}: {ex.Message}");
                results.Add(new DownloadResult(entry.Name, entry.Source, null, ex.Message));
            }

        return results;
    }

    public async Task DeleteAsync(LogEntry entry, CancellationToken ct = default)
    {
        _log($"Deleting {entry.Name}...");
        if (entry.Source == LogSource.Limelight)
            await _limelight.DeleteAsync(entry, ct);
        else
            await RobotLogs.DeleteAsync(_robot, entry, ct);
        _log($"Deleted {entry.Name}");
    }
}

public sealed record ListResult(List<LogEntry> Entries, List<string> Errors);

/// <param name="Path">The local file (or folder, for Limelight), null if the download failed.</param>
/// <param name="Error">Why the download failed, null if it succeeded.</param>
public sealed record DownloadResult(string Name, LogSource Source, string? Path, string? Error);
