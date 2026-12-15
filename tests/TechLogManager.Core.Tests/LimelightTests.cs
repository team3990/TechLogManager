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

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return respond(request, ct);
        }
    }
}
