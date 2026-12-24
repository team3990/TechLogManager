using System.Globalization;
using System.Text.RegularExpressions;

namespace TechLogManager;

/// <summary>Parses dates and match info out of log file and folder names.</summary>
public static partial class LogFileNames
{
    // WPILib logs that have not been renamed yet (DS never connected, or still recording)
    [GeneratedRegex("^(?:WPILIB|FRC)_TBD_")]
    private static partial Regex TemporaryWpilogRegex();

    // WPILib DataLogManager: WPILIB_yyyyMMdd_HHmmss.wpilog or WPILIB_yyyyMMdd_HHmmss_{event}_{P|Q|E}{match}.wpilog (UTC)
    // The prefix was FRC before 2027
    [GeneratedRegex(@"^(?:WPILIB|FRC)_(?<date>\d{8}_\d{6})(?:_(?<event>.+)_(?<type>[PQE])(?<num>\d{1,4}))?\.wpilog$")]
    private static partial Regex WpilogRegex();

    // 2027 Driver Station: FIRST_DS_yyyyMMdd_HHmmss.wpilog (UTC). During a match, {FMS|TIMED}_{event}_{type}_{num}({replay})
    // is before the date, or after it in newer versions. The replay number may be missing. TIMED is a practice match
    // without FMS.
    [GeneratedRegex(@"^FIRST_DS_(?:(?<date>\d{8}_\d{6})(?:_(?<kind>FMS|TIMED)_(?<match>.*))?|(?<kind>FMS|TIMED)_(?<match>.*)_(?<date>\d{8}_\d{6}))\.wpilog$")]
    private static partial Regex DriverStationRegex();

    // The format of the type is not documented: accept a letter, a word or the number of the WPILib enum
    [GeneratedRegex(@"^(?<event>.+)_(?:(?<type>[A-Za-z]+)_?|(?<type>\d)_)(?<num>\d{1,4})(?:\(\d+\))?$")]
    private static partial Regex DriverStationMatchRegex();

    // CTRE: yyyy-MM-dd_HH-mm-ss.hoot (robot local time), with {event}_{P|Q|E}{match} before or after the date
    // during a match
    [GeneratedRegex(@"(?<!\d)(?<date>\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})(?!\d).*\.hoot$")]
    private static partial Regex HootRegex();

    // {event}_{P|Q|E}{match} anywhere in a name. FMS event codes are upper case and have at least one letter (so a date
    // is not an event), which avoids most false positives such as "test_P1".
    [GeneratedRegex("(?<![A-Za-z0-9])(?<event>[A-Z0-9]*[A-Z][A-Z0-9]*)[_-](?<type>[PQE])(?<num>[0-9]{1,4})(?![A-Za-z0-9])")]
    private static partial Regex MatchInNameRegex();

    // Typed by the user: Q15 or BCVI_Q15
    [GeneratedRegex("^(?:(?<event>.+)[_ -])?(?<type>[PQE])(?<num>[0-9]{1,4})$", RegexOptions.IgnoreCase)]
    private static partial Regex MatchRegex();

    /// <summary>Creates the entry of a .wpilog or .hoot file, with the date and the match found in its name.</summary>
    /// <param name="matchPath">Where to look for the match, see <see cref="FindMatch"/>.</param>
    /// <param name="lastWriteTimeUtc">Used when the name has no date in it, or to check the date of a hoot log.</param>
    internal static LogEntry CreateEntry(LogSource source, string name, string path, string matchPath,
        DateTime lastWriteTimeUtc, long size)
    {
        DateTimeOffset date = default;
        MatchInfo? match = null;
        var modified = new DateTimeOffset(lastWriteTimeUtc, TimeSpan.Zero);
        var hasDate = source switch
        {
            LogSource.Wpilog => TryParseWpilog(name, out date, out match),
            LogSource.Hoot => TryParseHoot(name, out date, modified: modified),
            LogSource.DriverStation => TryParseDriverStation(name, out date, out match),
            _ => false
        };
        if (!hasDate) date = modified;

        return new LogEntry(source, name, path, date.ToUniversalTime(), size, match ?? FindMatch(matchPath));
    }

    public static bool IsTemporaryWpilog(string fileName)
    {
        return TemporaryWpilogRegex().IsMatch(fileName);
    }

    /// <summary>Parses a WPILib log name. The date in the name is UTC.</summary>
    public static bool TryParseWpilog(string fileName, out DateTimeOffset date, out MatchInfo? match)
    {
        date = default;
        match = null;

        var m = WpilogRegex().Match(fileName);
        if (!m.Success) return false;

        if (!DateTime.TryParseExact(m.Groups["date"].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return false;
        date = new DateTimeOffset(utc, TimeSpan.Zero);

        if (m.Groups["event"].Success)
            match = new MatchInfo(m.Groups["event"].Value, ParseType(m), ParseNumber(m));

        return true;
    }

    /// <summary>
    /// Parses a log name of the 2027 Driver Station. The date in the name is UTC. There is only a match if the FMS was
    /// connected.
    /// </summary>
    public static bool TryParseDriverStation(string fileName, out DateTimeOffset date, out MatchInfo? match)
    {
        match = null;
        var m = DriverStationRegex().Match(fileName);
        if (!DateTimeOffset.TryParseExact(m.Groups["date"].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out date))
            return false;

        if (m.Groups["kind"].Value != "FMS") return true;
        var matchInfo = DriverStationMatchRegex().Match(m.Groups["match"].Value);
        if (matchInfo.Success && ParseDriverStationType(matchInfo.Groups["type"].Value) is { } type)
            match = new MatchInfo(matchInfo.Groups["event"].Value, type, ParseNumber(matchInfo));
        return true;
    }

    private static MatchType? ParseDriverStationType(string type)
    {
        return type.ToUpperInvariant() switch
        {
            "1" or "P" or "PRACTICE" => MatchType.Practice,
            "2" or "Q" or "QUAL" or "QUALIFICATION" => MatchType.Qualification,
            "3" or "E" or "ELIM" or "ELIMINATION" or "PLAYOFF" => MatchType.Elimination,
            _ => null // none or test
        };
    }

    /// <summary>
    /// Looks for "{event}_{P|Q|E}{match}" (e.g. BCVI_Q15) in the file name, then in the folders that contain it, from the
    /// closest one.
    /// </summary>
    /// <param name="path">Path with '/' separators, relative to the folder of the logs.</param>
    public static MatchInfo? FindMatch(string path)
    {
        foreach (var name in path.Split('/').Reverse())
        {
            if (TryParseDriverStation(name, out _, out var match)) return match;

            var m = MatchInNameRegex().Match(name);
            if (m.Success) return new MatchInfo(m.Groups["event"].Value, ParseType(m), ParseNumber(m));
        }

        return null;
    }

    /// <summary>Parses a match typed by the user: "Q15" (no event) or "BCVI_Q15". The case is ignored.</summary>
    public static bool TryParseMatch(string text, out string? eventName, out MatchType type, out int number)
    {
        var m = MatchRegex().Match(text);
        eventName = m.Groups["event"].Success ? m.Groups["event"].Value : null;
        type = m.Success ? ParseType(m) : default;
        number = m.Success ? ParseNumber(m) : 0;
        return m.Success;
    }

    private static MatchType ParseType(Match m)
    {
        return m.Groups["type"].Value.ToUpperInvariant() switch
        {
            "P" => MatchType.Practice,
            "Q" => MatchType.Qualification,
            _ => MatchType.Elimination
        };
    }

    private static int ParseNumber(Match m)
    {
        return int.Parse(m.Groups["num"].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Parses a hoot log name. The date in the name is the robot's local time, so it is interpreted
    /// in <paramref name="robotTimeZone"/> (defaults to this computer's time zone).
    /// </summary>
    public static bool TryParseHoot(string fileName, out DateTimeOffset date, TimeZoneInfo? robotTimeZone = null,
        DateTimeOffset? modified = null)
    {
        date = default;

        var m = HootRegex().Match(fileName);
        if (!m.Success) return false;

        if (!DateTime.TryParseExact(m.Groups["date"].Value, "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local))
            return false;

        var tz = robotTimeZone ?? TimeZoneInfo.Local;
        date = new DateTimeOffset(local, tz.GetUtcOffset(local));

        // CTRE sometimes writes the UTC time instead (3 of the 144 logs of a real Systemcore). In America, the log would
        // then be modified before it starts.
        var utc = new DateTimeOffset(local, TimeSpan.Zero);
        if (modified?.AddMinutes(1) is { } latest && date > latest && utc <= latest) date = utc;
        return true;
    }
}
