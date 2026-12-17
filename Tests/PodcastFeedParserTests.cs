using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Podcast.Api;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Podcast.Tests;

public class PodcastFeedParserTests
{
    private const string SampleRssFeed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd">
          <channel>
            <title>Test Podcast</title>
            <description>Test Description</description>
            <itunes:author>Test Author</itunes:author>
            <itunes:image href="https://example.com/cover.jpg" />
            <item>
              <title>Episode 1</title>
              <description>First episode</description>
              <pubDate>Wed, 09 Dec 2026 07:00:00 +0100</pubDate>
              <enclosure url="https://example.com/ep1.mp3" type="audio/mpeg" length="12345" />
              <itunes:duration>00:54:15</itunes:duration>
              <guid>ep-1</guid>
            </item>
            <item>
              <title>Episode 2 Seconds</title>
              <pubDate>Tue, 08 Dec 2026 07:00:00 +0100</pubDate>
              <enclosure url="https://example.com/ep2.mp3" type="audio/mpeg" length="67890" />
              <itunes:duration>900</itunes:duration>
              <guid>ep-2</guid>
            </item>
            <item>
              <title>Announcement Without Enclosure</title>
              <description>Should be skipped</description>
            </item>
          </channel>
        </rss>
        """;

    private const string SampleAtomFeed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom">
          <title>Atom Podcast</title>
          <subtitle>Atom Subtitle</subtitle>
          <author><name>Atom Author</name></author>
          <link rel="icon" href="https://example.com/atom.jpg" />
          <entry>
            <title>Atom Episode 1</title>
            <id>atom-1</id>
            <published>2026-12-09T06:00:00Z</published>
            <summary>Atom summary</summary>
            <link rel="enclosure" href="https://example.com/atom1.mp3" type="audio/mpeg" length="555" />
          </entry>
        </feed>
        """;

    [Fact]
    public async Task ParseFeedAsync_RssFeed_ParsesEpisodesAndDurations()
    {
        var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["https://example.com/feed.xml"] = (HttpStatusCode.OK, SampleRssFeed)
        });

        var parser = CreateParser(handler);
        var result = await parser.ParseFeedAsync("https://example.com/feed.xml", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Test Podcast", result.Title);
        Assert.Equal("Test Author", result.Author);
        Assert.Equal("https://example.com/cover.jpg", result.ImageUrl);
        Assert.Equal(2, result.Episodes.Count);

        Assert.Equal("Episode 1", result.Episodes[0].Title);
        Assert.Equal(new TimeSpan(0, 54, 15), result.Episodes[0].Duration);
        Assert.Equal("https://example.com/ep1.mp3", result.Episodes[0].MediaUrl);

        Assert.Equal("Episode 2 Seconds", result.Episodes[1].Title);
        Assert.Equal(TimeSpan.FromSeconds(900), result.Episodes[1].Duration);
        Assert.True(handler.LastUserAgentPresent);
    }

    [Fact]
    public async Task ParseFeedAsync_AtomFeed_ParsesEntries()
    {
        var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["https://example.com/atom.xml"] = (HttpStatusCode.OK, SampleAtomFeed)
        });

        var parser = CreateParser(handler);
        var result = await parser.ParseFeedAsync("https://example.com/atom.xml", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Atom Podcast", result.Title);
        Assert.Equal("Atom Author", result.Author);
        Assert.Single(result.Episodes);
        Assert.Equal("https://example.com/atom1.mp3", result.Episodes[0].MediaUrl);
    }

    [Theory]
    [InlineData("https://podcasts.apple.com/us/podcast/die-ern%C3%A4hrungs-docs-essen-als-medizin/id1665195167")]
    [InlineData("1665195167")]
    [InlineData("id1665195167")]
    public async Task ParseFeedAsync_ApplePodcastUrlOrId_ResolvesViaItunesLookup(string input)
    {
        var lookupJson = """
            {
              "resultCount": 1,
              "results": [
                {
                  "feedUrl": "https://example.com/resolved.xml"
                }
              ]
            }
            """;

        var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["https://itunes.apple.com/lookup?id=1665195167&entity=podcast"] = (HttpStatusCode.OK, lookupJson),
            ["https://example.com/resolved.xml"] = (HttpStatusCode.OK, SampleRssFeed)
        });

        var parser = CreateParser(handler);
        var result = await parser.ParseFeedAsync(input, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Test Podcast", result.Title);
        Assert.Equal(2, result.Episodes.Count);
    }

    [Fact]
    public async Task ParseFeedAsync_ApplePodcastUrl_FallsBackToHtmlWhenLookupEmpty()
    {
        var appleHtml = """<html><script>{"feedUrl":"https:\/\/example.com\/from-html.xml"}</script></html>""";

        var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["https://itunes.apple.com/lookup?id=999999&entity=podcast"] = (HttpStatusCode.OK, """{"resultCount":0,"results":[]}"""),
            ["https://podcasts.apple.com/de/podcast/test/id999999"] = (HttpStatusCode.OK, appleHtml),
            ["https://example.com/from-html.xml"] = (HttpStatusCode.OK, SampleRssFeed)
        });

        var parser = CreateParser(handler);
        var result = await parser.ParseFeedAsync("https://podcasts.apple.com/de/podcast/test/id999999", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Test Podcast", result.Title);
    }

    [Fact]
    public async Task ParseFeedAsync_InvalidXmlOrHttpError_ReturnsNull()
    {
        var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["https://example.com/bad.xml"] = (HttpStatusCode.OK, "not xml"),
            ["https://example.com/missing.xml"] = (HttpStatusCode.NotFound, "not found")
        });

        var parser = CreateParser(handler);

        Assert.Null(await parser.ParseFeedAsync("https://example.com/bad.xml", CancellationToken.None));
        Assert.Null(await parser.ParseFeedAsync("https://example.com/missing.xml", CancellationToken.None));
    }

    [Theory]
    [InlineData("podcasts.apple.com/de/podcast/test/id1665195167")]
    [InlineData("https://podcasts.apple.com/de/podcast/test/id1665195167?i=10006789")]
    public async Task ParseFeedAsync_AppleUrlWithoutSchemeOrWithEpisodeParam_ResolvesFeed(string input)
    {
        var appleHtml = """<html><script>{"feedUrl":"https:\/\/example.com\/from-html.xml"}</script></html>""";

        var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            // Malformed lookup JSON forces fallback to Apple HTML scraping
            ["https://itunes.apple.com/lookup?id=1665195167&entity=podcast"] = (HttpStatusCode.OK, "{broken json"),
            ["https://podcasts.apple.com/de/podcast/test/id1665195167"] = (HttpStatusCode.OK, appleHtml),
            ["https://podcasts.apple.com/de/podcast/test/id1665195167?i=10006789"] = (HttpStatusCode.OK, appleHtml),
            ["https://example.com/from-html.xml"] = (HttpStatusCode.OK, SampleRssFeed)
        });

        var parser = CreateParser(handler);
        var result = await parser.ParseFeedAsync(input, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Test Podcast", result.Title);
    }

    [Fact]
    public async Task ParseFeedAsync_RssWithMissingOptionalMetadata_HandlesGracefully()
    {
        const string minimalRss = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0">
              <channel>
                <item>
                  <enclosure url="https://example.com/minimal.mp3" length="unknown" />
                </item>
              </channel>
            </rss>
            """;

        var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["https://example.com/minimal.xml"] = (HttpStatusCode.OK, minimalRss)
        });

        var parser = CreateParser(handler);
        var result = await parser.ParseFeedAsync("https://example.com/minimal.xml", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("Unknown Podcast", result.Title);
        Assert.Single(result.Episodes);
        Assert.Equal("Untitled Episode", result.Episodes[0].Title);
        Assert.Equal(DateTime.MinValue, result.Episodes[0].PubDate);
        Assert.Equal(TimeSpan.Zero, result.Episodes[0].Duration);
        Assert.Equal(0, result.Episodes[0].MediaLength);
    }

    private static PodcastFeedParser CreateParser(StubHttpMessageHandler handler)
    {
        return new PodcastFeedParser(new StubHttpClientFactory(handler), NullLogger<PodcastFeedParser>.Instance);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHttpMessageHandler(IReadOnlyDictionary<string, (HttpStatusCode Status, string Body)> responses) : HttpMessageHandler
    {
        public bool LastUserAgentPresent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUserAgentPresent = request.Headers.UserAgent.Count > 0;
            var url = request.RequestUri?.ToString() ?? string.Empty;

            if (responses.TryGetValue(url, out var entry))
            {
                return Task.FromResult(new HttpResponseMessage(entry.Status)
                {
                    Content = new StringContent(entry.Body, Encoding.UTF8, "text/plain")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
