namespace TechLogManager;

/// <summary>A log on the robot, on one of its Limelights, or written on this computer by the Driver Station.</summary>
/// <param name="Source">Which kind of log this is.</param>
/// <param name="Name">Unique display name (file name, or "{limelight}_{recording}" for Limelight).</param>
/// <param name="RemotePath">Full SFTP path for robot logs, recording name for Limelight, path on this computer for the Driver Station.</param>
/// <param name="Date">When the log was started, if it could be determined.</param>
/// <param name="Size">Size in bytes, if known.</param>
/// <param name="Match">Match info found in the file or folder name, if the log was recorded on the FMS.</param>
/// <param name="Device">Limelight host name (Limelight only).</param>
public sealed record LogEntry(
    LogSource Source,
    string Name,
    string RemotePath,
    DateTimeOffset? Date,
    long? Size,
    MatchInfo? Match = null,
    string? Device = null);

public enum LogSource
{
    Wpilog,
    Hoot,
    Limelight,
    DriverStation
}

public static class LogSources
{
    /// <summary>
    /// What is listed when no source is chosen. The Driver Station logs have to be asked for: there are many small ones.
    /// </summary>
    public static readonly IReadOnlyList<LogSource> Default = [LogSource.Wpilog, LogSource.Hoot, LogSource.Limelight];

    /// <summary>The logs are on this computer, the robot is not needed.</summary>
    public static bool IsLocal(this LogSource source)
    {
        return source == LogSource.DriverStation;
    }
}

public enum MatchType
{
    Practice,
    Qualification,
    Elimination
}

public sealed record MatchInfo(string Event, MatchType Type, int Number);
