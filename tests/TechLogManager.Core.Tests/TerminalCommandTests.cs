using Xunit;

namespace TechLogManager.Core.Tests;

public sealed class TerminalCommandTests : IDisposable
{
    private const string App = @"C:\Users\a\AppData\Local\TechLogManager\current\";
    private readonly string _home = Directory.CreateTempSubdirectory("tlm-tests-").FullName;

    private string LinkPath => Path.Combine(_home, ".local", "bin", "tlm");

    public void Dispose()
    {
        Directory.Delete(_home, true);
    }

    [Theory]
    [InlineData("", @"C:\Users\a\AppData\Local\TechLogManager\current")]
    [InlineData(@"%USERPROFILE%\bin", @"%USERPROFILE%\bin;C:\Users\a\AppData\Local\TechLogManager\current")]
    [InlineData(@"C:\x;", @"C:\x;C:\Users\a\AppData\Local\TechLogManager\current")]
    [InlineData(@"c:\users\a\appdata\local\techlogmanager\CURRENT;C:\x", @"c:\users\a\appdata\local\techlogmanager\CURRENT;C:\x")]
    public void AddDirectory_KeepsTheRestAndAddsOnce(string path, string expected)
    {
        Assert.Equal(expected, TerminalCommand.AddDirectory(path, App));
    }

    [Theory]
    [InlineData(@"%USERPROFILE%\bin;C:\Users\a\AppData\Local\TechLogManager\current;C:\x;", @"%USERPROFILE%\bin;C:\x;")]
    [InlineData(@"C:\x;;C:\y", @"C:\x;;C:\y")]
    [InlineData("", "")]
    public void RemoveDirectory_OnlyRemovesTheApp(string path, string expected)
    {
        Assert.Equal(expected, TerminalCommand.RemoveDirectory(path, App));
    }

    [Fact]
    public void CreateLink_CreatesThenFollowsTheApp()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need administrator rights");

        Assert.True(TerminalCommand.CreateLink(LinkPath, "/old/TechLogManager.AppImage", _ => { }));
        Assert.False(TerminalCommand.CreateLink(LinkPath, "/old/TechLogManager.AppImage", _ => { }));
        Assert.False(TerminalCommand.CreateLink(LinkPath, "/new/TechLogManager.AppImage", _ => { }));

        Assert.Equal("/new/TechLogManager.AppImage", new FileInfo(LinkPath).LinkTarget);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/somewhere/else/tlm")]
    public void CreateLink_NeverReplacesSomethingElse(string? otherTarget)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need administrator rights");
        Directory.CreateDirectory(Path.GetDirectoryName(LinkPath)!);
        if (otherTarget == null) File.WriteAllText(LinkPath, "mine");
        else File.CreateSymbolicLink(LinkPath, otherTarget);

        Assert.False(TerminalCommand.CreateLink(LinkPath, "/new/TechLogManager.AppImage", _ => { }));

        Assert.Equal(otherTarget, new FileInfo(LinkPath).LinkTarget);
    }
}
