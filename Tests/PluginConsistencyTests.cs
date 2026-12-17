using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Serialization;
using Jellyfin.Plugin.Podcast;
using Jellyfin.Plugin.Podcast.Configuration;
using Xunit;

namespace Jellyfin.Plugin.Podcast.Tests;

public class PluginConsistencyTests
{
    private static readonly Guid ExpectedPluginGuid = Guid.Parse("677e8667-ef05-4d2a-88d0-3a920951ca8d");

    [Fact]
    public void ConfigPageEmbeddedResource_ExistsAndMatchesPluginGuid()
    {
        var pluginAssembly = typeof(Plugin).Assembly;
        var resourceName = $"{typeof(Plugin).Namespace}.Configuration.configPage.html";

        using var stream = pluginAssembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream);
        var html = reader.ReadToEnd();

        var match = Regex.Match(html, @"pluginUniqueId\s*:\s*'([^']+)'");
        Assert.True(match.Success, "configPage.html must define pluginUniqueId.");
        Assert.Equal(ExpectedPluginGuid.ToString(), match.Groups[1].Value, ignoreCase: true);
    }

    [Fact]
    public void ConfigPageEmbeddedResource_HandlesConfigLoadAndSaveErrors()
    {
        var pluginAssembly = typeof(Plugin).Assembly;
        var resourceName = $"{typeof(Plugin).Namespace}.Configuration.configPage.html";

        using var stream = pluginAssembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream);
        var html = reader.ReadToEnd();

        Assert.Contains(".catch(", html);
        Assert.Contains("Dashboard.hideLoadingMsg()", html);
        Assert.Contains("episodeOrder", html);
        Assert.Contains("feedEpisodeOrder", html);
        Assert.Contains("descriptionTruncationMode", html);
        Assert.Contains("maxDescriptionLength", html);
    }

    [Fact]
    public void PluginConfiguration_DefaultsAndXmlRoundTrip_Work()
    {
        var config = new PluginConfiguration();
        Assert.Equal("/config/data/podcasts", config.LibraryPath);
        Assert.Equal("newestFirst", config.EpisodeOrder);
        Assert.Equal("none", config.DescriptionTruncationMode);
        Assert.Equal(300, config.MaxDescriptionLength);
        Assert.Empty(config.PodcastFeeds);

        config.EpisodeOrder = "oldestFirst";
        config.DescriptionTruncationMode = "firstParagraph";
        config.MaxDescriptionLength = 250;
        config.PodcastFeeds.Add(new PodcastFeed
        {
            Id = "feed-1",
            Url = "https://podcasts.apple.com/us/podcast/die-ern%C3%A4hrungs-docs-essen-als-medizin/id1665195167",
            CustomName = "Ernährungs-Docs",
            Enabled = true,
            EnableAutoCleanup = null,
            DaysToKeepEpisodes = 14,
            EpisodeOrder = "newestFirst"
        });

        var serializer = new XmlSerializer(typeof(PluginConfiguration));
        using var writer = new StringWriter();
        serializer.Serialize(writer, config);

        using var reader = new StringReader(writer.ToString());
        var deserialized = Assert.IsType<PluginConfiguration>(serializer.Deserialize(reader));

        Assert.Equal("oldestFirst", deserialized.EpisodeOrder);
        Assert.Equal("firstParagraph", deserialized.DescriptionTruncationMode);
        Assert.Equal(250, deserialized.MaxDescriptionLength);
        Assert.Single(deserialized.PodcastFeeds);
        Assert.Equal("feed-1", deserialized.PodcastFeeds[0].Id);
        Assert.Equal("Ernährungs-Docs", deserialized.PodcastFeeds[0].CustomName);
        Assert.True(deserialized.PodcastFeeds[0].Enabled);
        Assert.Null(deserialized.PodcastFeeds[0].EnableAutoCleanup);
        Assert.Equal(14, deserialized.PodcastFeeds[0].DaysToKeepEpisodes);
        Assert.Equal("newestFirst", deserialized.PodcastFeeds[0].EpisodeOrder);
    }
}
