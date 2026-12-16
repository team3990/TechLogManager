using System.Globalization;
using System.IO.Compression;
using System.Text;
using Renci.SshNet;

namespace TechLogManager;

/// <summary>
/// Runs commands on the robot, to delete many files at once and to compress the files before sending them. The robot may
/// not allow it: everything done here can also be done with SFTP, but slower.
/// </summary>
internal sealed class RobotCommands(ConnectionInfo connectionInfo) : IDisposable
{
    /// <summary>How long the robot has to answer, or to send the next part of a file.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(15);

    /// <summary>A robot that ignores commands must not delay the first download for long.</summary>
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Deleting big files can be slow on a USB stick.</summary>
    private static readonly TimeSpan DeleteTimeout = TimeSpan.FromSeconds(60);

    private readonly SshClient _client = new(connectionInfo);
    private readonly SemaphoreSlim _lock = new(1);
    private bool? _available;

    public void Dispose()
    {
        _client.Dispose();
    }

    public void Disconnect()
    {
        _client.Disconnect();
    }

    /// <summary>Connects the first time. Returns false if the robot refuses commands or does not have the needed ones.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_available is { } available) return available;
            try
            {
                await _client.ConnectAsync(ct);
                var (output, _) = await RunAsync("command -v nice && command -v gzip && echo ready", CheckTimeout, ct);
                _available = output.TrimEnd().EndsWith("ready", StringComparison.Ordinal);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                _available = false;
            }

            return _available.Value;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Writes the content of a remote file to <paramref name="output"/>. It is compressed during the transfer.</summary>
    /// <exception cref="InvalidDataException">The robot could not read or compress the file.</exception>
    /// <exception cref="TimeoutException">The robot stopped answering.</exception>
    public async Task DownloadAsync(string path, Stream output, IProgress<long>? bytesDownloaded, CancellationToken ct)
    {
        // nice: the robot code has priority
        using var command = _client.CreateCommand($"nice gzip -1 -c {Quote(path)}");
        var execution = command.ExecuteAsync(ct);
        try
        {
            await using var content = new GZipStream(command.OutputStream, CompressionMode.Decompress, true);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await content.ReadAsync(buffer, ct).AsTask().WaitAsync(AnswerTimeout, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                bytesDownloaded?.Report(total);
            }

            await execution.WaitAsync(AnswerTimeout, ct);
        }
        catch
        {
            // It ends when the command is disposed, its error would be the same
            _ = execution.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }

        if (command.ExitStatus != 0)
            throw new InvalidDataException($"gzip failed on the robot: {command.Error.Trim()}");
    }

    /// <summary>
    /// Deletes files, then the <paramref name="directories"/> that are empty. Returns the files that are still there, with
    /// the reason.
    /// </summary>
    public async Task<Dictionary<string, string>> DeleteAsync(IReadOnlyList<string> files,
        IEnumerable<string> directories, CancellationToken ct)
    {
        var (output, error) = await RunAsync(DeleteScript(files, directories), DeleteTimeout, ct);
        return ParseDeleteOutput(files, output, error);
    }

    /// <summary>The script prints the index of each file that still exists, then "done".</summary>
    internal static string DeleteScript(IEnumerable<string> files, IEnumerable<string> directories)
    {
        var script = new StringBuilder();
        script.Append($"set -- {string.Join(' ', files.Select(Quote))}\n");
        script.Append("rm -f -- \"$@\"\n");
        script.Append("i=0\n");
        script.Append("for f; do if [ -e \"$f\" ] || [ -L \"$f\" ]; then echo $i; fi; i=$((i+1)); done\n");
        // rmdir refuses to delete a directory that is not empty
        foreach (var directory in directories) script.Append($"rmdir -- {Quote(directory)} 2>/dev/null\n");
        script.Append("echo done");
        return script.ToString();
    }

    internal static Dictionary<string, string> ParseDeleteOutput(IReadOnlyList<string> files, string output, string error)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.LastOrDefault() != "done")
            return files.ToDictionary(f => f, _ => $"The robot did not confirm the deletion. {error}".Trim());

        var reasons = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines[..^1]
            .Select(line => files[int.Parse(line, CultureInfo.InvariantCulture)])
            .ToDictionary(f => f, f => reasons.FirstOrDefault(r => r.Contains(f)) ?? "The file is still on the robot");
    }

    /// <summary>Between single quotes, the shell does not interpret anything.</summary>
    internal static string Quote(string text)
    {
        return $"'{text.Replace("'", "'\\''")}'";
    }

    private async Task<(string Output, string Error)> RunAsync(string script, TimeSpan timeout, CancellationToken ct)
    {
        using var command = _client.CreateCommand(script);
        var execution = command.ExecuteAsync(ct);
        try
        {
            await execution.WaitAsync(timeout, ct);
        }
        catch
        {
            _ = execution.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }

        return (command.Result, command.Error);
    }
}
