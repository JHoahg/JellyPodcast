using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Plugin.Podcast.Api;
using Jellyfin.Plugin.Podcast.Configuration;
using Jellyfin.Plugin.Podcast.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Podcast.Tests;

public class PodcastLibraryManagerTests
{
    [Fact]
    public void SelectAndOrderEpisodes_NewestFirst_KeepsNewestAndOrdersDescending()
    {
        var episodes = CreateSampleEpisodes();

        var result = PodcastLibraryManager.SelectAndOrderEpisodes(episodes, maxEpisodes: 2, episodeOrder: "newestFirst");

        Assert.Equal(2, result.Count);
        Assert.Equal("Ep 3 (Dec 3)", result[0].Title);
        Assert.Equal("Ep 2 (Dec 2)", result[1].Title);
    }

    [Fact]
    public void SelectAndOrderEpisodes_OldestFirst_KeepsNewestNAndOrdersChronologically()
    {
        var episodes = CreateSampleEpisodes();

        var result = PodcastLibraryManager.SelectAndOrderEpisodes(episodes, maxEpisodes: 2, episodeOrder: "oldestFirst");

        Assert.Equal(2, result.Count);
        Assert.Equal("Ep 2 (Dec 2)", result[0].Title);
        Assert.Equal("Ep 3 (Dec 3)", result[1].Title);
    }

    [Fact]
    public void SelectAndOrderEpisodes_NullOrUnknownOrder_DefaultsToNewestFirst()
    {
        var episodes = CreateSampleEpisodes();

        var result = PodcastLibraryManager.SelectAndOrderEpisodes(episodes, maxEpisodes: 3, episodeOrder: null);

        Assert.Equal(3, result.Count);
        Assert.Equal("Ep 3 (Dec 3)", result[0].Title);
        Assert.Equal("Ep 1 (Dec 1)", result[2].Title);
    }

    [Theory]
    [InlineData("auto", "https://cdn.example.com/ep.mp3", true)]
    [InlineData("alwaysOn", "https://cdn.example.com/ep.mp3", true)]
    [InlineData("alwaysOff", "https://cdn.example.com/ep.mp3", false)]
    [InlineData("auto", "https://cdn.example.com/video.mp4", false)]
    [InlineData("alwaysOn", "https://cdn.example.com/video.M4V", false)]
    public void GetStrmContent_RespectsCompatibilityModeAndMediaType(string mode, string mediaUrl, bool expectProxyUrl)
    {
        var audioUrlPath = "/config/data/podcasts/Show/Season 1/Episode.audiourl";
        var config = new PluginConfiguration { WebPlayerCompatibilityMode = mode };

        var strmContent = PodcastLibraryManager.GetStrmContent(audioUrlPath, mediaUrl, config);

        if (expectProxyUrl)
        {
            var expectedId = Convert.ToBase64String(Encoding.UTF8.GetBytes(audioUrlPath))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            Assert.Equal($"http://localhost:8096/Podcast/Stream/{expectedId}", strmContent);
        }
        else
        {
            Assert.Equal(mediaUrl, strmContent);
        }
    }

    [Fact]
    public void SanitizeFileName_ReplacesProblematicCharactersAndTruncatesLongNames()
    {
        var dirty = " Episode 1: What/Why\\How? *\"Test\" <A> | B ";
        var sanitized = PodcastLibraryManager.SanitizeFileName(dirty);

        Assert.DoesNotContain(":", sanitized);
        Assert.DoesNotContain("/", sanitized);
        Assert.DoesNotContain("\\", sanitized);
        Assert.DoesNotContain("?", sanitized);
        Assert.DoesNotContain("*", sanitized);
        Assert.DoesNotContain("\"", sanitized);
        Assert.DoesNotContain("<", sanitized);
        Assert.DoesNotContain(">", sanitized);
        Assert.DoesNotContain("|", sanitized);

        var longName = new string('a', 250);
        Assert.Equal(200, PodcastLibraryManager.SanitizeFileName(longName).Length);
    }

    [Fact]
    public async Task CreateEpisodeFilesAsync_CreatesExpectedFilesForAudioAndVideoModes()
    {
        var tempDir = Directory.CreateTempSubdirectory("jellypodcast-files-test");
        try
        {
            var manager = CreateLibraryManager();
            var podcastDir = Path.Combine(tempDir.FullName, "My Show");
            Directory.CreateDirectory(podcastDir);

            // Audio episode in auto mode -> creates .strm (proxy), .audiourl, .nfo
            var audioConfig = new PluginConfiguration
            {
                WebPlayerCompatibilityMode = "auto",
                DownloadThumbnails = false
            };
            var audioEp = new PodcastEpisode
            {
                Title = "Audio Ep",
                Description = "Audio & Notes",
                PubDate = new DateTime(2026, 12, 1),
                MediaUrl = "https://cdn.example.com/audio.mp3",
                Duration = TimeSpan.FromMinutes(30)
            };

            await manager.CreateEpisodeFilesAsync(podcastDir, audioEp, 1, audioConfig, CancellationToken.None);

            var seasonDir = Path.Combine(podcastDir, "Season 1");
            var audioStrm = Path.Combine(seasonDir, "2026-12-01 - Audio Ep.strm");
            var audioUrlFile = Path.Combine(seasonDir, "2026-12-01 - Audio Ep.audiourl");
            var audioNfo = Path.Combine(seasonDir, "2026-12-01 - Audio Ep.nfo");

            Assert.True(File.Exists(audioStrm));
            Assert.True(File.Exists(audioUrlFile));
            Assert.True(File.Exists(audioNfo));
            var expectedAudioUrlPath = Path.Combine(seasonDir, "2026-12-01 - Audio Ep.audiourl");
            var expectedAudioUrlId = Convert.ToBase64String(Encoding.UTF8.GetBytes(expectedAudioUrlPath))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            Assert.Equal($"http://localhost:8096/Podcast/Stream/{expectedAudioUrlId}", await File.ReadAllTextAsync(audioStrm));
            Assert.Equal("https://cdn.example.com/audio.mp3", await File.ReadAllTextAsync(audioUrlFile));

            // Video episode -> direct URL in .strm and no .audiourl
            var videoEp = new PodcastEpisode
            {
                Title = "Video Ep",
                Description = "Video",
                PubDate = new DateTime(2026, 12, 2),
                MediaUrl = "https://cdn.example.com/video.mp4"
            };

            await manager.CreateEpisodeFilesAsync(podcastDir, videoEp, 2, audioConfig, CancellationToken.None);

            var videoStrm = Path.Combine(seasonDir, "2026-12-02 - Video Ep.strm");
            var videoUrlFile = Path.Combine(seasonDir, "2026-12-02 - Video Ep.audiourl");
            Assert.True(File.Exists(videoStrm));
            Assert.False(File.Exists(videoUrlFile));
            Assert.Equal("https://cdn.example.com/video.mp4", await File.ReadAllTextAsync(videoStrm));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CreateEpisodeFilesAsync_UpdatesExistingProxyStrmWithEpisodeSpecificPath()
    {
        var tempDir = Directory.CreateTempSubdirectory("jellypodcast-existing-strm-test");
        try
        {
            var manager = CreateLibraryManager();
            var podcastDir = Path.Combine(tempDir.FullName, "My Show");
            var seasonDir = Path.Combine(podcastDir, "Season 1");
            Directory.CreateDirectory(seasonDir);

            var strmPath = Path.Combine(seasonDir, "2026-12-01 - Audio Ep.strm");
            var audioUrlPath = Path.Combine(seasonDir, "2026-12-01 - Audio Ep.audiourl");
            await File.WriteAllTextAsync(strmPath, "http://localhost:8096/Podcast/Stream/old-directory-id");

            var config = new PluginConfiguration { WebPlayerCompatibilityMode = "auto", DownloadThumbnails = false };
            var episode = new PodcastEpisode
            {
                Title = "Audio Ep",
                PubDate = new DateTime(2026, 12, 1),
                MediaUrl = "https://cdn.example.com/audio.mp3"
            };

            await manager.CreateEpisodeFilesAsync(podcastDir, episode, 1, config, CancellationToken.None);

            var expectedId = Convert.ToBase64String(Encoding.UTF8.GetBytes(audioUrlPath))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            Assert.Equal($"http://localhost:8096/Podcast/Stream/{expectedId}", await File.ReadAllTextAsync(strmPath));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProcessPodcastFeedAsync_GeneratesMetadataNfoAndHonorsPerFeedEpisodeOrder()
    {
        var tempDir = Directory.CreateTempSubdirectory("jellypodcast-e2e-test");
        try
        {
            const string rssXml = """
                <?xml version="1.0" encoding="UTF-8"?>
                <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd">
                  <channel>
                    <title>Feed Title</title>
                    <description>Show &amp; Tell</description>
                    <itunes:author>Host &lt;One&gt;</itunes:author>
                    <itunes:image href="https://cdn.example.com/cover.jpg" />
                    <item>
                      <title>Older Episode</title>
                      <description>Older &amp; Good</description>
                      <pubDate>Tue, 01 Dec 2026 07:00:00 +0000</pubDate>
                      <enclosure url="https://cdn.example.com/ep1.mp3" type="audio/mpeg" length="100" />
                    </item>
                    <item>
                      <title>Newer Episode</title>
                      <description>Newer</description>
                      <pubDate>Thu, 03 Dec 2026 07:00:00 +0000</pubDate>
                      <enclosure url="https://cdn.example.com/ep2.mp3" type="audio/mpeg" length="200" />
                    </item>
                  </channel>
                </rss>
                """;

            var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, byte[])>
            {
                ["https://cdn.example.com/feed.xml"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(rssXml)),
                ["https://cdn.example.com/cover.jpg"] = (HttpStatusCode.OK, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 })
            });

            var manager = CreateLibraryManager(handler);
            var config = new PluginConfiguration
            {
                LibraryPath = tempDir.FullName,
                EpisodeOrder = "newestFirst",
                MaxEpisodesPerPodcast = 50,
                DownloadThumbnails = true
            };
            var feedConfig = new PodcastFeed
            {
                Url = "https://cdn.example.com/feed.xml",
                CustomName = "Custom: Show",
                Enabled = true,
                EpisodeOrder = "oldestFirst"
            };

            await manager.ProcessPodcastFeedAsync(feedConfig, tempDir.FullName, config, CancellationToken.None);

            var podcastDir = Path.Combine(tempDir.FullName, "Custom- Show");
            Assert.True(File.Exists(Path.Combine(podcastDir, "folder.jpg")));

            var tvShowNfo = XDocument.Load(Path.Combine(podcastDir, "tvshow.nfo"));
            Assert.Equal("Custom: Show", tvShowNfo.Root?.Element("title")?.Value);
            Assert.Equal("Show & Tell", tvShowNfo.Root?.Element("plot")?.Value);
            Assert.Equal("Host <One>", tvShowNfo.Root?.Element("studio")?.Value);

            var seasonDir = Path.Combine(podcastDir, "Season 1");
            var olderNfo = XDocument.Load(Path.Combine(seasonDir, "2026-12-01 - Older Episode.nfo"));
            var newerNfo = XDocument.Load(Path.Combine(seasonDir, "2026-12-03 - Newer Episode.nfo"));
            Assert.Equal("1", olderNfo.Root?.Element("episode")?.Value);
            Assert.Equal("2", newerNfo.Root?.Element("episode")?.Value);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void CleanupOldEpisodesForFeed_DeletesExpiredFilesAndPreservesMetadataAndRecentEpisodes()
    {
        var tempDir = Directory.CreateTempSubdirectory("jellypodcast-cleanup-test");
        try
        {
            var podcastDir = Path.Combine(tempDir.FullName, "Show");
            var seasonDir = Path.Combine(podcastDir, "Season 1");
            Directory.CreateDirectory(seasonDir);

            var tvShowNfo = Path.Combine(podcastDir, "tvshow.nfo");
            var folderJpg = Path.Combine(podcastDir, "folder.jpg");
            File.WriteAllText(tvShowNfo, "<tvshow />");
            File.WriteAllText(folderJpg, "art");

            var oldBase = Path.Combine(seasonDir, "2026-01-01 - Old");
            File.WriteAllText($"{oldBase}.strm", "url");
            File.WriteAllText($"{oldBase}.nfo", "<episodedetails />");
            File.WriteAllText($"{oldBase}.audiourl", "url");
            File.WriteAllText($"{oldBase}-thumb.jpg", "img");
            File.SetCreationTime($"{oldBase}.strm", DateTime.Now.AddDays(-15));

            var newBase = Path.Combine(seasonDir, "2026-12-15 - New");
            File.WriteAllText($"{newBase}.strm", "url");
            File.WriteAllText($"{newBase}.nfo", "<episodedetails />");
            File.SetCreationTime($"{newBase}.strm", DateTime.Now.AddDays(-1));

            var manager = CreateLibraryManager();
            manager.CleanupOldEpisodesForFeed(podcastDir, "Show", daysToKeep: 7);

            Assert.False(File.Exists($"{oldBase}.strm"));
            Assert.False(File.Exists($"{oldBase}.nfo"));
            Assert.False(File.Exists($"{oldBase}.audiourl"));
            Assert.False(File.Exists($"{oldBase}-thumb.jpg"));

            Assert.True(File.Exists($"{newBase}.strm"));
            Assert.True(File.Exists($"{newBase}.nfo"));
            Assert.True(File.Exists(tvShowNfo));
            Assert.True(File.Exists(folderJpg));

            // Now expire the remaining episode and verify empty Season 1 folder is removed
            File.SetCreationTime($"{newBase}.strm", DateTime.Now.AddDays(-10));
            File.Delete($"{newBase}.nfo");
            manager.CleanupOldEpisodesForFeed(podcastDir, "Show", daysToKeep: 7);

            Assert.False(Directory.Exists(seasonDir));
            Assert.True(File.Exists(tvShowNfo));
            Assert.True(File.Exists(folderJpg));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void UpdateEpisodeNfoNumberIfChanged_UpdatesEpisodeTagOnlyWhenDifferent()
    {
        var tempDir = Directory.CreateTempSubdirectory("jellypodcast-nfo-test");
        try
        {
            var nfoPath = Path.Combine(tempDir.FullName, "2026-12-01 - Ep 1.nfo");
            File.WriteAllText(
                nfoPath,
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <episodedetails>
                  <title>Ep 1</title>
                  <season>1</season>
                  <episode>3</episode>
                </episodedetails>
                """);

            var manager = CreateLibraryManager();

            // Unchanged number leaves content untouched
            manager.UpdateEpisodeNfoIfChanged(nfoPath, 3);
            var docUnchanged = XDocument.Load(nfoPath);
            Assert.Equal("3", docUnchanged.Root?.Element("episode")?.Value);

            // Changed number and plot updates both while preserving other fields
            manager.UpdateEpisodeNfoIfChanged(nfoPath, 1, "Short plot");
            var docUpdated = XDocument.Load(nfoPath);
            Assert.Equal("1", docUpdated.Root?.Element("episode")?.Value);
            Assert.Equal("Short plot", docUpdated.Root?.Element("plot")?.Value);
            Assert.Equal("Ep 1", docUpdated.Root?.Element("title")?.Value);
            Assert.Equal("1", docUpdated.Root?.Element("season")?.Value);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void FormatDescription_NoneMode_LeavesOriginalUntouched()
    {
        const string raw = "First paragraph.<br><br>Second paragraph with show notes.";
        Assert.Equal(raw, PodcastLibraryManager.FormatDescription(raw, "none", 20));
    }

    [Fact]
    public void FormatDescription_FirstParagraphMode_CleansHtmlAndStopsAtFirstParagraph()
    {
        const string raw = "<p>Intro &amp; summary.<br>Second line of intro.</p><p>*** Links &amp; Credits</p>";

        var formatted = PodcastLibraryManager.FormatDescription(raw, "firstParagraph", 300);

        Assert.Equal("Intro & summary.\nSecond line of intro.", formatted);
    }

    [Fact]
    public void FormatDescription_FirstParagraphMode_SupportsDoubleBrBreak()
    {
        const string raw = "Intro text.<br><br>***<br>Links &amp; Infos:<br>https://example.com";

        var formatted = PodcastLibraryManager.FormatDescription(raw, "firstParagraph", 300);

        Assert.Equal("Intro text.", formatted);
    }

    [Fact]
    public void FormatDescription_MaxLengthMode_TruncatesAtWordBoundary()
    {
        const string raw = "<p>This is a longer podcast episode description that should be truncated cleanly.</p>";

        var formatted = PodcastLibraryManager.FormatDescription(raw, "maxLength", 35);

        Assert.Equal("This is a longer podcast episode...", formatted);
        Assert.True(formatted.Length <= 38);
    }

    private static List<PodcastEpisode> CreateSampleEpisodes()
    {
        return new List<PodcastEpisode>
        {
            new() { Title = "Ep 1 (Dec 1)", PubDate = new DateTime(2026, 12, 1) },
            new() { Title = "Ep 3 (Dec 3)", PubDate = new DateTime(2026, 12, 3) },
            new() { Title = "Ep 2 (Dec 2)", PubDate = new DateTime(2026, 12, 2) }
        };
    }

    private static PodcastLibraryManager CreateLibraryManager(HttpMessageHandler? handler = null)
    {
        var factory = new StubHttpClientFactory(handler ?? new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, byte[])>()));
        var parser = new PodcastFeedParser(factory, NullLogger<PodcastFeedParser>.Instance);
        return new PodcastLibraryManager(parser, factory, NullLogger<PodcastLibraryManager>.Instance);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHttpMessageHandler(IReadOnlyDictionary<string, (HttpStatusCode Status, byte[] Body)> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            if (responses.TryGetValue(url, out var entry))
            {
                return Task.FromResult(new HttpResponseMessage(entry.Status)
                {
                    Content = new ByteArrayContent(entry.Body)
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
