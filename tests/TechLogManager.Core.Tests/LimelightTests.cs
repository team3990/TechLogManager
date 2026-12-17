using System.Net;

namespace TechLogManager.Core.Tests;

public class LimelightTests
{
    private static Limelight Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        return new Limelight("robot.local:22", new FakeHandler(respond), TimeSpan.FromSeconds(2));
    }

    private static HttpResponseMessage Json(string json)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
    }

    [Fact]
    public async Task List_LimelightThatTimesOutDoesNotHideTheOthers()
    {
        using var limelight = Create(async (request, ct) =>
        {
            if (request.RequestUri!.Host == "dead.local") await Task.Delay(Timeout.Infinite, ct);
            return Json("""[{"name":"rec1","size":42}]""");
        });

        var result = await limelight.ListRecordingsAsync(["dead", "front"], _ => { },
            TestContext.Current.CancellationToken);

        var entry = Assert.Single(result.Entries);
        Assert.Equal("front_rec1", entry.Name);
        Assert.Equal(42, entry.Size);
        Assert.Contains("dead", Assert.Single(result.Errors));
    }

    [Fact]
    public async Task Download_WritesEachRecordingToItsOwnFolder()
    {
        using var temp = new TempDirectory();
        using var limelight = Create((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("_bootlog.txt.gz")
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : Json(request.RequestUri.AbsolutePath)));

        var path = await limelight.DownloadAsync(Recording, temp.Path, ct: TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(temp.Path, "limelight", "front", "rec1"), path);
        Assert.Equal("/recording/rec1.avi", File.ReadAllText(Path.Combine(path, "video.avi")));
        Assert.Equal(["manifest.jsonl", "video.avi"], Directory.GetFiles(path).Select(Path.GetFileName).Order());
    }

    /// <summary>What a real Limelight server answers (Limelight OS 2027.0.0-alpha17).</summary>
    private static HttpResponseMessage RealNotFound()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("File not found") };
        response.Content.Headers.ContentType = null;
        return response;
    }

    [Fact]
    public async Task Download_SkipsFilesThatARealLimelightDoesNotHave()
    {
        using var temp = new TempDirectory();
        using var limelight = Create((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith(".avi") ? Json("video") : RealNotFound()));

        var path = await limelight.DownloadAsync(Recording, temp.Path, ct: TestContext.Current.CancellationToken);

        Assert.Equal(["video.avi"], Directory.GetFiles(path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Download_FailsWhenTheVideoIsMissing()
    {
        using var temp = new TempDirectory();
        using var limelight = Create((_, _) => Task.FromResult(RealNotFound()));

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            limelight.DownloadAsync(Recording, temp.Path, ct: TestContext.Current.CancellationToken));

        Assert.Empty(Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("front", "http://front.local:5807/videolist")]
    [InlineData("limelightsc0", "http://robot.local:5807/videolist")] // plugged into the Systemcore
    [InlineData("limelightsc3", "http://robot.local:5837/videolist")]
    public async Task List_FindsTheServerOfTheCamera(string name, string expected)
    {
        string? url = null;
        using var limelight = Create((request, _) =>
        {
            url = request.RequestUri?.ToString();
            return Task.FromResult(Json("[]"));
        });

        await limelight.ListRecordingsAsync([name], _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal(expected, url);
    }

    [Theory]
    [InlineData(" robot.local ", "http://robot.local:5807/videolist")]
    [InlineData(" 10.39.90.2:22", "http://10.39.90.2:5807/videolist")]
    [InlineData(" ", "http://robot.local:5807/videolist")] // the default address
    public async Task List_AcceptsTheSameAddressesAsTheRobotConnection(string host, string expected)
    {
        string? url = null;
        using var limelight = new Limelight(host, new FakeHandler((request, _) =>
        {
            url = request.RequestUri?.ToString();
            return Task.FromResult(Json("[]"));
        }), TimeSpan.FromSeconds(2));

        await limelight.ListRecordingsAsync(["limelightsc0"], _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal(expected, url);
    }

    [Fact]
    public async Task Download_InterruptedLeavesNoFile()
    {
        using var temp = new TempDirectory();
        using var limelight = Create((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) }));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            limelight.DownloadAsync(Recording, temp.Path, ct: TestContext.Current.CancellationToken));

        Assert.Empty(Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("rec1", 1)] // like the web page of the Limelight
    [InlineData("rec1.avi", 2)]
    public async Task Delete_ChecksThatTheRecordingIsGone(string accepted, int expectedRequests)
    {
        var requests = new List<string>();
        using var limelight = Create((request, _) =>
        {
            if (request.Method == HttpMethod.Delete) requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(request.Method == HttpMethod.Delete ? Json("Deleting video")
                : Json(requests.Last().EndsWith($"?name={accepted}") ? "[]" : """[{"name":"rec1","size":42}]"""));
        });

        await limelight.DeleteAsync(Recording, TestContext.Current.CancellationToken);

        Assert.Equal(expectedRequests, requests.Count);
        Assert.Equal("http://front.local:5807/delete-video?name=rec1", requests[0]);
    }

    [Fact]
    public async Task Delete_FailsWhenTheRecordingIsStillThere()
    {
        using var limelight = Create((_, _) => Task.FromResult(Json("""[{"name":"rec1","size":42}]""")));

        await Assert.ThrowsAsync<IOException>(() =>
            limelight.DeleteAsync(Recording, TestContext.Current.CancellationToken));
    }

    private static readonly LogEntry Recording =
        new(LogSource.Limelight, "front_rec1", "rec1", null, null, Device: "front");

    /// <summary>Returns a few bytes, then never answers (robot turned off during a download).</summary>
    private sealed class StallingStream : MemoryStream
    {
        private bool _started;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_started) await Task.Delay(Timeout.Infinite, ct);
            _started = true;
            return 5;
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("tlm-tests").FullName;

        public void Dispose()
        {
            Directory.Delete(Path, true);
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return respond(request, ct);
        }
    }
}
