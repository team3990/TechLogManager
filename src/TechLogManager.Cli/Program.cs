using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using TechLogManager;

namespace TechLogManager.Cli;

// Command line version of TechLogManager: logs of the robot (list, download, delete) and local logs (crop, merge).
// stdout only contains the result (a table, or JSON with --json), progress and errors go to stderr.
// Exit codes: 0 = success, 1 = something failed, 2 = invalid usage (nothing selected, unknown name, delete without --yes)
internal static class Program
{
    private const int Success = 0;
    private const int Failure = 1;
    private const int Usage = 2;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly Option<string?> HostOption = new("--host")
    {
        Description = $"Robot address (default: the GUI setting, or {RobotConnection.DefaultHost})",
        Recursive = true
    };

    private static readonly Option<bool> JsonOption = new("--json")
    {
        Description = "Print the result as JSON",
        Recursive = true
    };

    private static readonly Option<string[]> SourceOption = new("--source", "-s")
    {
        Description = "Log types to include: wpilog, hoot, limelight (comma separated or repeated, default: all)",
        AllowMultipleArgumentsPerToken = true
    };

    private static readonly Option<bool> MatchesOption = new("--matches")
    {
        Description = "Only include logs recorded during an FMS match"
    };

    private static readonly Option<string?> EventOption = new("--event")
    {
        Description = "Only include logs of this event, e.g. BCVI"
    };

    private static readonly Option<string?> MatchOption = new("--match")
    {
        Description = "Only include logs of this match, e.g. Q15 or BCVI_Q15 (P = practice, Q = qualification, " +
                      "E = elimination)"
    };

    private static readonly Option<int?> LatestOption = new("--latest", "-n")
    {
        Description = "Only the N newest logs"
    };

    private static readonly Option<bool> AllOption = new("--all")
    {
        Description = "Every log that matches the filters"
    };

    private static readonly Argument<string[]> NamesArgument = new("names")
    {
        Description = "Log names, as printed by 'tlm list'",
        Arity = ArgumentArity.ZeroOrMore
    };

    private static Task<int> Main(string[] args)
    {
        return BuildRootCommand().Parse(args).InvokeAsync();
    }

    internal static RootCommand BuildRootCommand()
    {
        var listCommand = new Command("list", "List the logs on the robot (newest first)")
        {
            SourceOption, MatchesOption, EventOption, MatchOption, LatestOption
        };
        listCommand.SetAction((result, ct) => RunAsync(result, ct, ListAsync));

        var destOption = new Option<string?>("--dest", "-d")
        {
            Description = "Destination folder (default: '{repository}/{yyyy-MM-dd-HH'h'mm}' from the GUI settings)"
        };
        var downloadCommand = new Command("download", "Download logs")
        {
            NamesArgument, SourceOption, MatchesOption, EventOption, MatchOption, LatestOption, AllOption, destOption
        };
        downloadCommand.SetAction((result, ct) =>
            RunAsync(result, ct, (manager, entries, json, token) =>
                DownloadAsync(manager, entries, json, result.GetValue(destOption), token)));

        var yesOption = new Option<bool>("--yes", "-y")
        {
            Description = "Actually delete (without it, only prints what would be deleted)"
        };
        var deleteCommand = new Command("delete", "Delete logs from the robot / Limelights")
        {
            NamesArgument, SourceOption, MatchesOption, EventOption, MatchOption, LatestOption, AllOption, yesOption
        };
        deleteCommand.SetAction((result, ct) =>
            RunAsync(result, ct, (manager, entries, json, token) =>
                DeleteAsync(manager, entries, json, result.GetValue(yesOption), token)));

        var filesArgument = new Argument<string[]>("files")
        {
            Description = "Local .wpilog files, patterns (*_Q*.wpilog), or match types in the current folder: practice, " +
                          "quals, elims (!quals = all except quals)",
            Arity = ArgumentArity.OneOrMore
        };
        var startPadOption = new Option<int>("--start-pad")
        {
            Description = "Milliseconds to keep before the robot is enabled",
            DefaultValueFactory = _ => (int)WpilogEditor.DefaultPadding.TotalMilliseconds
        };
        var endPadOption = new Option<int>("--end-pad")
        {
            Description = "Milliseconds to keep after the robot is disabled",
            DefaultValueFactory = _ => (int)WpilogEditor.DefaultPadding.TotalMilliseconds
        };
        var cropCommand = new Command("crop",
            "Keep only the match of local .wpilog files, in {name}-cropped.wpilog next to each one")
        {
            filesArgument, startPadOption, endPadOption
        };
        cropCommand.SetAction((result, ct) => CropAsync(result.GetValue(filesArgument)!,
            TimeSpan.FromMilliseconds(result.GetValue(startPadOption)),
            TimeSpan.FromMilliseconds(result.GetValue(endPadOption)), result.GetValue(JsonOption), ct));

        var outputOption = new Option<string>("--output", "-o")
        {
            Description = "Merged .wpilog file (replaced if it exists)",
            Required = true
        };
        var noCropOption = new Option<bool>("--no-crop")
        {
            Description = "Merge the whole logs instead of only the matches"
        };
        var mergeCommand = new Command("merge",
            "Put local .wpilog files one after the other in a single one, in the given order")
        {
            filesArgument, outputOption, noCropOption
        };
        mergeCommand.SetAction((result, ct) => MergeAsync(result.GetValue(filesArgument)!,
            result.GetValue(outputOption)!, !result.GetValue(noCropOption), result.GetValue(JsonOption), ct));

        var mcpCommand = new Command("mcp",
            "Run an MCP server on stdin/stdout, so AI agents can list, download, crop and merge logs (they cannot delete them)");
        mcpCommand.SetAction((result, ct) => McpLogServer.RunAsync(result.GetValue(HostOption), ct));

        return new RootCommand("TechLogManager: list, download and delete robot logs (Systemcore + Limelight), crop and merge local logs")
        {
            HostOption, JsonOption, listCommand, downloadCommand, deleteCommand, cropCommand, mergeCommand, mcpCommand
        };
    }

    private delegate Task<int> CommandBody(LogManager manager, List<LogEntry> entries, bool json, CancellationToken ct);

    /// <summary>Connects, lists, filters and selects the logs, then runs <paramref name="body"/> on the selection.</summary>
    private static async Task<int> RunAsync(ParseResult result, CancellationToken ct, CommandBody body)
    {
        var settings = SettingsManager.Load();
        var json = result.GetValue(JsonOption);

        List<LogSource> sources;
        LogFilter filter;
        try
        {
            sources = ParseSources(result.GetValue(SourceOption));
            filter = LogFilter.Create(result.GetValue(MatchesOption), result.GetValue(EventOption),
                result.GetValue(MatchOption));
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return Usage;
        }

        using var manager = new LogManager(result.GetValue(HostOption) ?? settings.RobotHost, Console.Error.WriteLine);
        try
        {
            await manager.ConnectAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Console.Error.WriteLine(ex.Message);
            return Failure;
        }

        var listResult = await manager.ListAsync(sources, ct);

        // 'list' has no names/--all: it shows everything that matches the filters
        var isList = result.CommandResult.Command.Name == "list";
        var names = isList ? [] : result.GetValue(NamesArgument) ?? [];
        var latest = result.GetValue(LatestOption);
        if (!isList && names.Length == 0 && latest == null && !result.GetValue(AllOption))
        {
            Console.Error.WriteLine("Nothing selected: pass log names, --latest N or --all");
            return Usage;
        }

        List<LogEntry> selected;
        try
        {
            selected = LogSelection.Select(listResult.Entries, names, filter, latest);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return Usage;
        }

        var exitCode = await body(manager, selected, json, ct);

        // A source that failed to list makes the selection incomplete, unless the logs were picked by name (all found)
        return listResult.Errors.Count > 0 && names.Length == 0 && exitCode == Success ? Failure : exitCode;
    }

    private static List<LogSource> ParseSources(string[]? values)
    {
        if (values == null || values.Length == 0) return Enum.GetValues<LogSource>().ToList();

        return values
            .SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(v => Enum.TryParse<LogSource>(v, true, out var source)
                ? source
                : throw new ArgumentException($"Unknown source '{v}' (expected wpilog, hoot or limelight)"))
            .Distinct()
            .ToList();
    }

    private static Task<int> ListAsync(LogManager manager, List<LogEntry> entries, bool json, CancellationToken ct)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(entries, Json));
            return Task.FromResult(Success);
        }

        foreach (var entry in entries)
            Console.WriteLine(string.Join("  ",
                (entry.Date?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "").PadRight(19),
                entry.Source.ToString().PadRight(9),
                (entry.Size is { } size ? $"{size / 1024.0 / 1024.0:0.0} MB" : "").PadLeft(9),
                (entry.Match is { } match ? $"{match.Event} {match.Type.ToString()[0]}{match.Number}" : "").PadRight(14),
                entry.Name));
        Console.Error.WriteLine($"{entries.Count} log(s)");
        return Task.FromResult(Success);
    }

    private static async Task<int> DownloadAsync(LogManager manager, List<LogEntry> entries, bool json, string? dest,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dest))
        {
            dest = SettingsManager.Load().GetDefaultDestination();
            if (dest == null)
            {
                Console.Error.WriteLine("No destination: pass --dest or set the repository location in the GUI settings");
                return Usage;
            }
        }

        var results = await manager.DownloadManyAsync(entries, dest, ct: ct);

        if (json) Console.WriteLine(JsonSerializer.Serialize(results, Json));
        else
            foreach (var r in results.Where(r => r.Path != null))
                Console.WriteLine(r.Path);

        Console.Error.WriteLine($"Downloaded {results.Count(r => r.Error == null)}/{results.Count} log(s) to {dest}");
        return results.All(r => r.Error == null) ? Success : Failure;
    }

    private static async Task<int> DeleteAsync(LogManager manager, List<LogEntry> entries, bool json, bool yes,
        CancellationToken ct)
    {
        if (!yes)
        {
            Console.Error.WriteLine($"Would delete {entries.Count} log(s), pass --yes to delete them:");
            foreach (var entry in entries) Console.Error.WriteLine($"  {entry.Name}");
            return Usage;
        }

        var results = new List<DeleteResult>();
        foreach (var entry in entries)
            try
            {
                await manager.DeleteAsync(entry, ct);
                results.Add(new DeleteResult(entry.Name, entry.Source, null));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"Error deleting {entry.Name}: {ex.Message}");
                results.Add(new DeleteResult(entry.Name, entry.Source, ex.Message));
            }

        if (json) Console.WriteLine(JsonSerializer.Serialize(results, Json));
        Console.Error.WriteLine($"Deleted {results.Count(r => r.Error == null)}/{results.Count} log(s)");
        return results.All(r => r.Error == null) ? Success : Failure;
    }

    private static async Task<int> CropAsync(string[] patterns, TimeSpan startPadding, TimeSpan endPadding, bool json,
        CancellationToken ct)
    {
        if (FindLocalLogs(patterns) is not { } files) return Usage;

        var results = new List<CropResult>();
        foreach (var file in files)
            try
            {
                Console.Error.WriteLine($"Cropping {file}...");
                results.Add(new CropResult(file, await WpilogEditor.CropAsync(file, startPadding, endPadding, ct), null));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"Error cropping {file}: {ex.Message}");
                results.Add(new CropResult(file, null, ex.Message));
            }

        if (json) Console.WriteLine(JsonSerializer.Serialize(results, Json));
        else
            foreach (var r in results.Where(r => r.Path != null))
                Console.WriteLine(r.Path);

        Console.Error.WriteLine($"Cropped {results.Count(r => r.Error == null)}/{results.Count} log(s)");
        return results.All(r => r.Error == null) ? Success : Failure;
    }

    private static async Task<int> MergeAsync(string[] patterns, string output, bool crop, bool json,
        CancellationToken ct)
    {
        if (FindLocalLogs(patterns) is not { } files) return Usage;

        output = Path.GetFullPath(output);
        List<string> warnings;
        try
        {
            warnings = await WpilogEditor.MergeAsync(files, output, crop, Console.Error.WriteLine, ct);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return Usage;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Console.Error.WriteLine($"Error merging: {ex.Message}");
            return Failure;
        }

        Console.WriteLine(json ? JsonSerializer.Serialize(new { Path = output, Logs = files, Warnings = warnings }, Json) : output);
        Console.Error.WriteLine($"Merged {files.Count} log(s)");
        return Success;
    }

    private static List<string>? FindLocalLogs(string[] patterns)
    {
        try
        {
            return LocalLogs.Find(patterns, Environment.CurrentDirectory);
        }
        catch (FileNotFoundException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return null;
        }
    }

    private sealed record CropResult(string Log, string? Path, string? Error);

    private sealed record DeleteResult(string Name, LogSource Source, string? Error);
}
