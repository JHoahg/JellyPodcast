using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Xml.Linq;
using Jellyfin.Plugin.Podcast.Api;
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
            manager.UpdateEpisodeNfoNumberIfChanged(nfoPath, 3);
            var docUnchanged = XDocument.Load(nfoPath);
            Assert.Equal("3", docUnchanged.Root?.Element("episode")?.Value);

            // Changed number updates <episode> while preserving other fields
            manager.UpdateEpisodeNfoNumberIfChanged(nfoPath, 1);
            var docUpdated = XDocument.Load(nfoPath);
            Assert.Equal("1", docUpdated.Root?.Element("episode")?.Value);
            Assert.Equal("Ep 1", docUpdated.Root?.Element("title")?.Value);
            Assert.Equal("1", docUpdated.Root?.Element("season")?.Value);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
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

    private static PodcastLibraryManager CreateLibraryManager()
    {
        var factory = new DummyHttpClientFactory();
        var parser = new PodcastFeedParser(factory, NullLogger<PodcastFeedParser>.Instance);
        return new PodcastLibraryManager(parser, factory, NullLogger<PodcastLibraryManager>.Instance);
    }

    private sealed class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
