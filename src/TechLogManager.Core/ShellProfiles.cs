using System.Text.RegularExpressions;

namespace TechLogManager;

/// <summary>Adds ~/.local/bin to the PATH of the shells of this computer (Linux and macOS).</summary>
internal static partial class ShellProfiles
{
    private const string ShellList = "/etc/shells";
    private const string LocalBin = ".local/bin";
    private const string Comment = "# Added by TechLogManager, for the tlm command";

    private const string PosixLine =
        "case \":$PATH:\" in *\":$HOME/.local/bin:\"*) ;; *) export PATH=\"$PATH:$HOME/.local/bin\" ;; esac";

    private const string FishLine =
        "contains -- \"$HOME/.local/bin\" $PATH; or set -gx PATH $PATH \"$HOME/.local/bin\"";

    private const string CshLine = "if (\":${PATH}:\" !~ \"*:${HOME}/.local/bin:*\") setenv PATH \"${PATH}:${HOME}/.local/bin\"";

    /// <param name="Files">Files that the shell reads, relative to the home folder. The line goes in the first one that
    /// exists, because creating one can make the shell ignore the next ones.</param>
    /// <param name="NewFile">File to create if there is none.</param>
    private sealed record Shell(string[] Files, string NewFile, string Line);

    private static Shell? Find(string name, bool macOs)
    {
        return name switch
        {
            // The terminals of macOS open login shells, which do not read .bashrc
            "bash" when macOs => new Shell([".bash_profile", ".bash_login", ".profile"], ".bash_profile", PosixLine),
            "bash" => new Shell([".bashrc"], ".bashrc", PosixLine),
            "zsh" => new Shell([".zshrc"], ".zshrc", PosixLine),
            "sh" or "dash" or "ash" or "ksh" or "ksh93" or "mksh" => new Shell([".profile"], ".profile", PosixLine),
            "fish" => new Shell([".config/fish/config.fish"], ".config/fish/config.fish", FishLine),
            "tcsh" => new Shell([".tcshrc", ".cshrc"], ".cshrc", CshLine),
            "csh" => new Shell([".cshrc"], ".cshrc", CshLine),
            _ => null // not a shell (tmux, nologin...), or one that we do not know
        };
    }

    /// <summary>Other files where the user may already have added the folder.</summary>
    private static readonly string[] OtherFiles =
    [
        ".profile", ".bash_profile", ".bash_login", ".bashrc", ".zprofile", ".zshenv", ".zshrc",
        ".config/fish/fish_variables"
    ];

    public static void AddLocalBin(Action<string> log)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (path.Split(':').Contains(Path.Combine(home, LocalBin))) return;

        var shells = File.Exists(ShellList) ? File.ReadAllLines(ShellList) : [];
        AddLocalBin(home, shells, Environment.GetEnvironmentVariable("SHELL"), OperatingSystem.IsMacOS(), log);
    }

    /// <param name="shells">Lines of /etc/shells.</param>
    /// <param name="userShell">Shell of the user. Only this one gets a new file if it has none: macOS lists many shells
    /// that nobody uses.</param>
    internal static void AddLocalBin(string home, IEnumerable<string> shells, string? userShell, bool macOs,
        Action<string> log)
    {
        var userShellName = Path.GetFileName(userShell);
        var names = shells
            .Select(line => line.Split('#')[0].Trim())
            .Append(userShell ?? "")
            .Select(Path.GetFileName)
            .OfType<string>()
            .Distinct();

        foreach (var name in names)
            try
            {
                if (Find(name, macOs) is not { } shell) continue;
                var existing = shell.Files.FirstOrDefault(f => File.Exists(Path.Combine(home, f)));
                if (existing == null && name != userShellName) continue;
                if (shell.Files.Concat(OtherFiles.Where(f => IsReadBy(name, f))).Any(f => HasLocalBin(home, f))) continue;

                var file = Path.Combine(home, existing ?? shell.NewFile);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.AppendAllText(file, $"\n{Comment}\n{shell.Line}\n");
                log($"Added ~/{LocalBin} to the PATH of {name} in {file}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Could not change the PATH of {name}: {ex.Message}");
            }
    }

    private static bool IsReadBy(string shell, string file)
    {
        return shell switch
        {
            "bash" => file == ".profile" || file.StartsWith(".bash", StringComparison.Ordinal),
            "zsh" => file.StartsWith(".z", StringComparison.Ordinal),
            "fish" => file.Contains("fish"),
            _ => false
        };
    }

    private static bool HasLocalBin(string home, string file)
    {
        file = Path.Combine(home, file);
        return File.Exists(file) && File.ReadLines(file).Any(AddsLocalBin);
    }

    /// <summary>
    /// Other lines can mention the folder: comments, or programs that are in it. When in doubt the answer is no, because
    /// the lines added by this class do nothing if the folder is already in the PATH.
    /// </summary>
    private static bool AddsLocalBin(string line)
    {
        return !line.TrimStart().StartsWith('#')
               && line.Contains("path", StringComparison.OrdinalIgnoreCase) // PATH, path (zsh, tcsh), fish_add_path...
               && LocalBinRegex().IsMatch(line);
    }

    // The folder itself, not a file in it
    [GeneratedRegex(@"\.local/bin(?!/?[\w.-])")]
    private static partial Regex LocalBinRegex();
}
