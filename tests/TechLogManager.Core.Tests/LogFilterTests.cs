namespace TechLogManager.Core.Tests;

public class LogFilterTests
{
    private static readonly LogEntry[] Entries =
    [
        Entry("none", null),
        Entry("bcvi-q15", new MatchInfo("BCVI", MatchType.Qualification, 15)),
        Entry("bcvi-e15", new MatchInfo("BCVI", MatchType.Elimination, 15)),
        Entry("paca-q15", new MatchInfo("PACA", MatchType.Qualification, 15)),
        Entry("paca-q1", new MatchInfo("PACA", MatchType.Qualification, 1))
    ];

    private static LogEntry Entry(string name, MatchInfo? match)
    {
        return new LogEntry(LogSource.Wpilog, name, name, null, null, match);
    }

    [Theory]
    [InlineData(false, null, null, "none bcvi-q15 bcvi-e15 paca-q15 paca-q1")]
    [InlineData(true, null, null, "bcvi-q15 bcvi-e15 paca-q15 paca-q1")]
    [InlineData(false, "bcvi", null, "bcvi-q15 bcvi-e15")]
    [InlineData(false, null, "Q15", "bcvi-q15 paca-q15")]
    [InlineData(false, null, "bcvi_q15", "bcvi-q15")]
    [InlineData(false, "PACA", "q15", "paca-q15")]
    [InlineData(false, "PACA", "PACA_Q1", "paca-q1")]
    [InlineData(false, "NOPE", null, "")]
    public void Includes(bool matchesOnly, string? eventName, string? match, string expected)
    {
        var filter = LogFilter.Create(matchesOnly, eventName, match);
        Assert.Equal(expected, string.Join(' ', Entries.Where(filter.Includes).Select(e => e.Name)));
    }

    [Theory]
    [InlineData(null, MatchType.Qualification, "bcvi-q15 paca-q15 paca-q1")]
    [InlineData("BCVI", MatchType.Elimination, "bcvi-e15")]
    [InlineData(null, MatchType.Practice, "")]
    public void Includes_Type(string? eventName, MatchType type, string expected)
    {
        var filter = LogFilter.Create(eventName: eventName, type: type);
        Assert.Equal(expected, string.Join(' ', Entries.Where(filter.Includes).Select(e => e.Name)));
    }

    [Theory]
    [InlineData(null, "15")]
    [InlineData(null, "Q")]
    [InlineData(null, "BCVI")]
    [InlineData("PACA", "BCVI_Q15")]
    public void Create_InvalidMatch_Throws(string? eventName, string match)
    {
        Assert.Throws<ArgumentException>(() => LogFilter.Create(eventName: eventName, match: match));
    }
}
