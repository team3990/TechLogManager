namespace TechLogManager.Core.Tests;

public sealed class DriverStationLogsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tlm-tests").FullName;
    private readonly string _logs;
    private readonly LogManager _manager;

    public DriverStationLogsTests()
    {
        _logs = Path.Combine(_root, "Logs");
        // Nothing listens on this port
        _manager = new LogManager("127.0.0.1:1") { DriverStationDirectories = [Path.Combine(_root, "missing"), _logs] };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _manager.Dispose();
        Directory.Delete(_root, true);
    }

    private string Write(string name, bool recording = false)
    {
        Directory.CreateDirectory(_logs);
        var path = Path.Combine(_logs, name);
        File.WriteAllText(path, name);
        if (!recording) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        return path;
    }

    [Fact]
    public async Task List_DoesNotNeedTheRobot()
    {
        var path = Write("FIRST_DS_20261216_183034.wpilog");
        Write("FIRST_DS_20261031_181312_FMS_ONHAM1_Q_27(0).wpilog");
        Write("DriverStation.wpilog");

        var result = await _manager.ConnectAndListAsync([LogSource.DriverStation], Ct);

        Assert.Empty(result.Errors);
        Assert.Equal(
        [
            new LogEntry(LogSource.DriverStation, "FIRST_DS_20261216_183034.wpilog", path,
                new DateTimeOffset(2026, 12, 16, 18, 30, 34, TimeSpan.Zero), 31),
            new LogEntry(LogSource.DriverStation, "FIRST_DS_20261031_181312_FMS_ONHAM1_Q_27(0).wpilog",
                Path.Combine(_logs, "FIRST_DS_20261031_181312_FMS_ONHAM1_Q_27(0).wpilog"),
                new DateTimeOffset(2026, 10, 31, 18, 13, 12, TimeSpan.Zero), 50,
                new MatchInfo("ONHAM1", MatchType.Qualification, 27))
        ], result.Entries);
    }

    [Fact]
    public async Task List_NoDriverStationOnThisComputer_IsEmptyWithoutError()
    {
        var result = await _manager.ConnectAndListAsync([LogSource.DriverStation], Ct);
        Assert.Empty(result.Entries);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task List_RobotNotFound_StillListsTheLogsOfThisComputer()
    {
        Write("FIRST_DS_20261216_183034.wpilog");

        var result = await _manager.ConnectAndListAsync([LogSource.Wpilog, LogSource.DriverStation], Ct);
        Assert.Single(result.Entries);
        Assert.Contains("Could not connect to 127.0.0.1:1", Assert.Single(result.Errors));

        await Assert.ThrowsAnyAsync<Exception>(() => _manager.ConnectAndListAsync([LogSource.Wpilog], Ct));
    }

    [Fact]
    public async Task Download_CopiesTheLog_EvenIfItIsBeingWritten()
    {
        var path = Write("FIRST_DS_20261216_183034.wpilog", true);
        await using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        var entries = (await _manager.ConnectAndListAsync([LogSource.DriverStation], Ct)).Entries;

        var result = Assert.Single(await _manager.DownloadManyAsync(entries, Path.Combine(_root, "dest"), ct: Ct));

        Assert.Null(result.Error);
        Assert.Equal(Path.Combine(_root, "dest", "driverstation", "FIRST_DS_20261216_183034.wpilog"), result.Path);
        Assert.Equal("FIRST_DS_20261216_183034.wpilog", File.ReadAllText(result.Path!));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Delete_KeepsTheLogBeingWritten()
    {
        var old = Write("FIRST_DS_20261216_183034.wpilog");
        var current = Write("FIRST_DS_20261216_184030.wpilog", true);
        var entries = (await _manager.ConnectAndListAsync([LogSource.DriverStation], Ct)).Entries;

        var results = await _manager.DeleteManyAsync(entries, ct: Ct);

        Assert.Contains("still writing", results[0].Error);
        Assert.Null(results[1].Error);
        Assert.True(File.Exists(current));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void Default_DoesNotIncludeTheDriverStation()
    {
        Assert.Equal(Enum.GetValues<LogSource>().Except([LogSource.DriverStation]), LogSources.Default);
    }
}
