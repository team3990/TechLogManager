using Xunit;

namespace TechLogManager.Core.Tests;

public sealed class SettingsManagerTests
{
    [Theory]
    [InlineData("BCVI quals", true)]
    [InlineData("2026-12-16-16h33", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("..", false)] // would be outside of the logs repo location
    [InlineData("test.zip", false)]
    [InlineData("a/b", false)]
    public void IsValidFolderName_OnlyAcceptsASingleFolder(string name, bool expected)
    {
        Assert.Equal(expected, SettingsManager.IsValidFolderName(name));
    }

    [Fact]
    public void NewFolderName_IsValid()
    {
        Assert.True(SettingsManager.IsValidFolderName(SettingsManager.NewFolderName()));
    }
}
