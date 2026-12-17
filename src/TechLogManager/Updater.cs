using System.Net.Sockets;
using System.Reflection;
using Velopack;
using Velopack.Sources;
using static TechLogManager.Utils;

namespace TechLogManager;

/// <summary>
/// Updates the installed app (Velopack). An update is only downloaded when the user asks for it, and only installed when
/// the app closes.
/// </summary>
public sealed class Updater
{
    /// <summary>On the robot's network there is no internet: this must fail quickly.</summary>
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(5);

    /// <summary>GitHub repository, or URL of a folder with the files made by "vpk pack" (see the .csproj).</summary>
    private static readonly Uri Source = new(typeof(Updater).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "UpdateSource").Value!);

    /// <summary>Created by <see cref="CheckAsync"/>, not before: if it fails, the app must still open.</summary>
    private UpdateManager? _manager;

    private UpdateInfo? _available;
    private VelopackAsset? _downloaded;

    /// <summary>
    /// Returns the version of the available update, or null if there is none, if there is no internet, or if the app was
    /// not installed (e.g. run from an IDE). Never throws.
    /// </summary>
    public async Task<string?> CheckAsync()
    {
        try
        {
            _manager ??= new UpdateManager(Source.Host == "github.com"
                ? new GithubSource(Source.AbsoluteUri, null, false)
                : new SimpleWebSource(Source));
            if (!_manager.IsInstalled || !await HasInternetAsync()) return null;
            _available = await _manager.CheckForUpdatesAsync();
            return _available?.TargetFullRelease.Version.ToString();
        }
        catch (Exception ex)
        {
            Log($"Could not check for updates: {ex.Message}");
            return null;
        }
    }

    /// <summary>Downloads the update found by <see cref="CheckAsync"/>.</summary>
    /// <param name="progress">Called with the percentage, from any thread.</param>
    public async Task DownloadAsync(Action<int> progress)
    {
        if (_manager == null || _available == null) throw new InvalidOperationException("No update available");
        await _manager.DownloadUpdatesAsync(_available, progress);
        _downloaded = _available.TargetFullRelease;
    }

    /// <summary>
    /// Starts the installation of the downloaded update (if any), which waits for this process to exit. Never throws: if
    /// it fails, Velopack installs the update at the next start.
    /// </summary>
    /// <remarks>
    /// Not silent on macOS: installed for all users, the app belongs to root, and Velopack must ask for the administrator
    /// permission to replace it. In silent mode it is not allowed to, and the update fails without telling anyone.
    /// </remarks>
    public void InstallOnExit()
    {
        if (_manager == null || _downloaded == null) return;
        try
        {
            Log($"Installing version {_downloaded.Version}...");
            _manager.WaitExitThenApplyUpdates(_downloaded, silent: !OperatingSystem.IsMacOS(), restart: false);
        }
        catch (Exception ex)
        {
            Log($"Could not install the update: {ex.Message}");
        }
    }

    /// <summary>
    /// Being connected to a network is not enough (it can be the robot's): tries to connect to the server of the updates.
    /// </summary>
    private static async Task<bool> HasInternetAsync()
    {
        using var client = new TcpClient();
        using var timeout = new CancellationTokenSource(ConnectionTimeout);
        try
        {
            await client.ConnectAsync(Source.Host == "github.com" ? "api.github.com" : Source.Host, Source.Port,
                timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            Log("No internet, not looking for updates");
            return false;
        }
    }
}
