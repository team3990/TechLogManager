using System.Diagnostics;
using Xunit;

namespace TechLogManager.Core.Tests;

/// <summary>Runs the script that deletes logs with the shell of this computer, in a temporary folder.</summary>
public sealed class RobotCommandsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("tlm-tests-").FullName;

    public void Dispose()
    {
        Directory.Delete(_directory, true);
    }

    private string CreateFile(params string[] path)
    {
        var file = Path.Combine([_directory, ..path]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x");
        return file;
    }

    private async Task<Dictionary<string, string>> DeleteAsync(List<string> files, params string[] directories)
    {
        using var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", RobotCommands.DeleteScript(files, directories)])
        {
            WorkingDirectory = _directory, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        return RobotCommands.ParseDeleteOutput(files, output, await error);
    }

    [Fact]
    public async Task Delete_OnlyDeletesTheGivenFiles_WhateverTheirNames()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs sh");
        var files = new List<string>
        {
            CreateFile("*.wpilog"), CreateFile("it's.wpilog"), CreateFile("$(touch created).wpilog"),
            CreateFile("a b; rm c.wpilog"), CreateFile("\"quoted\" `x` \\.wpilog")
        };
        var kept = new[] { CreateFile("kept.wpilog"), CreateFile("c.wpilog"), CreateFile("a") };

        Assert.Empty(await DeleteAsync(files));

        Assert.Equal(kept.Order(), Directory.GetFileSystemEntries(_directory).Order());
    }

    [Fact]
    public async Task Delete_OnlyDeletesEmptyDirectories()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs sh");
        var first = CreateFile("session1", "a.hoot");
        var second = CreateFile("session2", "b.hoot");
        var other = CreateFile("session2", "other.txt");

        Assert.Empty(await DeleteAsync([first, second], Path.Combine(_directory, "session1"),
            Path.Combine(_directory, "session2")));

        Assert.False(Directory.Exists(Path.Combine(_directory, "session1")));
        Assert.False(File.Exists(second));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task Delete_ReportsTheFilesThatAreStillThere()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs sh");
        var deleted = CreateFile("a.wpilog");
        var directory = Directory.CreateDirectory(Path.Combine(_directory, "b.wpilog")).FullName; // rm refuses it

        var errors = await DeleteAsync([deleted, directory]);

        Assert.False(File.Exists(deleted));
        Assert.Equal([directory], errors.Keys);
        Assert.Contains("b.wpilog", errors[directory]);
    }

    [Fact]
    public void ParseDeleteOutput_Interrupted_NothingIsConfirmed()
    {
        Assert.Equal(["/a", "/b"], RobotCommands.ParseDeleteOutput(["/a", "/b"], "", "sh: not allowed").Keys);
    }

    [Theory]
    [InlineData(LogSource.Hoot, "/home/systemcore/logs/session/a.hoot", "/home/systemcore/logs/session")]
    [InlineData(LogSource.Hoot, "/home/systemcore/logs/a.hoot", null)]
    [InlineData(LogSource.Hoot, "/U/logs/a.hoot", null)]
    [InlineData(LogSource.Wpilog, "/home/systemcore/logs/folder/a.wpilog", null)]
    public void SessionDirectory_IsNeverTheLogFolder(LogSource source, string path, string? expected)
    {
        Assert.Equal(expected, RobotLogs.SessionDirectory(new LogEntry(source, "a", path, null, 1, null)));
    }

    [Fact]
    public async Task ForEach_RunsEverythingWithLimitedConcurrency()
    {
        int running = 0, most = 0, done = 0;
        await LogManager.ForEachAsync(Enumerable.Range(0, 20), 3, async _ =>
        {
            var now = Interlocked.Increment(ref running);
            lock (_directory) most = Math.Max(most, now);
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Interlocked.Decrement(ref running);
            Interlocked.Increment(ref done);
        });

        Assert.Equal((20, 3), (done, most));
    }
}
