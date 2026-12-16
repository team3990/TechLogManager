namespace TechLogManager;

/// <summary>Selects logs from a listing, the same way for the CLI and the MCP server.</summary>
public static class LogSelection
{
    /// <param name="entries">The listed logs, newest first.</param>
    /// <param name="names">Only the logs with these names, or every log if null or empty.</param>
    /// <param name="matchesOnly">Only the logs recorded during an FMS match.</param>
    /// <param name="latest">Only the N first logs of the selection.</param>
    /// <exception cref="ArgumentException">A name is not in the (filtered) listing.</exception>
    public static List<LogEntry> Select(IEnumerable<LogEntry> entries, IReadOnlyCollection<string>? names = null,
        bool matchesOnly = false, int? latest = null)
    {
        var selected = entries.Where(e => !matchesOnly || e.Match != null).ToList();

        if (names is { Count: > 0 })
        {
            var byName = selected.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
            var missing = names.Where(n => !byName.ContainsKey(n)).ToList();
            if (missing.Count > 0) throw new ArgumentException($"Log(s) not found: {string.Join(", ", missing)}");

            selected = names.Select(n => byName[n]).Distinct().ToList();
        }

        return latest == null ? selected : selected.Take(latest.Value).ToList();
    }
}
