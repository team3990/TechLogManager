using System.Runtime.Versioning;
using Avalonia;
using Velopack;

namespace TechLogManager;

internal sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // First: does not return if 'tlm' was run instead of the GUI (Linux)
        TerminalCommand.RunIfRequested(args);

        // When Velopack runs the app during an installation, this exits without opening the window
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows()) AddWindowsHooks(velopack);
        velopack.Run();

        TerminalCommand.Link(Utils.Log);

        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);

        App.Updater.InstallOnExit();
    }

    [SupportedOSPlatform("windows")]
    private static void AddWindowsHooks(VelopackApp velopack)
    {
        velopack
            .OnAfterInstallFastCallback(_ => TerminalCommand.AddToWindowsPath())
            .OnBeforeUninstallFastCallback(_ => TerminalCommand.RemoveFromWindowsPath());
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
    }
}
