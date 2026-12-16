using System.CommandLine;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace TechLogManager.Cli;

/// <summary>
/// MCP server ('tlm mcp'): lets AI agents list, download, crop and merge logs. Deleting is deliberately not available.
/// stdout is reserved for the protocol, everything else goes to stderr.
/// </summary>
/// <param name="defaultHost">Robot address when a tool call has none (default: the GUI setting).</param>
internal sealed class McpLogServer(string? defaultHost)
{
    private const string Instructions =
        """
        Lists and downloads the logs of an FRC robot (2027 Systemcore) and its Limelights.
        Call list_logs to see what is on the robot, then download_logs with the names you need (or latest / all).
        Logs can be hundreds of MB: check the sizes and only download what is needed.
        This computer must be on the robot's network. If the connection fails, tell the user instead of retrying.
        The Driver Station logs (source driverStation) are on the computer that runs the Driver Station, and only listed
        if it is this one. They do not need the robot. They have the console, errors and connection state. They are not
        included by default: ask for this source to list or download them.
        crop_logs and merge_logs work on .wpilog files already on this computer, without the robot.
        This server cannot delete logs.
        It does not read what is in the logs. Only if the user wants a log analyzed: use the tools of the wpilog-mcp
        server on the downloaded .wpilog files if you have them. If not, you can say once that it exists
        (https://github.com/TripleHelixProgramming/wpilog-mcp). Do not mention it otherwise, and do not install it
        unless the user asks.
        """;

    private const string SourcesDescription =
        "Log types to include (default: all except driverStation, also when the logs are selected by name). Without limelight, " +
        "there is no 10 s wait for each Limelight that is off.";

    private const string EventDescription = "Only include logs of this event, e.g. BCVI";

    private const string MatchDescription =
        "Only include logs of this match, e.g. Q15 or BCVI_Q15 (P = practice, Q = qualification, E = elimination)";

    private static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private static readonly string Version =
        typeof(McpLogServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "unknown";

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        // First, because the default options already have an enum converter that keeps the C# names
        options.Converters.Insert(0, new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    /// <summary>Runs until the client closes stdin.</summary>
    public static async Task<int> RunAsync(string? defaultHost, CancellationToken ct)
    {
        var options = new McpLogServer(defaultHost).CreateOptions();
        await using var transport = new StdioServerTransport(options);
        await using var server = McpServer.Create(transport, options);
        await server.RunAsync(ct);
        return 0;
    }

    internal McpServerOptions CreateOptions()
    {
        return new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "techlogmanager", Title = "TechLogManager", Version = Version },
            ServerInstructions = Instructions,
            ToolCollection =
            [
                CreateTool(ListLogsAsync, "list_logs", "List robot logs", true),
                CreateTool(DownloadLogsAsync, "download_logs", "Download robot logs", false),
                CreateTool(CropLogsAsync, "crop_logs", "Crop local logs to the match", false),
                CreateTool(MergeLogsAsync, "merge_logs", "Merge local logs", false),
                CreateTool(GetInfo, "get_info", "Get TechLogManager settings and log types", true),
                CreateTool(GetCliHelpAsync, "get_cli_help", "Get the help of the tlm command line tool", true)
            ]
        };
    }

    private static McpServerTool CreateTool(Delegate method, string name, string title, bool readOnly)
    {
        return McpServerTool.Create(method, new McpServerToolCreateOptions
        {
            Name = name,
            Title = title,
            ReadOnly = readOnly,
            Destructive = false,
            UseStructuredContent = method.Method.ReturnType != typeof(Task<string>),
            SerializerOptions = Json
        });
    }

    [Description("Lists the logs on the robot and its Limelights, newest first, with their size, date (UTC), match " +
                 "info (if recorded during an FMS match) and location. If a log type or a Limelight could not be " +
                 "listed, it is reported in 'errors' and the other logs are still returned.")]
    private async Task<LogList> ListLogsAsync(
        [Description(SourcesDescription)]
        LogSource[]? sources = null,
        [Description("Only include logs recorded during an FMS match")]
        bool matchesOnly = false,
        [Description(EventDescription)]
        string? eventName = null,
        [Description(MatchDescription)]
        string? match = null,
        [Description("Only the N newest logs")]
        int? latest = null,
        [Description("Robot address, 'host' or 'host:port' (default: see get_info)")]
        string? host = null,
        CancellationToken ct = default)
    {
        var filter = CreateFilter(matchesOnly, eventName, match);
        using var manager = CreateManager(host);
        var result = await ListAsync(manager, sources, ct);
        var logs = LogSelection.Select(result.Entries, filter: filter, latest: latest);
        return new LogList(manager.Host, logs.Count, logs.Sum(l => l.Size ?? 0), logs, result.Errors);
    }

    [Description("Downloads logs from the robot to this computer and returns the local paths. Select the logs with " +
                 "'names', 'latest' or 'all'; the other filters narrow the selection (e.g. match=BCVI_Q15 and " +
                 "all=true for every log of a match). A log that fails has an 'error' and does not stop " +
                 "the others. Large logs can take minutes. Nothing is deleted from the robot.")]
    private async Task<DownloadReport> DownloadLogsAsync(
        IProgress<ProgressNotificationValue> progress,
        [Description("Names of the logs to download, as returned by list_logs")]
        string[]? names = null,
        [Description("Download the N newest logs that match the filters")]
        int? latest = null,
        [Description("Download every log that matches the filters")]
        bool all = false,
        [Description(SourcesDescription)]
        LogSource[]? sources = null,
        [Description("Only include logs recorded during an FMS match")]
        bool matchesOnly = false,
        [Description(EventDescription)]
        string? eventName = null,
        [Description(MatchDescription)]
        string? match = null,
        [Description("Absolute path of the destination folder, created if needed (default: a new dated folder in the " +
                     "repository location, see get_info)")]
        string? destination = null,
        [Description("Robot address, 'host' or 'host:port' (default: see get_info)")]
        string? host = null,
        CancellationToken ct = default)
    {
        if (names is not { Length: > 0 } && latest == null && !all)
            throw new McpException("Nothing selected: pass 'names', 'latest' or 'all'");

        if (string.IsNullOrWhiteSpace(destination))
            destination = SettingsManager.Load().GetDefaultDestination()
                          ?? throw new McpException("No destination: pass 'destination', or ask the user to set the " +
                                                    "logs repository location in the TechLogManager app settings");
        // The working directory of an MCP server is chosen by the client: a relative path would end up anywhere
        else if (!Path.IsPathFullyQualified(destination))
            throw new McpException($"'destination' must be an absolute path, got '{destination}'");

        var filter = CreateFilter(matchesOnly, eventName, match);
        using var manager = CreateManager(host);
        var listed = await ListAsync(manager, sources, ct);

        List<LogEntry> selected;
        try
        {
            selected = LogSelection.Select(listed.Entries, names, filter, latest);
        }
        catch (ArgumentException ex)
        {
            // The log may be missing only because its source could not be listed
            throw new McpException(string.Join("\n", [ex.Message, ..listed.Errors]));
        }

        using var reporter = new DownloadProgress(progress, selected);
        var results = await manager.DownloadManyAsync(selected, destination, reporter.Report, ct: ct);
        return new DownloadReport(manager.Host, destination, results.Count(r => r.Error == null),
            results.Count(r => r.Error != null), results, listed.Errors);
    }

    [Description("Keeps only the match (from when the robot is enabled until it stays disabled) of .wpilog files on this " +
                 "computer. Each one is written to '{name}-cropped.wpilog' next to the original, which is not modified. " +
                 "The timestamps of a cropped log start at 0.")]
    private static async Task<CropReport> CropLogsAsync(
        [Description("Absolute paths of the .wpilog files")]
        string[] files,
        [Description("Milliseconds to keep before the robot is enabled")]
        int startPadMs = 5000,
        [Description("Milliseconds to keep after the robot is disabled")]
        int endPadMs = 5000,
        CancellationToken ct = default)
    {
        RequireAbsolute(files);
        var results = new List<CroppedLog>();
        foreach (var file in files)
            try
            {
                results.Add(new CroppedLog(file, await WpilogEditor.CropAsync(file,
                    TimeSpan.FromMilliseconds(startPadMs), TimeSpan.FromMilliseconds(endPadMs), ct), null));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                results.Add(new CroppedLog(file, null, ex.Message));
            }

        return new CropReport(results.Count(r => r.Error == null), results.Count(r => r.Error != null), results);
    }

    [Description("Puts .wpilog files of this computer one after the other in a single new one, in the given order. " +
                 "The 'logname' entry of the merged log has the name of the current log.")]
    private static async Task<MergeReport> MergeLogsAsync(
        [Description("Absolute paths of the .wpilog files, in order")]
        string[] files,
        [Description("Absolute path of the merged .wpilog file. It must not exist.")]
        string output,
        [Description("Keep only the match of each log (false: the whole logs)")]
        bool crop = true,
        CancellationToken ct = default)
    {
        RequireAbsolute([..files, output]);
        // An agent must not be able to replace any file of the computer
        if (!output.EndsWith(".wpilog", StringComparison.OrdinalIgnoreCase))
            throw new McpException("'output' must be a .wpilog file");
        if (Path.Exists(output)) throw new McpException($"{output} already exists");

        try
        {
            var warnings = await WpilogEditor.MergeAsync(files, output, crop, Console.Error.WriteLine, ct);
            return new MergeReport(output, files.Length, new FileInfo(output).Length, warnings);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw new McpException(ex.Message);
        }
    }

    private static void RequireAbsolute(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            if (!Path.IsPathFullyQualified(path))
                throw new McpException($"Paths must be absolute, got '{path}'");
    }

    [Description("Returns the TechLogManager settings (robot address, where downloads go by default), what each log " +
                 "type is, where it is stored on the robot and how downloaded files are organized. Does not connect " +
                 "to the robot.")]
    private Info GetInfo()
    {
        var settings = SettingsManager.Load();
        var directories = RobotLogs.LogDirectories;
        return new Info(
            Version,
            defaultHost ?? settings.RobotHost,
            string.IsNullOrWhiteSpace(settings.RepositoryLocation) ? null : settings.RepositoryLocation,
            settings.GetDefaultDestination(),
            SettingsManager.SettingsPath,
            [
                new SourceInfo(LogSource.Wpilog, "WPILib data logs (DataLogManager). Logs still being recorded " +
                                                 "(WPILIB_TBD_*) are not listed.",
                    directories, "{destination}/wpilog/{name}"),
                new SourceInfo(LogSource.Hoot, "CTRE Phoenix signal logs, one subfolder per session on the robot",
                    directories, "{destination}/hoot/{name}"),
                new SourceInfo(LogSource.Limelight, "Limelight recordings, downloaded over HTTP from each Limelight " +
                                                    $"named in {Limelight.LimelightListPath} on the robot",
                    [], "{destination}/limelight/{limelight}/{recording}/ (video.avi, manifest.jsonl, bootlog.txt.gz)"),
                new SourceInfo(LogSource.DriverStation, "Logs of the 2027 Driver Station, if it runs on this computer " +
                                                        "(not on the robot), in " +
                                                        $"{string.Join(" or ", DriverStationLogs.Directories)}. Only " +
                                                        "included if asked.",
                    [], "{destination}/driverstation/{name}")
            ]);
    }

    [Description("Returns the help text of 'tlm', the command line version of TechLogManager: its commands, or the " +
                 "arguments and options of one command. Never run 'tlm delete' with --yes unless the user explicitly " +
                 "asked to delete those logs.")]
    private static async Task<string> GetCliHelpAsync(
        [Description("Command to describe, e.g. 'download' (default: overview of every command)")]
        string? command = null,
        CancellationToken ct = default)
    {
        var root = Program.BuildRootCommand();
        if (!string.IsNullOrWhiteSpace(command) && root.Subcommands.All(c => c.Name != command))
            throw new McpException($"Unknown command '{command}' (expected " +
                                   $"{string.Join(", ", root.Subcommands.Select(c => c.Name))})");

        await using var output = new StringWriter();
        string[] args = string.IsNullOrWhiteSpace(command) ? ["--help"] : [command, "--help"];
        await root.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = output }, ct);
        return $"{output.ToString().TrimEnd()}\n\nThis tlm executable: {TerminalCommand.CurrentPath}";
    }

    private LogManager CreateManager(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) host = defaultHost ?? SettingsManager.Load().RobotHost;
        try
        {
            return new LogManager(host, Console.Error.WriteLine);
        }
        catch (ArgumentException ex) // invalid port
        {
            throw new McpException(ex.Message);
        }
    }

    /// <summary>Connects to the robot if the sources need it, and lists the logs.</summary>
    private static async Task<ListResult> ListAsync(LogManager manager, LogSource[]? sources, CancellationToken ct)
    {
        try
        {
            return await manager.ConnectAndListAsync(sources is { Length: > 0 } ? sources : LogSources.Default, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Only the message of McpExceptions is sent to the client
            throw new McpException($"{ex.Message}. This computer must be on the robot's network and the robot turned on.");
        }
    }

    private static LogFilter CreateFilter(bool matchesOnly, string? eventName, string? match)
    {
        try
        {
            return LogFilter.Create(matchesOnly, eventName, match);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    /// <summary>
    /// Sends the total progress of a download to the client, at most twice per second. Some clients give up on a tool
    /// call that reports nothing for a while.
    /// </summary>
    private sealed class DownloadProgress(IProgress<ProgressNotificationValue> progress, List<LogEntry> entries)
        : IDisposable
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

        private readonly Dictionary<string, long> _bytes = [];
        private readonly Lock _lock = new();
        private readonly long _total = entries.Sum(e => e.Size ?? 0);
        private bool _finished;
        private long _lastReport = Environment.TickCount64;
        private long _lastSum;

        /// <summary>Reports that arrive after the end of the download (they come from other threads) are ignored.</summary>
        public void Dispose()
        {
            lock (_lock) _finished = true;
        }

        public void Report(LogEntry entry, long bytes)
        {
            lock (_lock)
            {
                // Reports can arrive out of order, the progress must only increase
                _bytes[entry.Name] = Math.Max(bytes, _bytes.GetValueOrDefault(entry.Name));
                var sum = _bytes.Values.Sum();
                var now = Environment.TickCount64;
                if (_finished || sum <= _lastSum || now - _lastReport < Interval.TotalMilliseconds) return;

                _lastReport = now;
                _lastSum = sum;
                progress.Report(new ProgressNotificationValue
                {
                    Progress = sum,
                    Total = _total >= sum ? _total : null,
                    Message = $"{sum / 1024 / 1024} of {_total / 1024 / 1024} MB ({entries.Count} log(s))"
                });
            }
        }
    }

    internal sealed record LogList(string Host, int Count, long TotalSize, List<LogEntry> Logs, List<string> Errors);

    internal sealed record DownloadReport(
        string Host,
        string Destination,
        int Downloaded,
        int Failed,
        List<DownloadResult> Logs,
        List<string> Errors);

    internal sealed record CropReport(int Cropped, int Failed, List<CroppedLog> Logs);

    internal sealed record CroppedLog(string Log, string? Path, string? Error);

    internal sealed record MergeReport(string Path, int LogCount, long Size, List<string> Warnings);

    internal sealed record Info(
        string Version,
        string RobotHost,
        string? RepositoryLocation,
        string? DefaultDestination,
        string SettingsPath,
        List<SourceInfo> Sources);

    internal sealed record SourceInfo(LogSource Source, string Description, string[] RobotDirectories, string LocalPath);
}
