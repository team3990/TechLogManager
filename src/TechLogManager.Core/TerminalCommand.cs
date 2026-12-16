using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TechLogManager;

/// <summary>
/// Makes the tlm that is installed with the GUI available in the terminals. Nothing here throws: the GUI must start even
/// if it does not work.
/// </summary>
public static class TerminalCommand
{
    private const string Name = "tlm";

    private static string InstalledPath => Path.Combine(AppContext.BaseDirectory, Name);

    private static string LinkPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", Name);

    /// <summary>Path to run this tlm again. The files of an AppImage are in a temporary folder while it runs.</summary>
    public static string? CurrentPath => IsInAppImage() ? LinkPath : Environment.ProcessPath;

    #region Windows: the folder of the app is in the PATH of the user

    /// <summary>Called by the installer.</summary>
    [SupportedOSPlatform("windows")]
    public static void AddToWindowsPath()
    {
        ChangeWindowsPath(AddDirectory);
    }

    /// <summary>Called by the uninstaller.</summary>
    [SupportedOSPlatform("windows")]
    public static void RemoveFromWindowsPath()
    {
        ChangeWindowsPath(RemoveDirectory);
    }

    [SupportedOSPlatform("windows")]
    private static void ChangeWindowsPath(Func<string, string, string> change)
    {
        try
        {
            // Not Environment.SetEnvironmentVariable: it replaces the variables inside the PATH (%USERPROFILE%...) by
            // their current value
            using var key = Registry.CurrentUser.CreateSubKey("Environment");
            var path = key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            var newPath = change(path, AppContext.BaseDirectory);
            if (newPath == path) return;

            key.SetValue("Path", newPath, RegistryValueKind.ExpandString);
            // Tells the running programs, so that new terminals have it without logging in again
            SendMessageTimeout(0xffff, 0x1A, 0, "Environment", 2, 1000, out _);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not change the PATH: {ex.Message}");
        }
    }

    /// <summary>Adds a directory at the end of a Windows PATH, unless it is already there.</summary>
    internal static string AddDirectory(string path, string directory)
    {
        if (path.Split(';').Any(d => IsSame(d, directory))) return path;
        var separator = path.Length == 0 || path.EndsWith(';') ? "" : ";";
        return $"{path}{separator}{directory.TrimEnd('\\')}";
    }

    /// <summary>Removes a directory from a Windows PATH, the rest does not change.</summary>
    internal static string RemoveDirectory(string path, string directory)
    {
        var directories = path.Split(';');
        return directories.Any(d => IsSame(d, directory))
            ? string.Join(';', directories.Where(d => !IsSame(d, directory)))
            : path;
    }

    private static bool IsSame(string directory, string other)
    {
        return directory.Trim().TrimEnd('\\').Equals(other.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags,
        uint timeout, out nint result);

    #endregion

    #region Linux and macOS: link in ~/.local/bin

    /// <summary>
    /// Creates or updates the link, when the GUI is installed (not when it is run from an IDE). Called at each start because
    /// there is no installation step on Linux, and the app can be moved.
    /// </summary>
    public static void Link(Action<string> log)
    {
        try
        {
            string target;
            if (OperatingSystem.IsLinux() && IsInAppImage()) target = Environment.GetEnvironmentVariable("APPIMAGE")!;
            // macOS runs an app that was not installed from a temporary folder (App Translocation)
            else if (OperatingSystem.IsMacOS() && InstalledPath.Contains(".app/Contents/MacOS/")
                                               && !InstalledPath.Contains("/AppTranslocation/")) target = InstalledPath;
            else return;

            if (!File.Exists(InstalledPath)) return;
            // Only once, so that the user can remove it
            if (CreateLink(LinkPath, target, log)) ShellProfiles.AddLocalBin(log);
        }
        catch (Exception ex)
        {
            log($"Could not add {Name} to the terminals: {ex.Message}");
        }
    }

    /// <summary>Returns true if the link was created. Something else with the same name is never replaced.</summary>
    internal static bool CreateLink(string link, string target, Action<string> log)
    {
        var current = new FileInfo(link);
        var exists = current.LinkTarget != null || current.Exists;
        if (current.LinkTarget == target) return false;
        if (exists && !IsOurs(current.LinkTarget))
        {
            log($"{link} is not from this app, it is not replaced");
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        File.Delete(link);
        File.CreateSymbolicLink(link, target);
        log($"{Name} is available in the terminals ({link})");
        return !exists;
    }

    private static bool IsOurs(string? target)
    {
        return target != null && (target.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)
                                  || target.Contains("TechLogManager.app/Contents/MacOS/"));
    }

    #endregion

    #region Linux: the link runs the AppImage, which has to run tlm instead of the GUI

    /// <summary>
    /// If the AppImage was started through the link, replaces this process by tlm and does not return. Must be called
    /// before anything else.
    /// </summary>
    public static void RunIfRequested(string[] args)
    {
        if (!OperatingSystem.IsLinux() || !IsInAppImage()
            || Path.GetFileName(Environment.GetEnvironmentVariable("ARGV0")) != Name) return;

        // Not a child process: the AppImage stops working when this process ends, and signals would not reach tlm
        execv(InstalledPath, [Name, ..args, null]);
        Console.Error.WriteLine($"Could not run {InstalledPath}: {Marshal.GetLastPInvokeErrorMessage()}");
        Environment.Exit(1);
    }

    /// <summary>Programs started by another AppImage also have its variables: check that it is ours.</summary>
    private static bool IsInAppImage()
    {
        return Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 }
               && Environment.GetEnvironmentVariable("APPDIR") is { Length: > 0 } directory
               && AppContext.BaseDirectory.StartsWith(directory, StringComparison.Ordinal);
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int execv(string path, string?[] args);

    #endregion
}
