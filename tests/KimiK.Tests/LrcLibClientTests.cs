using System.Net;
using System.Text;
using KimiK.Core.Lyrics;
using KimiK.Core.Models;
using Xunit;

namespace KimiK.Tests;

public class LrcLibClientTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private static TrackInfo MakeTrack(string title, string artist, int durationSec = 180) =>
        new(title, artist, "", TimeSpan.FromSeconds(durationSec), TimeSpan.Zero,
            DateTimeOffset.UtcNow, MediaPlaybackState.Playing, null, "chrome");

    [Fact]
    public async Task FetchAsync_SearchReturns429_ReturnsErrorInsteadOfNotFound()
    {
        using var http = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/get")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }));
        using var client = new LrcLibClient(http);

        var result = await client.FetchAsync(MakeTrack("Missing Song", "Some Artist"));

        Assert.Equal(LyricStatus.Error, result.Status);
    }

    [Fact]
    public async Task FetchAsync_SearchReturnsWrongTitleForSameArtist_ReturnsNotFound()
    {
        const string json = """
            [
              {
                "trackName": "Completely Different Track",
                "artistName": "Frank Ocean",
                "duration": 180,
                "instrumental": false,
                "syncedLyrics": "[00:01.00]Wrong song lyric"
              }
            ]
            """;

        using var http = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/get")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));
        using var client = new LrcLibClient(http);

        var result = await client.FetchAsync(MakeTrack("Nights", "Frank Ocean"));

        Assert.Equal(LyricStatus.NotFound, result.Status);
    }
}
