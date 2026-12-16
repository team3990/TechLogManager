using System.Collections.Concurrent;

namespace TechLogManager;

/// <summary>Lists, downloads and deletes every kind of log. This is the entry point used by the GUI, the CLI and the MCP server.</summary>
public sealed class LogManager(string host, Action<string>? log = null) : IDisposable
{
    /// <summary>
    /// Downloads from the robot at the same time. More than one, because the robot compresses each log on a single core and
    /// small logs mostly wait for answers.
    /// </summary>
    private const int RobotDownloads = 3;

    private readonly Limelight _limelight = new(host);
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

    /// <summary>
    /// Downloads logs under <paramref name="dest"/>, several at the same time. One that fails is reported in its result and
    /// does not stop the others. The results are in the order of the entries.
    /// </summary>
    /// <param name="bytesDownloaded">Reports a log being downloaded and how many bytes of it are done.</param>
    /// <param name="finished">Called after each log, never twice at the same time.</param>
    public Task<List<DownloadResult>> DownloadManyAsync(IReadOnlyList<LogEntry> entries, string dest,
        Action<LogEntry, long>? bytesDownloaded = null, Action<LogEntry, DownloadResult>? finished = null,
        CancellationToken ct = default)
    {
        return RunAsync(entries, finished, (logs, done) => Task.WhenAll(logs
            .GroupBy(e => e.Device)
            .Select(device => ForEachAsync(device, device.Key == null ? RobotDownloads : 1,
                async entry => done(entry, await TryDownloadAsync(entry, dest, bytesDownloaded, ct))))));
    }

    private async Task<DownloadResult> TryDownloadAsync(LogEntry entry, string dest,
        Action<LogEntry, long>? bytesDownloaded, CancellationToken ct)
    {
        try
        {
            _log($"Downloading {entry.Name}...");
            var progress = bytesDownloaded == null ? null : new Progress<long>(bytes => bytesDownloaded(entry, bytes));
            var path = entry.Source == LogSource.Limelight
                ? await _limelight.DownloadAsync(entry, dest, progress, ct)
                : await RobotLogs.DownloadAsync(_robot, entry, dest, progress, ct);
            _log($"Downloaded {entry.Name} to {path}");
            return new DownloadResult(entry.Name, entry.Source, path, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log($"Error downloading {entry.Name}: {ex.Message}");
            return new DownloadResult(entry.Name, entry.Source, null, ex.Message);
        }
    }

    /// <summary>
    /// Deletes logs, from the robot and the Limelights at the same time. One that fails is reported in its result and does
    /// not stop the others. The results are in the order of the entries.
    /// </summary>
    /// <param name="finished">Called after each log, never twice at the same time.</param>
    public Task<List<DeleteResult>> DeleteManyAsync(IReadOnlyList<LogEntry> entries,
        Action<LogEntry, DeleteResult>? finished = null, CancellationToken ct = default)
    {
        return RunAsync(entries, finished, (logs, done) =>
        {
            _log($"Deleting {Display.Number(logs.Count)} log(s)...");
            return Task.WhenAll(logs
                .GroupBy(e => e.Device)
                .Select(device => device.Key == null
                    ? RobotLogs.DeleteManyAsync(_robot, device.ToList(), Deleted, ct)
                    : ForEachAsync(device, 1, async entry => Deleted(entry, await TryDeleteRecordingAsync(entry, ct)))));

            void Deleted(LogEntry entry, string? error)
            {
                _log(error == null ? $"Deleted {entry.Name}" : $"Error deleting {entry.Name}: {error}");
                done(entry, new DeleteResult(entry.Name, entry.Source, error));
            }
        });
    }

    private async Task<string?> TryDeleteRecordingAsync(LogEntry entry, CancellationToken ct)
    {
        try
        {
            await _limelight.DeleteAsync(entry, ct);
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return ex.Message;
        }
    }

    /// <summary>Collects the results that <paramref name="run"/> gives in any order and from any thread.</summary>
    private static async Task<List<TResult>> RunAsync<TResult>(IReadOnlyList<LogEntry> entries,
        Action<LogEntry, TResult>? finished, Func<IReadOnlyList<LogEntry>, Action<LogEntry, TResult>, Task> run)
    {
        var results = new Dictionary<LogEntry, TResult>();
        var distinct = entries.Distinct().ToList();
        await run(distinct, (entry, result) =>
        {
            lock (results)
            {
                results.Add(entry, result);
                finished?.Invoke(entry, result);
            }
        });
        return distinct.Select(entry => results[entry]).ToList();
    }

    /// <summary>
    /// Runs an action on each item, at most <paramref name="concurrency"/> at the same time. Unlike Parallel.ForEachAsync,
    /// it stays on the calling thread, which the GUI needs.
    /// </summary>
    internal static Task ForEachAsync<T>(IEnumerable<T> items, int concurrency, Func<T, Task> action)
    {
        var queue = new ConcurrentQueue<T>(items);
        return Task.WhenAll(Enumerable.Range(0, concurrency).Select(async _ =>
        {
            while (queue.TryDequeue(out var item)) await action(item);
        }));
    }
}

public sealed record ListResult(List<LogEntry> Entries, List<string> Errors);

/// <param name="Path">The local file (or folder, for Limelight), null if the download failed.</param>
/// <param name="Error">Why the download failed, null if it succeeded.</param>
public sealed record DownloadResult(string Name, LogSource Source, string? Path, string? Error);

/// <param name="Error">Why the log could not be deleted, null if it was deleted.</param>
public sealed record DeleteResult(string Name, LogSource Source, string? Error);
