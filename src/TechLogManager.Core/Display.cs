using System.Globalization;

namespace TechLogManager;

/// <summary>
/// Dates and numbers shown to people, the same on every computer: 2026-12-31 and 12 345,6. The settings of the OS are
/// ignored on purpose. Not for JSON, file names or anything that a program reads.
/// </summary>
public static class Display
{
    private static readonly CultureInfo Culture = CreateCulture();

    private static CultureInfo CreateCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = " ";
        return CultureInfo.ReadOnly(culture);
    }

    /// <summary>In the time zone of this computer, e.g. "2026-12-31 18:05:09".</summary>
    public static string Date(DateTimeOffset date)
    {
        return date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Culture);
    }

    /// <summary>E.g. "12 345".</summary>
    public static string Number(long number)
    {
        return number.ToString("N0", Culture);
    }

    /// <summary>E.g. "1 234,5 MB".</summary>
    public static string Size(long bytes)
    {
        return (bytes / 1024.0 / 1024.0).ToString("N1", Culture) + " MB";
    }
}
