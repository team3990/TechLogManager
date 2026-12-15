namespace TechLogManager.Core.Tests;

public class LogManagerTests
{
    private static LogEntry Entry(string name, string directory)
    {
        return new LogEntry(LogSource.Wpilog, name, $"{directory}/{name}", null, null);
    }

    [Fact]
    public void MakeNamesUnique_RenamesOnlyDuplicates()
    {
        var entries = LogManager.MakeNamesUnique([
            Entry("a.wpilog", "/home/systemcore/logs"),
            Entry("b.wpilog", "/home/systemcore/logs"),
            Entry("a.wpilog", "/U/logs"),
            Entry("A.wpilog", "/U/logs/sub") // same file as a.wpilog on Windows
        ]);

        Assert.Equal(["a.wpilog", "b.wpilog", "a_2.wpilog", "A_3.wpilog"], entries.Select(e => e.Name));
        Assert.Equal("/U/logs/a.wpilog", entries[2].RemotePath);
    }
}
