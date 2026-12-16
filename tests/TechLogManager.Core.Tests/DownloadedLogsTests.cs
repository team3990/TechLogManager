using System.IO.Compression;

namespace TechLogManager.Core.Tests;

public sealed class DownloadedLogsTests : IDisposable
{
    private const string Match = "WPILIB_20261031_181312_ONHAM1_Q27.wpilog";
    private readonly string _root = Directory.CreateTempSubdirectory("tlm-tests").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    private void Write(string path, string content = "log")
    {
        var fullPath = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    /// <summary>Two folders of downloads, the second one also has the match again.</summary>
    private void WriteDownloads()
    {
        Write($"2026-10-31-14h00/wpilog/{Match}");
        Write("2026-10-31-14h00/limelight/limelight-front/rec_ONHAM1_Q27/video.avi");
        Write("2026-10-31-14h00/limelight/limelight-front/rec_ONHAM1_Q27/manifest.jsonl");
        Write("2026-10-31-14h00/limelight/limelight-front/interrupted/video.avi.part");
        Write($"2026-10-31-18h00/wpilog/{Match}");
        Write("2026-10-31-18h00/hoot/2026-10-30_19-08-23.hoot");
        Write("2026-10-31-18h00/driverstation/FIRST_DS_20261029_183034.wpilog");
        Write("2026-10-31-18h00/wpilog/WPILIB_20261028_000000.wpilog.part");
        Write("notes.txt");
        Write(".git/wpilog/WPILIB_20200101_000000.wpilog");
    }

    [Fact]
    public void Find_SeveralDownloads_NewestFirstWithoutDuplicates()
    {
        WriteDownloads();

        var logs = DownloadedLogs.Find(_root);

        Assert.Equal(
        [
            (LogSource.Wpilog, Match), (LogSource.Hoot, "2026-10-30_19-08-23.hoot"),
            (LogSource.DriverStation, "FIRST_DS_20261029_183034.wpilog"),
            (LogSource.Limelight, "limelight-front_rec_ONHAM1_Q27")
        ], logs.Select(l => (l.Source, l.Name)));
        var match = new MatchInfo("ONHAM1", MatchType.Qualification, 27);
        Assert.Equal([match, null, null, match], logs.Select(l => l.Match));
        Assert.Equal(6, logs[3].Size);
    }

    [Fact]
    public async Task Zip_IsOrganizedLikeTheDownloads()
    {
        WriteDownloads();
        Write("other/wpilog/" + Match, "same name, other content");
        var zipPath = Path.Combine(_root, "logs.zip");
        File.WriteAllText(zipPath, "replaced");

        await DownloadedLogs.ZipAsync(DownloadedLogs.Find(_root), zipPath, ct: Ct);

        await using var zip = await ZipFile.OpenReadAsync(zipPath, Ct);
        Assert.Equal(
        [
            "driverstation/FIRST_DS_20261029_183034.wpilog",
            "hoot/2026-10-30_19-08-23.hoot",
            "limelight/limelight-front/rec_ONHAM1_Q27/manifest.jsonl",
            "limelight/limelight-front/rec_ONHAM1_Q27/video.avi",
            $"wpilog/{Match}",
            "wpilog/WPILIB_20261031_181312_ONHAM1_Q27_2.wpilog"
        ], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using var reader = new StreamReader(zip.GetEntry("wpilog/WPILIB_20261031_181312_ONHAM1_Q27_2.wpilog")!.Open());
        Assert.Equal("same name, other content", reader.ReadToEnd());
    }

    [Fact]
    public async Task Zip_MissingLog_LeavesNoFile()
    {
        var zipPath = Path.Combine(_root, "logs.zip");
        var missing = new LogEntry(LogSource.Wpilog, Match, Path.Combine(_root, Match), null, 3);
        await Assert.ThrowsAsync<FileNotFoundException>(() => DownloadedLogs.ZipAsync([missing], zipPath, ct: Ct));
        Assert.Empty(Directory.GetFiles(_root));
    }
}
