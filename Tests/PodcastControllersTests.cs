using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Jellyfin.Plugin.Podcast.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Podcast.Tests;

public class PodcastControllersTests
{
    [Fact]
    public void CleanupLibraryDirectory_DeletesSeasonEpisodeFilesAndKeepsMetadata()
    {
        var tempDir = Directory.CreateTempSubdirectory("jellypodcast-ctrl-cleanup");
        try
        {
            var podcastDir = Path.Combine(tempDir.FullName, "My Podcast");
            var seasonDir = Path.Combine(podcastDir, "Season 1");
            Directory.CreateDirectory(seasonDir);

            var tvShowNfo = Path.Combine(podcastDir, "tvshow.nfo");
            var folderJpg = Path.Combine(podcastDir, "folder.jpg");
            File.WriteAllText(tvShowNfo, "<tvshow />");
            File.WriteAllText(folderJpg, "cover");

            File.WriteAllText(Path.Combine(seasonDir, "2026-12-01 - Ep1.strm"), "http://localhost");
            File.WriteAllText(Path.Combine(seasonDir, "2026-12-01 - Ep1.nfo"), "<episodedetails />");
            File.WriteAllText(Path.Combine(seasonDir, "2026-12-01 - Ep1.audiourl"), "https://cdn/ep1.mp3");
            File.WriteAllText(Path.Combine(seasonDir, "2026-12-01 - Ep1-thumb.jpg"), "thumb");

            var deleted = PodcastCleanupController.CleanupLibraryDirectory(tempDir.FullName, NullLogger.Instance);

            Assert.Equal(4, deleted);
            Assert.Empty(Directory.GetFiles(seasonDir));
            Assert.True(File.Exists(tvShowNfo));
            Assert.True(File.Exists(folderJpg));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void CleanupEpisodes_WithoutPluginInstance_ReturnsServerError()
    {
        var controller = new PodcastCleanupController(NullLogger<PodcastCleanupController>.Instance);

        var result = controller.CleanupEpisodes();

        var statusResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, statusResult.StatusCode);
    }

    [Fact]
    public async Task StreamEpisode_MissingDirectoryAudioUrlOrArtwork_ReturnsNotFound()
    {
        var controller = new PodcastStreamController(NullLogger<PodcastStreamController>.Instance);

        // Invalid base64 returns 500
        var invalidResult = await controller.StreamEpisode("not-valid-base64!");
        var invalidStatus = Assert.IsType<ObjectResult>(invalidResult);
        Assert.Equal(500, invalidStatus.StatusCode);

        // Non-existent path returns 404
        var missingPathId = Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));
        Assert.IsType<NotFoundObjectResult>(await controller.StreamEpisode(missingPathId));

        var tempDir = Directory.CreateTempSubdirectory("jellypodcast-stream-test");
        try
        {
            var seasonDir = Path.Combine(tempDir.FullName, "Podcast", "Season 1");
            Directory.CreateDirectory(seasonDir);
            var audioUrlPath = Path.Combine(seasonDir, "ep.audiourl");
            var audioUrlId = Convert.ToBase64String(Encoding.UTF8.GetBytes(audioUrlPath));

            // Directory exists but no .audiourl -> 404
            Assert.IsType<NotFoundObjectResult>(await controller.StreamEpisode(audioUrlId));

            // .audiourl exists but no artwork -> 404
            await File.WriteAllTextAsync(audioUrlPath, "https://cdn.example.com/ep.mp3");
            Assert.IsType<NotFoundObjectResult>(await controller.StreamEpisode(audioUrlId));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void FindThumbnailFile_UsesEpisodeThumbThenJpgThenPodcastFolderArt()
    {
        var tempDir = Directory.CreateTempSubdirectory("jellypodcast-thumb-test");
        try
        {
            var podcastDir = Path.Combine(tempDir.FullName, "Podcast");
            var seasonDir = Path.Combine(podcastDir, "Season 1");
            Directory.CreateDirectory(seasonDir);

            // 1. Podcast folder.jpg fallback
            var folderArt = Path.Combine(podcastDir, "folder.jpg");
            File.WriteAllText(folderArt, "folder");
            var audioUrlPath = Path.Combine(seasonDir, "2026-12-01 - episode.audiourl");
            Assert.Equal(folderArt, PodcastStreamController.FindThumbnailFile(audioUrlPath));

            // Episode-specific artwork takes priority over podcast artwork
            var episodeThumb = Path.Combine(seasonDir, "2026-12-01 - episode-thumb.jpg");
            File.WriteAllText(episodeThumb, "thumb");
            Assert.Equal(episodeThumb, PodcastStreamController.FindThumbnailFile(audioUrlPath));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void DecodeEpisodeIdAndBuildFfmpegArguments_ProduceExpectedValues()
    {
        var path = "/config/data/podcasts/Show/Season 1";
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(path));

        Assert.Equal(path, PodcastStreamController.DecodeEpisodeId(encoded));

        var unicodePath = "/config/data/podcasts/Ernährungs-Docs/Season 1/Episode.audiourl";
        var urlSafeEncoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(unicodePath))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        Assert.Equal(unicodePath, PodcastStreamController.DecodeEpisodeId(urlSafeEncoded));

        var args = PodcastStreamController.BuildFfmpegArguments("/tmp/thumb.jpg", "https://cdn.example.com/ep.mp3");
        Assert.Contains("-i \"/tmp/thumb.jpg\"", args);
        Assert.Contains("-i \"https://cdn.example.com/ep.mp3\"", args);
        Assert.Contains("-f webm pipe:1", args);
    }
}
