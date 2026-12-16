using System.Globalization;
using Xunit;

namespace TechLogManager.Core.Tests;

public sealed class DisplayTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("fr-CA")]
    [InlineData("de-DE")] // dots in large numbers
    [InlineData("th-TH")] // another calendar
    [InlineData("ar-SA")]
    [InlineData("")]
    public void Format_DoesNotDependOnTheOs(string culture)
    {
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        var date = new DateTime(2026, 3, 9, 18, 5, 7, DateTimeKind.Local);

        Assert.Equal("2026-03-09 18:05:07", Display.Date(new DateTimeOffset(date)));
        Assert.Equal("1 234 567", Display.Number(1234567));
        Assert.Equal("999", Display.Number(999));
        Assert.Equal("0,5 MB", Display.Size(512 * 1024));
        Assert.Equal("12 345,5 MB", Display.Size(12345L * 1024 * 1024 + 512 * 1024));
        Assert.Matches(@"^20\d\d-\d\d-\d\d-\d\dh\d\d$", SettingsManager.NewFolderName());
    }
}
