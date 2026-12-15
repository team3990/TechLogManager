using System.Net;

namespace TechLogManager.Core.Tests;

public class LimelightTests
{
    private static Limelight Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        return new Limelight(new FakeHandler(respond), TimeSpan.FromMilliseconds(200));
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

    [Fact]
    public async Task Delete_SendsTheFileName()
    {
        HttpRequestMessage? sent = null;
        using var limelight = Create((request, _) =>
        {
            sent = request;
            return Task.FromResult(Json(""));
        });

        await limelight.DeleteAsync(Recording, TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Delete, sent?.Method);
        Assert.Equal("http://front.local:5807/delete-video?name=rec1.avi", sent?.RequestUri?.ToString());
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
