namespace TechLogManager.Core.Tests;

public class LogSelectionTests
{
    private static readonly MatchInfo Match = new("QCMO", MatchType.Qualification, 12);

    private static readonly LogEntry[] Entries =
    [
        Entry("a.wpilog"), Entry("b.wpilog", Match), Entry("c.hoot"), Entry("d.wpilog", Match)
    ];

    private static LogEntry Entry(string name, MatchInfo? match = null)
    {
        return new LogEntry(LogSource.Wpilog, name, $"/logs/{name}", null, null, match);
    }

    [Fact]
    public void Select_WithoutFilter_ReturnsEverything()
    {
        Assert.Equal(Entries, LogSelection.Select(Entries));
        Assert.Equal(Entries, LogSelection.Select(Entries, []));
    }

    [Fact]
    public void Select_AppliesLatestAfterMatches()
    {
        var selected = LogSelection.Select(Entries, filter: LogFilter.Create(true), latest: 1);
        Assert.Equal(["b.wpilog"], selected.Select(e => e.Name));
    }

    [Fact]
    public void Select_ByName_IgnoresCaseAndDuplicates()
    {
        var selected = LogSelection.Select(Entries, ["C.hoot", "a.wpilog", "c.hoot"]);
        Assert.Equal(["c.hoot", "a.wpilog"], selected.Select(e => e.Name));
    }

    [Fact]
    public void Select_UnknownName_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => LogSelection.Select(Entries, ["a.wpilog", "x.wpilog"]));
        Assert.Equal("Log(s) not found: x.wpilog", ex.Message);
    }
}
