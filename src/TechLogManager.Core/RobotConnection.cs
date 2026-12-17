using Renci.SshNet;
using Renci.SshNet.Common;

namespace TechLogManager;

/// <summary>SFTP connection to the Systemcore, and commands to go faster when the robot allows it.</summary>
public sealed class RobotConnection : IDisposable
{
    public const string DefaultHost = "robot.local";
    private const string Username = "systemcore";
    private const string Password = "systemcore";

    /// <summary>Compressing smaller files is not worth a command.</summary>
    private const long MinSizeToCompress = 1_000_000;

    /// <summary>A command has a maximum length (32 KB for an SSH packet).</summary>
    private const int MaxDeletedPerCommand = 100;

    private readonly RobotCommands _commands;
    private readonly SftpClient _sftpClient;

    /// <param name="host">Host name or IP, optionally followed by ":port" (default port 22).</param>
    public RobotConnection(string host)
    {
        Host = CleanHost(host);

        var port = 22;
        var hostName = Host;
        var colon = Host.LastIndexOf(':');
        if (colon > 0 && Host.IndexOf(':') == colon && int.TryParse(Host[(colon + 1)..], out var parsedPort))
        {
            hostName = Host[..colon];
            port = parsedPort;
        }

        _sftpClient = new SftpClient(hostName, port, Username, Password);
        _sftpClient.ConnectionInfo.Timeout = TimeSpan.FromSeconds(10);
        // Time to wait for each answer, not for a whole download. Infinite by default, which would hang forever if the
        // robot is turned off during a transfer.
        _sftpClient.OperationTimeout = TimeSpan.FromSeconds(15);

        _commands = new RobotCommands(new PasswordConnectionInfo(hostName, port, Username, Password)
        {
            Timeout = TimeSpan.FromSeconds(10)
        });
    }

    public string Host { get; }

    /// <summary>The address typed by the user, without spaces around it, or the default one if it is empty.</summary>
    internal static string CleanHost(string host)
    {
        return string.IsNullOrWhiteSpace(host) ? DefaultHost : host.Trim();
    }

    public void Dispose()
    {
        _commands.Dispose();
        _sftpClient.Dispose();
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        try
        {
            await _sftpClient.ConnectAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw new Exception($"Could not connect to {Host}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Lists the regular files in <paramref name="directory"/> and its subdirectories. A missing directory is empty.
    /// Paths are built from <paramref name="directory"/> (not the server's canonical path) so they keep the same prefix.
    /// </summary>
    public async Task<List<RemoteFile>> ListFilesAsync(string directory, int maxDepth = 3, CancellationToken ct = default)
    {
        var files = new List<RemoteFile>();
        try
        {
            await foreach (var file in _sftpClient.ListDirectoryAsync(directory, ct))
            {
                if (file.Name is "." or "..") continue;
                var path = $"{directory.TrimEnd('/')}/{file.Name}";
                if (file.IsRegularFile) files.Add(new RemoteFile(path, file.Name, file.Length, file.LastWriteTimeUtc));
                else if (file.IsDirectory && maxDepth > 0)
                    files.AddRange(await ListFilesAsync(path, maxDepth - 1, ct));
            }
        }
        catch (SftpPathNotFoundException)
        {
            // Directory does not exist (e.g. no USB stick), nothing to list
        }

        return files;
    }

    public async Task<string?> TryReadAllTextAsync(string path, CancellationToken ct = default)
    {
        if (!await _sftpClient.ExistsAsync(path, ct)) return null;
        return await Task.Run(() => _sftpClient.ReadAllText(path), ct);
    }

    public async Task DownloadAsync(string remotePath, string localPath, long size,
        IProgress<long>? bytesDownloaded = null, CancellationToken ct = default)
    {
        if (size >= MinSizeToCompress && await _commands.IsAvailableAsync(ct))
            try
            {
                // Task.Run: the decompression would slow down the GUI
                await DisconnectOnTimeoutAsync(() => Task.Run(() => LocalFile.WriteAsync(localPath,
                    stream => _commands.DownloadAsync(remotePath, stream, bytesDownloaded, ct)), ct));
                return;
            }
            catch (InvalidDataException)
            {
                // Try without compression, at least for a better error message
            }

        var progress = bytesDownloaded == null
            ? null
            : new Progress<DownloadFileProgressReport>(r => bytesDownloaded.Report((long)r.TotalBytesDownloaded));
        await DisconnectOnTimeoutAsync(() => LocalFile.WriteAsync(localPath,
            stream => _sftpClient.DownloadFileAsync(remotePath, stream, progress, ct)));
    }

    public Task DeleteFileAsync(string path, CancellationToken ct = default)
    {
        return DisconnectOnTimeoutAsync(() => _sftpClient.DeleteFileAsync(path, ct));
    }

    /// <summary>True if <see cref="DeleteFilesAsync"/> can be used.</summary>
    public Task<bool> CanDeleteManyAsync(CancellationToken ct = default)
    {
        return _commands.IsAvailableAsync(ct);
    }

    /// <summary>Deletes many files with few commands, and the given parent directories that become empty.</summary>
    /// <param name="files">Each file, with the directory to delete if it is empty (or null).</param>
    /// <param name="deleted">Called for each file, with the error (or null if it was deleted).</param>
    public async Task DeleteFilesAsync(IEnumerable<(string Path, string? Directory)> files,
        Action<string, string?> deleted, CancellationToken ct = default)
    {
        foreach (var chunk in files.Chunk(MaxDeletedPerCommand))
        {
            var paths = chunk.Select(f => f.Path).ToList();
            Dictionary<string, string> errors;
            try
            {
                errors = [];
                await DisconnectOnTimeoutAsync(async () => errors = await _commands.DeleteAsync(paths,
                    chunk.Select(f => f.Directory).OfType<string>().Distinct(), ct));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                errors = paths.ToDictionary(p => p, _ => ex.Message);
            }

            foreach (var path in paths) deleted(path, errors.GetValueOrDefault(path));
        }
    }

    /// <summary>
    /// Disconnects if the robot stops answering, so the next operations fail right away instead of each waiting for
    /// the timeout.
    /// </summary>
    private async Task DisconnectOnTimeoutAsync(Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception ex) when (ex is SshOperationTimeoutException or TimeoutException)
        {
            await Task.Run(() =>
            {
                _commands.Disconnect();
                _sftpClient.Disconnect();
            });
            throw;
        }
    }

    /// <summary>Deletes <paramref name="directory"/> if it contains nothing.</summary>
    public async Task DeleteDirectoryIfEmptyAsync(string directory, CancellationToken ct = default)
    {
        await foreach (var file in _sftpClient.ListDirectoryAsync(directory, ct))
            if (file.Name is not ("." or ".."))
                return;

        await _sftpClient.DeleteDirectoryAsync(directory, ct);
    }
}

public sealed record RemoteFile(string FullName, string Name, long Length, DateTime LastWriteTimeUtc);
