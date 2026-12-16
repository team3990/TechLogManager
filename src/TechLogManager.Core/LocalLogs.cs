namespace TechLogManager;

/// <summary>Finds .wpilog files on this computer.</summary>
public static class LocalLogs
{
    private static readonly Dictionary<string, MatchType> MatchTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["p"] = MatchType.Practice, ["practice"] = MatchType.Practice, ["practices"] = MatchType.Practice,
        ["q"] = MatchType.Qualification, ["qual"] = MatchType.Qualification, ["quals"] = MatchType.Qualification,
        ["qualification"] = MatchType.Qualification, ["qualifications"] = MatchType.Qualification,
        ["e"] = MatchType.Elimination, ["elim"] = MatchType.Elimination, ["elims"] = MatchType.Elimination,
        ["elimination"] = MatchType.Elimination, ["eliminations"] = MatchType.Elimination,
        ["playoff"] = MatchType.Elimination, ["playoffs"] = MatchType.Elimination
    };

    /// <summary>
    /// Expands file names, patterns ("*_Q*.wpilog", not expanded by the shell on Windows) and match types ("quals", or
    /// "!quals" for the other ones, in <paramref name="directory"/>). The files of a pattern are sorted by name, which
    /// is by date for robot logs. Match types do not include the logs that are already cropped.
    /// </summary>
    /// <exception cref="FileNotFoundException">Nothing matches one of the patterns.</exception>
    public static List<string> Find(IEnumerable<string> patterns, string directory)
    {
        var files = new List<string>();
        foreach (var pattern in patterns)
        {
            var found = FindOne(pattern, directory);
            if (found.Count == 0) throw new FileNotFoundException($"No log found for '{pattern}'");
            files.AddRange(found);
        }

        return files.Distinct().ToList();
    }

    private static List<string> FindOne(string pattern, string directory)
    {
        var path = Path.Combine(directory, pattern);
        if (File.Exists(path)) return [path];

        if (MatchTypes.TryGetValue(pattern.TrimStart('!'), out var type))
            return Directory.GetFiles(directory, "*.wpilog")
                .Where(f => !Path.GetFileNameWithoutExtension(f).EndsWith(WpilogEditor.CroppedSuffix))
                .Where(f => LogFileNames.FindMatch(Path.GetFileName(f)) is { } match &&
                            match.Type == type != pattern.StartsWith('!'))
                .Order(StringComparer.Ordinal).ToList();

        var folder = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        return name.IndexOfAny(['*', '?']) >= 0 && Directory.Exists(folder)
            ? Directory.GetFiles(folder, name).Order(StringComparer.Ordinal).ToList()
            : [];
    }
}
