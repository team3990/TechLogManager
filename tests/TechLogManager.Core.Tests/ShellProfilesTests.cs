using Xunit;

namespace TechLogManager.Core.Tests;

public sealed class ShellProfilesTests : IDisposable
{
    private static readonly string[] MacShells =
        ["# List of acceptable shells", "", "/bin/bash", "/bin/csh", "/bin/dash", "/bin/ksh", "/bin/sh", "/bin/tcsh", "/bin/zsh"];

    private readonly string _home = Directory.CreateTempSubdirectory("tlm-tests-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, true);
    }

    private void Write(string file, string content = "# mine\n")
    {
        var path = Path.Combine(_home, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Returns the files that were created or changed.</summary>
    private List<string> Add(string[] shells, string? userShell, bool macOs = false)
    {
        var before = Files();
        ShellProfiles.AddLocalBin(_home, shells, userShell, macOs, _ => { });
        return Files().Where(f => before.GetValueOrDefault(f.Key) != f.Value).Select(f => f.Key).Order().ToList();

        Dictionary<string, string> Files() => Directory
            .GetFiles(_home, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .ToDictionary(f => Path.GetRelativePath(_home, f).Replace('\\', '/'), File.ReadAllText);
    }

    [Theory]
    [InlineData("/bin/zsh", ".zshrc")]
    [InlineData("/bin/bash", ".bash_profile")]
    [InlineData("/opt/homebrew/bin/fish", ".config/fish/config.fish")] // not in the list
    [InlineData(null, null)]
    public void NoFiles_OnlyCreatesTheOneOfTheUserShell(string? userShell, string? expected)
    {
        Assert.Equal(expected == null ? [] : [expected], Add(MacShells, userShell, true));
    }

    [Fact]
    public void ExistingFiles_EveryListedShellIsDone_Once()
    {
        Write(".bashrc");
        Write(".zshrc");
        Write(".config/fish/config.fish");
        Write(".tcshrc");
        string[] shells = ["/bin/bash", "/usr/bin/bash", "/usr/bin/zsh", "/usr/bin/tcsh", "/usr/bin/tmux"];

        Assert.Equal([".bashrc", ".tcshrc", ".zshrc"], Add(shells, "/bin/bash")); // fish is not listed
        Assert.Empty(Add(shells, "/bin/bash"));
        Assert.StartsWith("# mine\n", File.ReadAllText(Path.Combine(_home, ".bashrc")));
    }

    [Fact]
    public void MacBash_DoesNotHideAnExistingProfile()
    {
        Write(".profile");

        Assert.Equal([".profile"], Add(["/bin/bash"], "/bin/bash", true));
    }

    [Theory]
    [InlineData("/bin/bash", ".profile")]
    [InlineData("/bin/zsh", ".zprofile")]
    [InlineData("/usr/bin/fish", ".config/fish/fish_variables")]
    public void AlreadyInAnotherFile_ChangesNothing(string shell, string file)
    {
        Write(file, "PATH=\"$HOME/.local/bin:$PATH\"\n");

        Assert.Empty(Add([shell], shell));
    }

    [Theory]
    [InlineData("/bin/zsh", "path+=(~/.local/bin)")]
    [InlineData("/bin/zsh", "export PATH=$HOME/.local/bin/:$PATH")]
    [InlineData("/bin/tcsh", "set path = ($path ~/.local/bin)")]
    [InlineData("/usr/bin/fish", "fish_add_path ~/.local/bin")]
    public void AlreadyInThePath_ChangesNothing(string shell, string line)
    {
        Write(FileOf(shell), $"{line}\n");

        Assert.Empty(Add([shell], shell));
    }

    [Theory]
    [InlineData("/bin/zsh", "eval \"$('$HOME'/.local/bin/gallide --init)\"")] // from a real .zshrc
    [InlineData("/bin/zsh", "# export PATH=$HOME/bin:$HOME/.local/bin:/usr/local/bin:$PATH")] // Oh My Zsh
    [InlineData("/bin/zsh", "export TOOL_PATH=~/.local/bin/tool")]
    [InlineData("/usr/bin/fish", "  # fish_add_path ~/.local/bin")]
    public void FolderMentionedButNotInThePath_IsAdded(string shell, string line)
    {
        Write(FileOf(shell), $"{line}\n");

        Assert.Equal([FileOf(shell)], Add([shell], shell));
    }

    private static string FileOf(string shell)
    {
        return Path.GetFileName(shell) switch
        {
            "zsh" => ".zshrc",
            "tcsh" => ".tcshrc",
            _ => ".config/fish/config.fish"
        };
    }
}
