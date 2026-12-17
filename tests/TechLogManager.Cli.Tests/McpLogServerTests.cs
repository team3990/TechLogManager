using System.IO.Pipelines;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace TechLogManager.Cli.Tests;

/// <summary>Calls the MCP server with a real client, over in-memory pipes. Nothing here needs a robot.</summary>
public sealed class McpLogServerTests : IAsyncLifetime
{
    private McpClient _client = null!;
    private McpServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        _server = McpServer.Create(
            new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()),
            new McpLogServer("127.0.0.1:1").CreateOptions()); // nothing listens on this port
        _ = _server.RunAsync(CancellationToken.None);
        _client = await McpClient.CreateAsync(
            new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()), cancellationToken: Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.DisposeAsync();
    }

    private async Task<(bool IsError, string Text)> CallAsync(string tool, Dictionary<string, object?>? args = null)
    {
        var result = await _client.CallToolAsync(tool, args, cancellationToken: Ct);
        return (result.IsError == true, string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    [Fact]
    public async Task Tools_DoNotIncludeDelete()
    {
        var tools = await _client.ListToolsAsync(cancellationToken: Ct);

        Assert.Equal(["crop_logs", "download_logs", "get_cli_help", "get_info", "list_logs", "merge_logs"], tools.Select(t => t.Name).Order());
        Assert.All(tools, t => Assert.False(t.ProtocolTool.Annotations!.DestructiveHint));
    }

    [Fact]
    public void Instructions_SayHowToAnalyzeLogs()
    {
        Assert.Contains("wpilog-mcp", _client.ServerInstructions);
    }

    [Fact]
    public async Task GetInfo_DescribesEveryLogType()
    {
        var (isError, text) = await CallAsync("get_info");

        Assert.False(isError);
        Assert.Contains("\"robotHost\":\"127.0.0.1:1\"", text);
        Assert.Contains("\"wpilog\"", text);
        Assert.Contains("\"hoot\"", text);
        Assert.Contains("\"limelight\"", text);
        Assert.Contains("\"driverStation\"", text);
    }

    [Fact]
    public async Task GetCliHelp_ReturnsTheRealHelp()
    {
        Assert.Contains("download", (await CallAsync("get_cli_help")).Text);
        Assert.Contains("--dest", (await CallAsync("get_cli_help", new() { ["command"] = "download" })).Text);

        var (isError, text) = await CallAsync("get_cli_help", new() { ["command"] = "nope" });
        Assert.True(isError);
        Assert.Contains("Unknown command 'nope'", text);
    }

    [Fact]
    public async Task Download_RejectsInvalidArguments()
    {
        var (isError, text) = await CallAsync("download_logs");
        Assert.True(isError);
        Assert.Contains("Nothing selected", text);

        (isError, text) = await CallAsync("download_logs", new() { ["all"] = true, ["destination"] = "logs" });
        Assert.True(isError);
        Assert.Contains("absolute path", text);
    }

    [Fact]
    public async Task Merge_RefusesUnsafeOutputs()
    {
        var existing = Path.GetTempFileName();
        var log = Path.ChangeExtension(existing, ".wpilog");
        File.Move(existing, log);
        try
        {
            foreach (var (output, error) in new[]
                         { ("merged.wpilog", "absolute"), (existing, "must be a .wpilog"), (log, "already exists") })
            {
                var (isError, text) = await CallAsync("merge_logs", new() { ["files"] = new[] { log }, ["output"] = output });
                Assert.True(isError);
                Assert.Contains(error, text);
            }
        }
        finally
        {
            File.Delete(log);
        }
    }

    [Fact]
    public async Task List_ReportsWhyItCannotConnect()
    {
        var (isError, text) = await CallAsync("list_logs");

        Assert.True(isError);
        Assert.Contains("Could not connect to 127.0.0.1:1", text);
    }

    [Fact]
    public async Task List_DriverStationLogs_DoesNotNeedTheRobot()
    {
        var (isError, text) = await CallAsync("list_logs", new() { ["sources"] = new[] { "driverStation" } });

        Assert.False(isError);
        Assert.Contains("\"errors\":[]", text);
    }
}
