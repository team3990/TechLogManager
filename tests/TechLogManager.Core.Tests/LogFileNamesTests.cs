using System.Globalization;

namespace TechLogManager.Core.Tests;

public class LogFileNamesTests
{
    // The sample hoot logs were recorded in Quebec
    private static readonly TimeZoneInfo RobotTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Toronto");

    // Expected values were checked against the "systemTime" entry inside each sample log
    [Theory]
    [InlineData("WPILIB_20261001_220632.wpilog", "2026-10-01T22:06:32Z")]
    [InlineData("WPILIB_20261002_001852.wpilog", "2026-10-02T00:18:52Z")]
    [InlineData("WPILIB_20261005_183841.wpilog", "2026-10-05T18:38:41Z")]
    [InlineData("WPILIB_20261005_184314.wpilog", "2026-10-05T18:43:14Z")]
    [InlineData("FRC_20240314_153000.wpilog", "2024-03-14T15:30:00Z")] // before 2027
    public void Wpilog_DateIsUtc(string name, string expected)
    {
        Assert.True(LogFileNames.TryParseWpilog(name, out var date, out var match));
        Assert.Equal(DateTimeOffset.Parse(expected), date);
        Assert.Equal(TimeSpan.Zero, date.Offset);
        Assert.Null(match);
    }

    [Theory]
    [InlineData("WPILIB_20270314_153000_QCMO_Q12.wpilog", "QCMO", MatchType.Qualification, 12)]
    [InlineData("FRC_20270314_153000_BCVI_Q15.wpilog", "BCVI", MatchType.Qualification, 15)]
    [InlineData("WPILIB_20270314_153000_ONHAM1_E4.wpilog", "ONHAM1", MatchType.Elimination, 4)]
    [InlineData("WPILIB_20270314_153000_QCMO_P3.wpilog", "QCMO", MatchType.Practice, 3)]
    [InlineData("WPILIB_20270314_153000_my_event_E7.wpilog", "my_event", MatchType.Elimination, 7)]
    public void Wpilog_MatchInfo(string name, string eventName, MatchType type, int number)
    {
        Assert.True(LogFileNames.TryParseWpilog(name, out var date, out var match));
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 15, 30, 0, TimeSpan.Zero), date);
        Assert.Equal(new MatchInfo(eventName, type, number), match);
    }

    [Theory]
    [InlineData("WPILIB_TBD_a1b2c3d4.wpilog")]
    [InlineData("WPILIB_20261001_220632.hoot")]
    [InlineData("akit_24-03-14_15-30-00.wpilog")]
    public void Wpilog_InvalidNames(string name)
    {
        Assert.False(LogFileNames.TryParseWpilog(name, out _, out _));
    }

    [Theory]
    [InlineData("FIRST_DS_20261031_181312.wpilog", null)] // the only real format we have
    [InlineData("FIRST_DS_FMS_ONHAM1_Q_27(0)_20261031_181312.wpilog", "ONHAM1 Qualification 27")]
    [InlineData("FIRST_DS_20261031_181312_FMS_ONHAM1_Q_27(0).wpilog", "ONHAM1 Qualification 27")]
    [InlineData("FIRST_DS_20261031_181312_FMS_ONHAM1_Q_27.wpilog", "ONHAM1 Qualification 27")]
    [InlineData("FIRST_DS_20261031_181312_FMS_ONHAM1_Q27.wpilog", "ONHAM1 Qualification 27")]
    [InlineData("FIRST_DS_20261031_181312_FMS_ONHAM1_2_27(1).wpilog", "ONHAM1 Qualification 27")]
    [InlineData("FIRST_DS_20261031_181312_FMS_ONHAM1_Practice_3(0).wpilog", "ONHAM1 Practice 3")]
    [InlineData("FIRST_DS_20261031_181312_FMS_my_event_Playoff_4(0).wpilog", "my_event Elimination 4")]
    [InlineData("FIRST_DS_20261031_181312_FMS_ONHAM1_Test_1(0).wpilog", null)]
    [InlineData("FIRST_DS_20261031_181312_FMS__0_0(0).wpilog", null)]
    [InlineData("FIRST_DS_TIMED_ONHAM1_Q_27(0)_20261031_181312.wpilog", null)] // without FMS
    [InlineData("FIRST_DS_20261031_181312_TIMED_ONHAM1_Q27.wpilog", null)]
    public void DriverStation(string name, string? expected)
    {
        Assert.True(LogFileNames.TryParseDriverStation(name, out var date, out var match));
        Assert.Equal(new DateTimeOffset(2026, 10, 31, 18, 13, 12, TimeSpan.Zero), date);
        Assert.Equal(expected, match == null ? null : $"{match.Event} {match.Type} {match.Number}");
        Assert.Equal(match, LogFileNames.FindMatch(name)); // for "tlm crop quals"
    }

    [Theory]
    [InlineData("WPILIB_20261001_220632.wpilog")]
    [InlineData("FIRST_DS_20269999_220632.wpilog")]
    [InlineData("FIRST_DS_20261001_220632.hoot")]
    public void DriverStation_InvalidNames(string name)
    {
        Assert.False(LogFileNames.TryParseDriverStation(name, out _, out _));
    }

    [Fact]
    public void Wpilog_Temporary()
    {
        Assert.True(LogFileNames.IsTemporaryWpilog("WPILIB_TBD_a1b2c3d4.wpilog"));
        Assert.True(LogFileNames.IsTemporaryWpilog("FRC_TBD_a1b2c3d4.wpilog"));
        Assert.False(LogFileNames.IsTemporaryWpilog("WPILIB_20261001_220632.wpilog"));
    }

    [Theory]
    [InlineData("/BCVI_Q15_2026-03-06_14-33-03/BCVI_Q15_rio_2026-03-06_14-33-08.hoot", "BCVI", 15)]
    [InlineData("/BCVI_Q15_2026-03-06_14-33-03/2026-03-06_14-33-08.hoot", "BCVI", 15)] // folder only
    [InlineData("/2027-03-06_14-33-03/BCVI_Q15_2027-03-06_14-33-08.hoot", "BCVI", 15)] // 2027: match before the date
    [InlineData("/2027-03-06_14-33-03/2027-03-06_14-33-08_BCVI_Q15.hoot", "BCVI", 15)] // or after it
    [InlineData("/BCVI_Q15/BCVI_Q16.hoot", "BCVI", 16)] // the file name wins
    [InlineData("/2026-03-06/BCVI-Q15.hoot", "BCVI", 15)]
    [InlineData("rec_ONHAM1_Q27", "ONHAM1", 27)]
    public void FindMatch_InFileOrFolderName(string path, string eventName, int number)
    {
        Assert.Equal(new MatchInfo(eventName, MatchType.Qualification, number), LogFileNames.FindMatch(path));
    }

    [Theory]
    [InlineData("/2026-10-06_19-08-18/2026-10-06_19-08-23.hoot")]
    [InlineData("/WPILIB_20261005_183841.wpilog")]
    [InlineData("/20261005_Q15.hoot")] // a date is not an event
    [InlineData("/BCVI_Q15b.hoot")]
    [InlineData("/BCVI_Q.hoot")]
    [InlineData("/test_P1.hoot")]
    [InlineData("/vancouver-quals.wpilog")]
    public void FindMatch_None(string path)
    {
        Assert.Null(LogFileNames.FindMatch(path));
    }

    // Expected values come from the UTC timestamp in each sample file's header
    [Theory]
    [InlineData("2026-10-06_19-08-23.hoot", "2026-10-06T23:08:23Z")]
    [InlineData("2026-10-06_19-14-59.hoot", "2026-10-06T23:14:59Z")]
    [InlineData("2026-10-07_13-18-45.hoot", "2026-10-07T17:18:45Z")]
    [InlineData("2026-10-07_13-19-42.hoot", "2026-10-07T17:19:42Z")]
    [InlineData("2027-01-15_10-00-00.hoot", "2027-01-15T15:00:00Z")] // winter: UTC-5
    [InlineData("BCVI_Q15_rio_2027-01-15_10-00-00.hoot", "2027-01-15T15:00:00Z")]
    [InlineData("BCVI_Q15_2027-01-15_10-00-00.hoot", "2027-01-15T15:00:00Z")]
    [InlineData("2027-01-15_10-00-00_BCVI_Q15.hoot", "2027-01-15T15:00:00Z")]
    public void Hoot_DateIsRobotLocalTime(string name, string expected)
    {
        Assert.True(LogFileNames.TryParseHoot(name, out var date, RobotTimeZone));
        Assert.Equal(DateTimeOffset.Parse(expected), date);
    }

    [Theory]
    [InlineData("2026-11-18_21-14-42.hoot", "2026-11-18T21:14:54Z", "2026-11-18T21:14:42Z")] // UTC, real example
    [InlineData("2026-10-24_18-55-59.hoot", "2026-10-24T19:21:58Z", "2026-10-24T18:55:59Z")] // UTC, real example
    [InlineData("2026-12-15_16-24-08.hoot", "2026-12-15T21:40:29Z", "2026-12-15T21:24:08Z")] // local time
    [InlineData("2026-12-15_16-24-08.hoot", "2026-12-15T21:24:07Z", "2026-12-15T21:24:08Z")] // local time, empty log
    [InlineData("2026-12-15_16-24-08.hoot", "2020-01-01T00:00:00Z", "2026-12-15T21:24:08Z")] // wrong modification time
    public void Hoot_DateIsUtcWhenModifiedBeforeLocalTime(string name, string modified, string expected)
    {
        Assert.True(LogFileNames.TryParseHoot(name, out var date, RobotTimeZone,
            DateTimeOffset.Parse(modified, CultureInfo.InvariantCulture)));
        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), date);
    }

    [Theory]
    [InlineData("2026-10-06_19-08-18")]
    [InlineData("2026-10-06_19-08-23.wpilog")]
    [InlineData("2026-13-06_19-08-23.hoot")]
    public void Hoot_InvalidNames(string name)
    {
        Assert.False(LogFileNames.TryParseHoot(name, out _, RobotTimeZone));
    }

    /// <summary>
    /// Checks every hoot file in logsSample/ (if present, it is not committed): the date parsed from the name
    /// must match the UTC Unix time stored at offset 0x48 of the header.
    /// </summary>
    [Fact]
    public void Hoot_SampleFilesMatchHeader()
    {
        var samples = FindSamplesDirectory();
        if (samples == null) return;

        var files = Directory.GetFiles(samples, "*.hoot", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            var header = new byte[0x4C];
            stream.ReadExactly(header);
            var headerDate = DateTimeOffset.FromUnixTimeSeconds(BitConverter.ToUInt32(header, 0x48));

            Assert.True(LogFileNames.TryParseHoot(Path.GetFileName(file), out var date, RobotTimeZone));
            Assert.Equal(headerDate, date);
        }
    }

    private static string? FindSamplesDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var samples = Path.Combine(dir.FullName, "logsSample");
            if (Directory.Exists(samples)) return samples;
        }

        return null;
    }
}
