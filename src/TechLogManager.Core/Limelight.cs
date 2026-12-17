using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TechLogManager;

/// <summary>Recordings stored on the Limelights. The robot code lists the Limelight names in <see cref="LimelightListPath"/>.</summary>
public sealed partial class Limelight : IDisposable
{
    /// <summary>JSON array of Limelight host names (without ".local"), written by the robot code.</summary>
    public const string LimelightListPath = "/home/systemcore/limelights.json";

    private const int Port = 5807;

    /// <summary>Text of the answer for a file that does not exist. The status is "200 OK".</summary>
    private const string NotFoundText = "File not found";

    /// <summary>How long a Limelight has to answer a request (this does not limit the duration of a download).</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _httpClient;
    private readonly string _robotHost;

    /// <param name="robotHost">Host name or IP of the robot, which also runs the cameras plugged into it.</param>
    public Limelight(string robotHost) : this(robotHost, new SocketsHttpHandler(), Timeout)
    {
    }

    internal Limelight(string robotHost, HttpMessageHandler handler, TimeSpan timeout)
    {
        _robotHost = RobotConnection.CleanHost(robotHost).Split(':')[0]; // without the SSH port
        _httpClient = new HttpClient(handler) { Timeout = timeout };
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    // Cameras plugged into the Systemcore (Limelight.SYSTEMCORE_USB0 to 3 in LimelightLib)
    [GeneratedRegex("^limelightsc(?<index>[0-3])$")]
    private static partial Regex SystemcoreCameraRegex();

    private string BaseUrl(string limelight)
    {
        // These names do not exist on the network: the robot has a server for each camera, on ports 5807, 5817...
        var m = SystemcoreCameraRegex().Match(limelight);
        return m.Success
            ? $"http://{_robotHost}:{Port + 10 * (m.Groups["index"].Value[0] - '0')}"
            : $"http://{limelight}.local:{Port}";
    }

    private async Task<List<VideoInfo>> GetVideosAsync(string limelight, CancellationToken ct)
    {
        return await _httpClient.GetFromJsonAsync<List<VideoInfo>>($"{BaseUrl(limelight)}/videolist", ct) ?? [];
    }

    public async Task<ListResult> ListAsync(RobotConnection conn, Action<string> log, CancellationToken ct = default)
    {
        var json = await conn.TryReadAllTextAsync(LimelightListPath, ct)
                   ?? throw new FileNotFoundException($"{LimelightListPath} not found on the robot");
        var limelights = JsonSerializer.Deserialize<List<string>>(json)
                         ?? throw new FormatException($"{LimelightListPath} is not a list of names");
        log($"Found {limelights.Count} Limelight(s): {string.Join(", ", limelights)}");

        return await ListRecordingsAsync(limelights, log, ct);
    }

    /// <summary>Lists the recordings of each Limelight. One that does not answer is reported in the errors.</summary>
    internal async Task<ListResult> ListRecordingsAsync(IEnumerable<string> limelights, Action<string> log,
        CancellationToken ct = default)
    {
        var entries = new List<LogEntry>();
        var errors = new List<string>();
        foreach (var limelight in limelights)
            try
            {
                var videos = await GetVideosAsync(limelight, ct);
                log($"Found {Display.Number(videos.Count)} recording(s) on {limelight}");
                entries.AddRange(videos.Select(video => new LogEntry(LogSource.Limelight,
                    $"{limelight}_{video.name}", video.name, null, video.size,
                        LogFileNames.FindMatch(video.name), limelight)));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) // HttpClient timeouts are OperationCanceledExceptions
            {
                var error = $"Error listing recordings on {limelight}: {ex.Message}";
                log(error);
                errors.Add(error);
            }

        return new ListResult(entries, errors);
    }

    /// <summary>
    /// Downloads to "{dest}/limelight/{limelight}/{recording}/" (video.avi, manifest.jsonl, bootlog.txt.gz) and
    /// returns that folder. The manifest and boot log are skipped if the Limelight does not have them.
    /// </summary>
    public async Task<string> DownloadAsync(LogEntry entry, string dest, IProgress<long>? bytesDownloaded = null,
        CancellationToken ct = default)
    {
        var directory = Directory.CreateDirectory(Path.Combine(dest, RobotLogs.SubfolderName(LogSource.Limelight),
            entry.Device!, entry.RemotePath)).FullName;
        var recordingUrl = $"{BaseUrl(entry.Device!)}/recording/";

        await DownloadFileAsync($"{recordingUrl}{entry.RemotePath}.avi", Path.Combine(directory, "video.avi"),
            true, bytesDownloaded, ct);
        await DownloadFileAsync($"{recordingUrl}{entry.RemotePath}_manifest.jsonl",
            Path.Combine(directory, "manifest.jsonl"), false, null, ct);
        await DownloadFileAsync($"{recordingUrl}{entry.RemotePath}_bootlog.txt.gz",
            Path.Combine(directory, "bootlog.txt.gz"), false, null, ct);

        return directory;
    }

    private async Task DownloadFileAsync(string url, string localPath, bool required, IProgress<long>? bytesDownloaded,
        CancellationToken ct)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        var missing = response.StatusCode == HttpStatusCode.NotFound || await IsNotFoundTextAsync(response, ct);
        if (missing && !required) return;
        if (missing) throw new FileNotFoundException("The recording is not on the Limelight any more");
        response.EnsureSuccessStatusCode();

        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await LocalFile.WriteAsync(localPath, async output =>
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            // HttpClient.Timeout does not apply to the content
            while ((read = await input.ReadAsync(buffer, ct).AsTask().WaitAsync(_httpClient.Timeout, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                bytesDownloaded?.Report(total);
            }
        });
    }

    /// <summary>A real file always has a content type.</summary>
    private static async Task<bool> IsNotFoundTextAsync(HttpResponseMessage response, CancellationToken ct)
    {
        return response.Content.Headers is { ContentType: null, ContentLength: { } length }
               && length == NotFoundText.Length
               && await response.Content.ReadAsStringAsync(ct) == NotFoundText;
    }

    public async Task DeleteAsync(LogEntry entry, CancellationToken ct = default)
    {
        // The web page of the Limelight sends the name without ".avi". The answer is always "200 OK", even if nothing was
        // deleted, so look at what is left
        foreach (var name in new[] { entry.RemotePath, $"{entry.RemotePath}.avi" })
        {
            var url = $"{BaseUrl(entry.Device!)}/delete-video?name={Uri.EscapeDataString(name)}";
            using var response = await _httpClient.DeleteAsync(url, ct);
            response.EnsureSuccessStatusCode();
            if ((await GetVideosAsync(entry.Device!, ct)).All(video => video.name != entry.RemotePath)) return;
        }

        throw new IOException("The recording is still on the Limelight");
    }

    // ReSharper disable InconsistentNaming (matches the Limelight JSON)
    private sealed class VideoInfo
    {
        public string name { get; set; } = "";
        public long size { get; set; }
    }
}
