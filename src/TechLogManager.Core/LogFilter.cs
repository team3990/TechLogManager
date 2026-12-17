namespace TechLogManager;

/// <summary>Match filter of a selection, the same for the CLI and the MCP server. Every condition must be met.</summary>
public sealed record LogFilter
{
    private LogFilter()
    {
    }

    private bool MatchesOnly { get; init; }
    private string? Event { get; init; }
    private MatchType? Type { get; init; }
    private int? Number { get; init; }

    /// <param name="matchesOnly">Only the logs recorded during an FMS match.</param>
    /// <param name="eventName">Only the logs of this event, e.g. "BCVI".</param>
    /// <param name="match">Only the logs of this match, e.g. "Q15" or "BCVI_Q15".</param>
    /// <param name="type">Only the matches of this type.</param>
    /// <exception cref="ArgumentException"><paramref name="match"/> is not a match.</exception>
    public static LogFilter Create(bool matchesOnly = false, string? eventName = null, string? match = null,
        MatchType? type = null)
    {
        var filter = new LogFilter { MatchesOnly = matchesOnly, Event = NullIfBlank(eventName), Type = type };
        match = NullIfBlank(match);
        if (match == null) return filter;

        if (!LogFileNames.TryParseMatch(match, out var matchEvent, out var matchType, out var number))
            throw new ArgumentException($"Invalid match '{match}' (expected P, Q or E and a number, e.g. Q15 or BCVI_Q15)");
        if (matchEvent != null && filter.Event != null && !SameEvent(matchEvent, filter.Event))
            throw new ArgumentException($"Match '{match}' is not in event '{filter.Event}'");

        return filter with { Event = matchEvent ?? filter.Event, Type = matchType, Number = number };
    }

    public bool Includes(LogEntry entry)
    {
        if (entry.Match is not { } match) return !MatchesOnly && Event == null && Type == null;
        return (Event == null || SameEvent(Event, match.Event))
               && (Type == null || Type == match.Type)
               && (Number == null || Number == match.Number);
    }

    private static bool SameEvent(string a, string b)
    {
        return a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NullIfBlank(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
