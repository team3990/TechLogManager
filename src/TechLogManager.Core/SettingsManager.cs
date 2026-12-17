using System.Globalization;
using System.Text.Json;

namespace TechLogManager;

/// <summary>User settings, shared by the GUI, the CLI and the MCP server.</summary>
public class SettingsManager
{
    public static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TechLogManager",
        "settings.json"
    );

    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    public string RobotHost { get; set; } = RobotConnection.DefaultHost;
    public string RepositoryLocation { get; set; } = "";

    /// <summary>
    /// Where downloads go when no destination is given: a new dated folder in the repository, or null if the repository
    /// location is not set.
    /// </summary>
    public string? GetDefaultDestination()
    {
        return string.IsNullOrWhiteSpace(RepositoryLocation)
            ? null
            : Path.Combine(RepositoryLocation, NewFolderName());
    }

    /// <summary>Default name of a folder of downloads. The year is first so that the folders are sorted by date.</summary>
    public static string NewFolderName()
    {
        return DateTime.Now.ToString("yyyy-MM-dd-HH'h'mm", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// True if this is the name of a single folder. Dots are refused: ".." is another folder, and names that look like
    /// files are confusing.
    /// </summary>
    public static bool IsValidFolderName(string name)
    {
        return !string.IsNullOrWhiteSpace(name) && !name.Contains('.') &&
               name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(SettingsPath)!;
        if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(this, PrettyJson);
        File.WriteAllText(SettingsPath, json);
    }

    public static SettingsManager Load()
    {
        if (!File.Exists(SettingsPath))
        {
            Console.Error.WriteLine("Settings file not found, creating new");
            return new SettingsManager();
        }

        try
        {
            var json = JsonSerializer.Deserialize<SettingsManager>(File.ReadAllText(SettingsPath));
            return json ?? throw new Exception("Deserialization returned null");
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Failed to read settings file, creating new");
            Console.Error.WriteLine(e);
            return new SettingsManager();
        }
    }
}
