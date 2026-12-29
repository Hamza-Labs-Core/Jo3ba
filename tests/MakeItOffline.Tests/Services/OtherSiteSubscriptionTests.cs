using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using Check = MakeItOffline.Tests.Services.SubscriptionServiceTests.ChannelCheck;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Channels and playlists of sites other than YouTube: a video is stored under the address yt-dlp reports. The lists
/// are what <c>yt-dlp -J --flat-playlist</c> prints, with the fields that say where a video is.
/// </summary>
public sealed class OtherSiteSubscriptionTests : IDisposable
{
    private const string VimeoList = "https://vimeo.com/someone";
    private const string Vimeo = """
        {"_type":"playlist","id":"someone","webpage_url":"https://vimeo.com/someone","extractor_key":"VimeoUser","entries":[
          {"_type":"url","ie_key":"Vimeo","id":"76979871","title":"One","url":"https://vimeo.com/76979871"},
          {"_type":"url","ie_key":"Vimeo","id":"22439234","title":"Two","url":"https://vimeo.com/22439234"}]}
        """;

    private const string Twitch = """
        {"_type":"playlist","id":"someone","webpage_url":"https://www.twitch.tv/someone/videos","extractor_key":"TwitchVideos","entries":[
          {"_type":"url_transparent","ie_key":"TwitchVod","id":"v2101234567","title":"Stream","url":"https://www.twitch.tv/videos/2101234567"}]}
        """;

    // The API address is no page; the page is in webpage_url
    private const string SoundCloud = """
        {"_type":"playlist","id":"1","webpage_url":"https://soundcloud.com/someone/tracks","extractor_key":"SoundcloudUser","entries":[
          {"_type":"url","ie_key":"Soundcloud","id":"62986583","title":"Track","url":"https://api.soundcloud.com/tracks/62986583",
           "webpage_url":"https://soundcloud.com/someone/track"}]}
        """;

    // No ID in the list
    private const string Rumble = """
        {"_type":"playlist","id":"someone","webpage_url":"https://rumble.com/c/someone","extractor_key":"RumbleChannel","entries":[
          {"_type":"url","ie_key":"Rumble","url":"https://rumble.com/v2abcd-a-title.html"}]}
        """;

    // Complete entries: url is a media file with a signature
    private const string Complete = """
        {"_type":"playlist","id":"show","webpage_url":"https://example.org/show","extractor_key":"Example","entries":[
          {"id":"e1","title":"Episode 1","url":"https://cdn.example.org/e1.mp4?sig=abc","webpage_url":"https://example.org/show/e1","extractor_key":"Example"},
          null,
          {"id":"e2","title":"Episode 2","webpage_url":"https://example.org/show/e2","extractor_key":"Example"}]}
        """;

    // A page with two video elements: yt-dlp gives both the address of the page
    private const string Page = """
        {"_type":"playlist","id":"two","webpage_url":"https://example.org/two.html","extractor_key":"Generic","entries":[
          {"id":"two-1","title":"Two clips (1)","url":"https://example.org/a.mp4","webpage_url":"https://example.org/two.html","extractor_key":"HTML5MediaEmbed"},
          {"id":"two-2","title":"Two clips (2)","url":"https://example.org/b.mp4","webpage_url":"https://example.org/two.html","extractor_key":"HTML5MediaEmbed"}]}
        """;

    // A page with a YouTube player
    private const string Embed = """
        {"_type":"playlist","id":"embeds","webpage_url":"https://example.org/embeds.html","extractor_key":"Generic","entries":[
          {"_type":"url","ie_key":"Youtube","url":"https://www.youtube.com/embed/dQw4w9WgXcQ"}]}
        """;

    private const string YouTube = """
        {"_type":"playlist","id":"UCaaaaaaaaaaaaaaaaaaaaaa","webpage_url":"https://www.youtube.com/@someone/videos","extractor_key":"YoutubeTab","entries":[
          {"_type":"url","ie_key":"Youtube","id":"dQw4w9WgXcQ","title":"Video","url":"https://www.youtube.com/watch?v=dQw4w9WgXcQ"},
          {"_type":"url","ie_key":"Youtube","id":"jNQXAC9IVRw","title":"Short","url":"https://www.youtube.com/shorts/jNQXAC9IVRw"}]}
        """;

    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads", TrackRemovedVideos = true };
    private string _list = Vimeo;

    /// <summary>The lists of other addresses than the one that is checked; an empty one cannot be read.</summary>
    private readonly Dictionary<string, string> _lists = [];
    private readonly List<string> _fetched = [];
    private readonly List<string> _removedFromQueue = [];

    public OtherSiteSubscriptionTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(_factory);
        _playlists = new PlaylistRepository(_factory);
        _videos = new VideoRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private static VideoData Read(string json) => JsonConvert.DeserializeObject<VideoData>(json, VideoDataJson.Settings)!;

    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
    {
        FetchHandler = (url, _, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            _fetched.Add(url);
            var list = _lists.GetValueOrDefault(url, _list);
            return Task.FromResult(list.Length == 0
                ? new RunResult<VideoData>(false, ["ERROR: HTTP Error 404: Not Found"], null!)
                : new RunResult<VideoData>(true, [], Read(list)));
        }
    })
    {
        RemoveEndedDownload = url =>
        {
            _removedFromQueue.Add(url);
            return Task.CompletedTask;
        }
    };

    private async Task<int> AddSourceAsync(string url, bool playlist) => playlist
        ? (await _playlists.AddAsync(new Playlist { Url = url, Name = "List", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id
        : (await _channels.AddAsync(new Channel { Url = url, Name = "Channel", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;

    private async Task<(List<Video> Found, string Output)> CheckAsync(int id, bool playlist = false, Check check = Check.Streaming)
    {
        var service = Service();
        if (check == Check.Background)
            return ((playlist ? await service.CheckPlaylistForNewVideosAsync(id) : await service.CheckChannelForNewVideosAsync(id)).ToList(), "");
        var result = (check, playlist) switch
        {
            (Check.Details, false) => await service.CheckChannelForNewVideosWithDetailsAsync(id),
            (Check.Details, true) => await service.CheckPlaylistForNewVideosWithDetailsAsync(id),
            (_, false) => await service.CheckChannelForNewVideosStreamingAsync(id, _ => { }),
            _ => await service.CheckPlaylistForNewVideosStreamingAsync(id, _ => { })
        };
        result.ErrorMessage.Should().BeNull();
        return (result.NewVideos.ToList(), string.Join("\n", result.ToolOutput));
    }

    private async Task<List<Video>> StoredAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.AsNoTracking().Include(v => v.PlaylistVideos).OrderBy(v => v.Id).ToListAsync();
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task EveryCheck_ShouldStoreAndQueueTheSitesOwnAddress_AndFindItAgain(Check check, bool playlist)
    {
        var id = await AddSourceAsync(VimeoList, playlist);
        string[] expected = ["https://vimeo.com/76979871", "https://vimeo.com/22439234"];

        (await CheckAsync(id, playlist, check)).Found.Select(v => v.Url).Should().Equal(expected);
        (await CheckAsync(id, playlist, check)).Found.Select(v => v.Url).Should().Equal(expected);

        var stored = await StoredAsync();
        stored.Select(v => v.Url).Should().Equal(expected);
        if (playlist)
            stored.Should().OnlyContain(v => v.PlaylistVideos.Count == 1);
        (await _videos.GetPendingDownloadsAsync(playlist ? null : id, playlist ? id : null)).Select(p => p.Url).Should().BeEquivalentTo(expected);
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task ADeletedVideo_ShouldStayAway_UntilItIsAddedOrLetBack(Check check, bool playlist)
    {
        const string deleted = "https://vimeo.com/76979871";
        const string other = "https://vimeo.com/22439234";
        var id = await AddSourceAsync(VimeoList, playlist);
        await CheckAsync(id, playlist, check);
        var video = (await StoredAsync()).Single(v => v.Url == deleted);
        await _videos.DeleteAsync(video.Id);
        // Another way of writing the same address
        await _videos.RememberDeletedAsync(["https://www.vimeo.com/76979871/", deleted]);

        var (found, output) = await CheckAsync(id, playlist, check);
        found.Select(v => v.Url).Should().Equal(other);
        (await StoredAsync()).Select(v => v.Url).Should().Equal(other);
        if (check != Check.Background)
            output.Should().Contain("Deleted from the library, skipped video: 76979871");

        // The user adds it again: it is an ordinary video of the library
        await _videos.AddAsync(new Video { Url = deleted, Title = "One" });
        (await _videos.GetDeletedKeysAsync()).Should().BeEmpty();
        (await CheckAsync(id, playlist, check)).Found.Should().HaveCount(2);

        // Settings lets checks find them all again
        await _videos.DeleteAsync((await StoredAsync()).Single(v => v.Url == deleted).Id);
        await _videos.RememberDeletedAsync([deleted]);
        (await _videos.ForgetDeletedAsync()).Should().Be(1);
        (await CheckAsync(id, playlist, check)).Found.Select(v => v.Url).Should().BeEquivalentTo(deleted, other);
    }

    [Fact]
    public async Task PendingOfFolders_ShouldBeTheVideosInThemselves_AndWithoutFoldersThoseOfNothing()
    {
        int folder, other;
        await using (var context = _factory.CreateDbContext())
        {
            var folders = new[] { new Folder { Name = "Talks" }, new Folder { Name = "Other" } };
            context.Folders.AddRange(folders);
            await context.SaveChangesAsync();
            (folder, other) = (folders[0].Id, folders[1].Id);
            var channel = new Channel { Url = VimeoList, Name = "Gone", IsSubscribed = false, VpnRoute = "West" };
            var refused = new Channel { Url = VimeoList + "2", Name = "Refused", IsSubscribed = true, DontDownload = true };
            var list = new Playlist { Url = VimeoList + "/list", Name = "List" };
            Video New(string name, int? inFolder = null, Channel? of = null, DownloadStatus status = DownloadStatus.Queued) =>
                new() { Url = "https://example.org/" + name, Title = name, FolderId = inFolder, Channel = of, Status = status };
            var listed = New("listed");
            context.AddRange(New("filed", folder), New("filed-of-channel", folder, channel), New("refused", folder, refused),
                New("done", folder, status: DownloadStatus.Complete), New("elsewhere", other), New("alone"), New("of-channel", null, channel),
                listed, new PlaylistVideo { Playlist = list, Video = listed });
            await context.SaveChangesAsync();
        }

        (await _videos.GetPendingOfFoldersAsync([folder])).Select(p => (p.Url, p.VpnRoute)).Should().BeEquivalentTo(new (string, string?)[]
        {
            ("https://example.org/filed", null), ("https://example.org/filed-of-channel", "West")
        });
        // Never what is left of a channel the user unsubscribed from
        (await _videos.GetPendingOfFoldersAsync(null)).Select(p => p.Url).Should().BeEquivalentTo(
            "https://example.org/filed", "https://example.org/elsewhere", "https://example.org/alone");
    }

    [Fact]
    public async Task ADeletedVideo_ShouldBeForgotten_WhenAnImportBringsItBack()
    {
        await _videos.RememberDeletedAsync(["https://vimeo.com/76979871", "https://vimeo.com/22439234"]);

        await _videos.AddBatchAsync([new Video { Url = "https://vimeo.com/76979871", Title = "One" }]);

        (await _videos.GetDeletedKeysAsync()).Should().Equal(SubscriptionEntries.KeyOf("https://vimeo.com/22439234"));
    }

    [Theory]
    [InlineData("https://www.twitch.tv/someone/videos", Twitch, "https://www.twitch.tv/videos/2101234567")]
    [InlineData("https://soundcloud.com/someone/tracks", SoundCloud, "https://soundcloud.com/someone/track")]
    [InlineData("https://rumble.com/c/someone", Rumble, "https://rumble.com/v2abcd-a-title.html")]
    [InlineData("https://example.org/show", Complete, "https://example.org/show/e1", "https://example.org/show/e2")]
    [InlineData("https://example.org/embeds.html", Embed, "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/@someone/videos", YouTube, "https://www.youtube.com/watch?v=dQw4w9WgXcQ", "https://www.youtube.com/watch?v=jNQXAC9IVRw")]
    public async Task ACheck_ShouldStoreTheAddressOfEachVideo(string url, string list, params string[] expected)
    {
        _list = list;
        var id = await AddSourceAsync(url, playlist: false);

        await CheckAsync(id);
        await CheckAsync(id);

        (await StoredAsync()).Select(v => v.Url).Should().Equal(expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVideoWithoutAnAddressOfItsOwn_ShouldBeSkipped_AndSaidInTheOutput(bool playlist)
    {
        _list = Page;
        var id = await AddSourceAsync("https://example.org/two.html", playlist);

        var (found, output) = await CheckAsync(id, playlist);

        found.Should().BeEmpty();
        (await StoredAsync()).Should().BeEmpty();
        output.Should().Contain("Skipped, the list gives no address of its own: two-1").And.Contain("two-2");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWrongYouTubeAddress_ShouldBeCorrected_OnTheSameVideo(bool playlist)
    {
        var id = await AddSourceAsync(VimeoList, playlist);
        var wrong = await AddWrongAsync(id, playlist, "76979871", v =>
        {
            v.Status = DownloadStatus.Failed;
            v.ErrorMessage = "[VideoUnavailable] Video unavailable";
            v.IsMissing = true;
            v.MissingReason = MissingVideoDetector.UnavailableOnlineReason;
            v.IsFavorite = true;
        });

        var (found, _) = await CheckAsync(id, playlist);

        found.Select(v => v.Url).Should().Equal("https://vimeo.com/76979871", "https://vimeo.com/22439234");
        var stored = await StoredAsync();
        stored.Should().HaveCount(2);
        stored[0].Should().Match<Video>(v => v.Id == wrong.Id && v.Url == "https://vimeo.com/76979871" &&
            v.Status == DownloadStatus.Queued && v.ErrorMessage == null && !v.IsMissing && v.MissingReason == null && v.IsFavorite);
        (await _videos.GetPendingDownloadsAsync(playlist ? null : id, playlist ? id : null)).Should().HaveCount(2);
    }

    [Fact]
    public async Task AWrongAddress_ShouldNotBecomeASecondCopy_WhenTheVideoIsInTheLibraryAlready()
    {
        var id = await AddSourceAsync(VimeoList, playlist: false);
        var right = await _videos.AddAsync(new Video
        {
            Url = "https://player.vimeo.com/video/76979871",
            Title = "Imported",
            ChannelId = id,
            Status = DownloadStatus.Complete,
            FilePath = "/tmp/downloads/one.mp4"
        });
        var wrong = await AddWrongAsync(id, false, "76979871");

        var (found, _) = await CheckAsync(id);

        found.Select(v => v.Url).Should().Equal("https://vimeo.com/22439234");
        var stored = await StoredAsync();
        stored.Should().HaveCount(3);
        stored.Single(v => v.Id == right.Id).Should().Match<Video>(v => v.IsDownloaded && v.FilePath == "/tmp/downloads/one.mp4" && !v.IsMissing);
        stored.Single(v => v.Id == wrong.Id).IsMissing.Should().BeTrue("its address does not exist, so it is not downloaded again and again");
        (await _videos.GetPendingDownloadsAsync(null, null)).Select(p => p.Url).Should().Equal("https://vimeo.com/22439234");
    }

    [Theory]
    [InlineData("downloaded")]
    [InlineData("other channel")]
    [InlineData("other video")]
    public async Task OtherVideosWithAYouTubeAddress_ShouldStay(string which)
    {
        var id = await AddSourceAsync(VimeoList, playlist: false);
        var other = await AddSourceAsync("https://www.youtube.com/@other", playlist: false);
        var video = await AddWrongAsync(which == "other channel" ? other : id, false, which == "other video" ? "dQw4w9WgXcQ" : "76979871", v =>
        {
            if (which == "downloaded")
                (v.Status, v.FilePath) = (DownloadStatus.Complete, "/tmp/downloads/one.mp4");
        });

        await CheckAsync(id);

        var stored = (await StoredAsync()).Single(v => v.Id == video.Id);
        stored.Url.Should().Be(video.Url);
        stored.IsMissing.Should().BeFalse();
        stored.FilePath.Should().Be(video.FilePath);
    }

    [Fact]
    public async Task AWrongAddress_ShouldWaitForTheNextCheck_WhileItIsInTheQueue()
    {
        var id = await AddSourceAsync(VimeoList, playlist: false);
        var wrong = await AddWrongAsync(id, false, "76979871");
        await using (var context = _factory.CreateDbContext())
        {
            context.DownloadQueue.Add(new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = wrong.Url, Status = DownloadStatus.Queued });
            await context.SaveChangesAsync();
        }

        await CheckAsync(id);
        (await StoredAsync()).Select(v => v.Url).Should().Equal(wrong.Url, "https://vimeo.com/22439234");

        await using (var context = _factory.CreateDbContext())
            await context.DownloadQueue.ExecuteDeleteAsync();
        await CheckAsync(id);
        (await StoredAsync()).Select(v => v.Url).Should().Equal("https://vimeo.com/76979871", "https://vimeo.com/22439234");
    }

    [Theory]
    [InlineData(Vimeo, VimeoList, false)]
    [InlineData(Vimeo, VimeoList, true)]
    [InlineData(Complete, "https://example.org/show", false)]
    [InlineData(Complete, "https://example.org/show", true)]
    public async Task ADownloadedVideo_ShouldBeMarkedWhenItIsNoLongerListed_AndUnmarkedWhenItIsBack(string list, string url, bool playlist)
    {
        _list = list;
        var id = await AddSourceAsync(url, playlist);
        await CheckAsync(id, playlist);
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, DownloadStatus.Complete).SetProperty(v => v.FilePath, "/tmp/downloads/a.mp4"));

        var data = JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(list)!;
        ((Newtonsoft.Json.Linq.JArray)data["entries"]!).Last!.Remove();
        _list = data.ToString();
        await CheckAsync(id, playlist);
        (await StoredAsync()).Select(v => v.IsMissing).Should().Equal(false, true);

        _list = list;
        await CheckAsync(id, playlist);
        (await StoredAsync()).Should().OnlyContain(v => !v.IsMissing);
    }

    [Fact]
    public async Task AVideoAddedFromAnotherFormOfItsAddress_ShouldBeRecognised()
    {
        var pasted = await _videos.AddAsync(new Video { Url = "https://player.vimeo.com/video/76979871", Title = "Pasted", Status = DownloadStatus.Queued });
        var id = await AddSourceAsync(VimeoList, playlist: false);

        await CheckAsync(id);

        var stored = await StoredAsync();
        stored.Select(v => v.Url).Should().Equal("https://player.vimeo.com/video/76979871", "https://vimeo.com/22439234");
        stored.Single(v => v.Id == pasted.Id).ChannelId.Should().Be(id);
    }

    [Theory]
    // youtube-dl and some extractors give only the ID of a YouTube video
    [InlineData("""{"_type":"url","id":"dQw4w9WgXcQ","url":"dQw4w9WgXcQ","ie_key":"Youtube"}""", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("""{"_type":"url","url":"https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ","ie_key":"Youtube"}""", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("""{"_type":"url_transparent","id":"article-7","url":"https://youtu.be/dQw4w9WgXcQ","ie_key":"Youtube"}""", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("""{"_type":"url","id":"PL123","url":"https://www.youtube.com/playlist?list=PL123","ie_key":"YoutubeTab"}""", "https://www.youtube.com/playlist?list=PL123")]
    [InlineData("""{"_type":"url","id":"7","url":"kaltura:1:7","ie_key":"Kaltura"}""", "")]
    [InlineData("""{"id":"7","url":"https://cdn.example.org/7.mp4"}""", "")]
    [InlineData("""{"id":"7"}""", "")]
    // A YouTube video on another site's page, of which the list gives only the ID
    [InlineData("""{"_type":"url","id":"dQw4w9WgXcQ","ie_key":"Youtube"}""", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("""{"id":"dQw4w9WgXcQ","ie_key":"Youtube","extractor_key":"Other"}""", "")]
    public void AnEntryOfAnotherSite_ShouldGetTheAddressItCanBeDownloadedFrom(string entry, string expected)
    {
        var list = Read($$"""{"_type":"playlist","entries":[{{entry}}]}""");

        SubscriptionEntries.Prepare(list, "https://example.org/list");

        list.Entries.Single().WebpageUrl.Should().Be(expected);
    }

    [Fact]
    public async Task AChannelWithAddressesOnTwoSites_ShouldKeepEachSitesAddress()
    {
        var channel = await _channels.AddAsync(new Channel { Url = VimeoList, Name = "Both", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        channel.ExtraUrls = "https://www.youtube.com/@someone/videos";
        await _channels.UpdateAsync(channel);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
        {
            FetchHandler = (url, _, _) => Task.FromResult(new RunResult<VideoData>(true, [],
                Read(url == VimeoList ? Vimeo : YouTube)))
        });

        await service.CheckChannelForNewVideosAsync(channel.Id);

        (await StoredAsync()).Select(v => v.Url).Should().Equal("https://vimeo.com/76979871", "https://vimeo.com/22439234",
            "https://www.youtube.com/watch?v=dQw4w9WgXcQ", "https://www.youtube.com/watch?v=jNQXAC9IVRw");
    }

    [Fact]
    public void TheDetails_ShouldNameTheExtractorOfAListedVideo()
    {
        var data = JsonConvert.DeserializeObject<VideoData>(Vimeo, VideoDataJson.Settings)!;

        data.ExtractorKey.Should().Be("VimeoUser");
        data.Entries.Should().OnlyContain(e => e.ExtractorKey == "Vimeo");
    }

    private const string Smuggle = "#__youtubedl_smuggle=";

    private static string OneVideo(string url) =>
        $$"""{"_type":"playlist","id":"l","webpage_url":"https://example.org/list","entries":[{"_type":"url","ie_key":"Example","id":"7","title":"Seven","url":"{{url}}"}]}""";

    [Theory]
    [InlineData("downloaded")]
    [InlineData("pending")]
    [InlineData("failed")]
    [InlineData("in the queue")]
    public async Task WhatYtDlpAddsToAnAddress_ShouldNotMakeItAnotherVideo_WhenItChanges(string state)
    {
        const string first = "https://example.org/v/7" + Smuggle + "%7B%22a%22%3A+1%7D";
        const string second = "https://example.org/v/7" + Smuggle + "%7B%22a%22%3A+2%7D";
        var id = await AddSourceAsync("https://example.org/list", playlist: false);
        _list = OneVideo(first);
        await CheckAsync(id);
        (await StoredAsync()).Single().Url.Should().Be(first, "yt-dlp needs all of it");
        await using (var context = _factory.CreateDbContext())
        {
            if (state == "downloaded")
                await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, DownloadStatus.Complete).SetProperty(v => v.FilePath, "/tmp/downloads/7.mp4"));
            if (state is "failed" or "in the queue")
            {
                context.DownloadQueue.Add(new DownloadQueueItem
                {
                    QueueId = Guid.NewGuid(),
                    Url = first,
                    Status = state == "failed" ? DownloadStatus.Failed : DownloadStatus.Queued
                });
                await context.SaveChangesAsync();
            }
        }

        _list = OneVideo(second);
        var (found, output) = await CheckAsync(id);

        var stored = (await StoredAsync()).Single();
        stored.Url.Should().Be(state is "downloaded" or "in the queue" ? first : second);
        stored.IsMissing.Should().BeFalse();
        output.Should().NotContain("no longer listed");
        found.Should().HaveCount(state == "downloaded" ? 0 : 1);
        await using var after = _factory.CreateDbContext();
        (await after.DownloadQueue.CountAsync()).Should().Be(state == "in the queue" ? 1 : 0);
        _removedFromQueue.Should().Equal(state is "pending" or "failed" ? [first] : Array.Empty<string>());
    }

    [Fact]
    public async Task AnAddressWithAnotherAddedPart_ShouldBeFoundWithTheIndex()
    {
        var commands = new List<string>();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString)
            .LogTo(commands.Add, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]).Options;
        var videos = new VideoRepository(new TestDbContextFactory(options));
        await _videos.AddAsync(new Video { Url = "https://example.org/v/7" + Smuggle + "1", Title = "Seven", Status = DownloadStatus.Queued });

        await videos.CheckSubscriptionEntryAsync("7", false, null, "https://example.org/v/7" + Smuggle + "2");

        var query = commands.Single(c => c.Contains(">=", StringComparison.Ordinal));
        query = query[query.IndexOf("SELECT", StringComparison.Ordinal)..];
        await using var command = _connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + System.Text.RegularExpressions.Regex.Replace(query, @"@\w+", "'x'");
        await using var reader = await command.ExecuteReaderAsync();
        var plan = new List<string>();
        while (await reader.ReadAsync())
            plan.Add(reader.GetString(3));
        plan.Should().Contain(step => step.StartsWith("SEARCH") && step.Contains("Url>?")).And.NotContain(step => step.StartsWith("SCAN"));
    }

    [Fact]
    public void VideosWithoutAnId_ShouldEachGetTheirOwn_ThatCanNameAFile()
    {
        static string[] Ids(string added) => Prepared($$"""
            {"_type":"playlist","entries":[
              {"_type":"url","url":"https://cdn.example.org/ep1/media.mp3"},
              {"_type":"url","url":"https://cdn.example.org/ep2/media.mp3"},
              {"_type":"url","url":"https://cdn.example.org/play?file=a/b:c*d&t={{new string('9', 300)}}"},
              {"_type":"url","url":"https://cdn.example.org/play?file=x{{added}}"}]}
            """).Select(e => e.ID).ToArray();

        var ids = Ids(Smuggle + "1");

        ids.Should().OnlyHaveUniqueItems().And.OnlyContain(id => System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,80}$"));
        ids[0].Should().StartWith("media_mp3-");
        Ids(Smuggle + "2").Should().Equal(ids, "the picture file of a video is found by its ID at the next check");
    }

    private static VideoData[] Prepared(string json)
    {
        var list = Read(json);
        SubscriptionEntries.Prepare(list, "https://example.org/list");
        return list.Entries;
    }

    [Theory]
    [InlineData(DownloadStatus.Failed)]
    [InlineData(DownloadStatus.Cancelled)]
    public async Task ACorrectedAddress_ShouldTakeItsEndedDownloadsOutOfTheQueue(DownloadStatus status)
    {
        var id = await AddSourceAsync(VimeoList, playlist: false);
        var wrong = await AddWrongAsync(id, false, "76979871", v => v.Status = DownloadStatus.Failed);
        const string other = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
        await using (var context = _factory.CreateDbContext())
        {
            context.DownloadQueue.AddRange(
                new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = wrong.Url, Status = status },
                new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = other, Status = status });
            await context.SaveChangesAsync();
        }

        await CheckAsync(id);

        await using var after = _factory.CreateDbContext();
        (await after.DownloadQueue.Select(q => q.Url).ToListAsync()).Should().Equal(other);
        _removedFromQueue.Should().Equal(wrong.Url);
    }

    [Fact]
    public async Task AWrongAddress_ShouldBeCorrected_InAChannelThatAlsoHasAYouTubeAddress()
    {
        var channel = await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@someone/videos", Name = "Both", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        channel.ExtraUrls = VimeoList;
        await _channels.UpdateAsync(channel);
        _list = YouTube;
        _lists[VimeoList] = Vimeo;
        var wrong = await AddWrongAsync(channel.Id, false, "76979871");
        var right = await AddWrongAsync(channel.Id, false, "dQw4w9WgXcQ");

        await CheckAsync(channel.Id);

        var stored = await StoredAsync();
        stored.Should().HaveCount(4);
        stored.Single(v => v.Id == wrong.Id).Url.Should().Be("https://vimeo.com/76979871");
        stored.Single(v => v.Id == right.Id).Url.Should().Be(right.Url);
    }

    private const string Artist = "https://someone.bandcamp.com/";

    // An artist's page names neither an extractor nor an ID; a Twitch collection has both
    private const string WithLists = """
        {"_type":"playlist","id":"someone","webpage_url":"https://someone.bandcamp.com/","extractor_key":"BandcampUser","entries":[
          {"_type":"url","url":"https://someone.bandcamp.com/track/single"},
          {"_type":"url","url":"https://someone.bandcamp.com/album/first"},
          {"_type":"url","ie_key":"TwitchCollection","id":"wlDCoH0zEBZZbQ","title":"Best of","url":"https://www.twitch.tv/collections/wlDCoH0zEBZZbQ"},
          {"_type":"url","url":"https://someone.bandcamp.com/track/last"}]}
        """;

    private const string Album = """
        {"_type":"playlist","id":"first","title":"First","webpage_url":"https://someone.bandcamp.com/album/first","extractor_key":"BandcampAlbum","entries":[
          {"_type":"url","ie_key":"Bandcamp","id":"11","title":"A","url":"https://someone.bandcamp.com/track/a"},
          {"_type":"url","ie_key":"Bandcamp","id":"12","title":"Single","url":"https://someone.bandcamp.com/track/single"},
          {"_type":"url","ie_key":"Bandcamp","id":"13","title":"B","url":"https://someone.bandcamp.com/track/b"}]}
        """;

    private const string Collection = """
        {"_type":"playlist","id":"wlDCoH0zEBZZbQ","webpage_url":"https://www.twitch.tv/collections/wlDCoH0zEBZZbQ","extractor_key":"TwitchCollection","entries":[
          {"_type":"url","ie_key":"TwitchVod","id":"v2101234567","title":"Stream","url":"https://www.twitch.tv/videos/2101234567"},
          {"_type":"url","ie_key":"TwitchCollection","id":"inner","title":"Inner","url":"https://www.twitch.tv/collections/inner"}]}
        """;

    private const string AlbumUrl = "https://someone.bandcamp.com/album/first";
    private const string CollectionUrl = "https://www.twitch.tv/collections/wlDCoH0zEBZZbQ";

    private async Task<int> AddArtistAsync(bool playlist = false)
    {
        _list = WithLists;
        _lists[AlbumUrl] = Album;
        _lists[CollectionUrl] = Collection;
        return await AddSourceAsync(Artist, playlist);
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task AListInAList_ShouldBeReplacedByItsVideos(Check check, bool playlist)
    {
        var id = await AddArtistAsync(playlist);

        var (found, output) = await CheckAsync(id, playlist, check);
        await CheckAsync(id, playlist, check);

        string[] expected =
        [
            "https://someone.bandcamp.com/track/single", "https://someone.bandcamp.com/track/a", "https://someone.bandcamp.com/track/b",
            "https://www.twitch.tv/videos/2101234567", "https://someone.bandcamp.com/track/last"
        ];
        found.Select(v => v.Url).Should().Equal(expected);
        (await StoredAsync()).Select(v => v.Url).Should().Equal(expected);
        if (check != Check.Background)
        {
            output.Should().Contain("List Best of: 1 videos").And.Contain("Skipped list inside the list Best of: Inner").And.Contain("[5/5]");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListThatCannotBeRead_ShouldBeSkipped_AndItsVideosAreStillListed(bool playlist)
    {
        var id = await AddArtistAsync(playlist);
        _lists[CollectionUrl] = Album.Replace("/track/", "/track/2-");
        await CheckAsync(id, playlist);
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, DownloadStatus.Complete).SetProperty(v => v.FilePath, "/tmp/downloads/a.mp4"));

        _lists[CollectionUrl] = "";
        var (_, output) = await CheckAsync(id, playlist);

        output.Should().Contain("Skipped list, it could not be read: Best of - ").And.Contain("404");
        var stored = await StoredAsync();
        stored.Should().HaveCount(7).And.OnlyContain(v => !v.IsMissing);

        // Read again, and without one of its videos
        _lists[CollectionUrl] = Album.Replace("/track/", "/track/2-").Replace("/track/2-b", "/track/2-c");
        await CheckAsync(id, playlist);
        (await StoredAsync()).Where(v => v.IsMissing).Select(v => v.Url).Should().Equal("https://someone.bandcamp.com/track/2-b");
    }

    [Fact]
    public async Task Lists_ShouldNotBeRead_OnceTheCheckHasItsMostNewVideos()
    {
        var id = await AddArtistAsync();
        await using (var context = _factory.CreateDbContext())
            await context.Channels.ExecuteUpdateAsync(s => s.SetProperty(c => c.MaxNewDownloads, 3));

        var (found, output) = await CheckAsync(id);

        found.Should().HaveCount(3);
        _fetched.Should().Equal(Artist, AlbumUrl);
        output.Should().Contain("Took the most new videos for one check");
    }

    [Fact]
    public async Task Lists_ShouldNotBeRead_AfterTheKnownVideos_ButThoseOfTheNextAddressAre()
    {
        _settings.TrackRemovedVideos = false;
        _settings.StopCheckAfterKnownVideos = 2;
        const string label = "https://label.bandcamp.com/";
        var id = await AddArtistAsync();
        await CheckAsync(id);
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, DownloadStatus.Complete).SetProperty(v => v.FilePath, "/tmp/downloads/a.mp4"));
        var channel = (await _channels.GetByIdAsync(id))!;
        channel.ExtraUrls = label;
        await _channels.UpdateAsync(channel);
        await using (var context = _factory.CreateDbContext()) // an earlier check got through both addresses
            await context.Channels.ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadList, (string?)null));
        _lists[label] = """
            {"_type":"playlist","id":"label","webpage_url":"https://label.bandcamp.com/","entries":[
              {"_type":"url","url":"https://label.bandcamp.com/album/other"}]}
            """;
        _lists["https://label.bandcamp.com/album/other"] = Album.Replace("someone", "label");
        _fetched.Clear();

        var (found, _) = await CheckAsync(id);

        _fetched.Should().Equal(Artist, label, AlbumUrl, "https://label.bandcamp.com/album/other");
        found.Should().HaveCount(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASourceThatAddsNoVideos_ShouldDownloadEachVideoFromItsOwnAddress_AndOpenItsLists(bool playlist)
    {
        var id = await AddArtistAsync(playlist);
        var listed = (await CheckAsync(id, playlist)).Found.Select(v => v.Url).ToList();
        await using (var context = _factory.CreateDbContext())
        {
            await context.PlaylistVideos.ExecuteDeleteAsync();
            await context.Videos.ExecuteDeleteAsync();
            await context.Channels.ExecuteUpdateAsync(s => s.SetProperty(x => x.DontAddVideos, true));
            await context.Playlists.ExecuteUpdateAsync(s => s.SetProperty(x => x.DontAddVideos, true));
        }

        var (found, _) = await CheckAsync(id, playlist);

        listed.Should().HaveCountGreaterThan(3).And.OnlyContain(url => !url.Contains("youtube.com"));
        found.Select(v => v.Url).Should().Equal(listed);
        found.Should().OnlyContain(v => v.Unlisted != null);
        (await StoredAsync()).Should().BeEmpty();

        // One that was downloaded is known again, also when yt-dlp adds something else to its address
        await _videos.AddUnlistedDownloadAsync(listed[0] + Smuggle + "%7B%22a%22%3A+1%7D", found[0].Unlisted!);
        (await CheckAsync(id, playlist)).Found.Select(v => v.Url).Should().Equal(listed.Skip(1));
    }

    [Fact]
    public async Task ACancelledCheck_ShouldNotReadTheNextList()
    {
        var id = await AddArtistAsync();
        _lists[AlbumUrl] = "";
        using var cancel = new System.Threading.CancellationTokenSource();

        var check = async () => await Service().CheckChannelForNewVideosStreamingAsync(id, line =>
        {
            if (line.Contains("could not be read", StringComparison.Ordinal))
                cancel.Cancel();
        }, cancel.Token);

        await check.Should().ThrowAsync<OperationCanceledException>();
        _fetched.Should().Equal(Artist, AlbumUrl);
    }

    [Theory]
    [InlineData("""{"id":"s1","title":"One","webpage_url":"https://example.org/show/s1","extractor_key":"ExampleShow"}""")]
    // The parts of one video
    [InlineData("""{"_type":"multi_video","id":"s1","entries":[{"id":"p1"},{"id":"p2"}]}""")]
    public async Task AVideoWhoseExtractorSoundsLikeAList_ShouldBeStored_AndTheOthersAreNotOpened(string details)
    {
        _list = """
            {"_type":"playlist","id":"l","webpage_url":"https://example.org/list","entries":[
              {"_type":"url","ie_key":"ExampleShow","id":"s1","title":"One","url":"https://example.org/show/s1"},
              {"_type":"url","ie_key":"ExampleShow","id":"s2","title":"Two","url":"https://example.org/show/s2"}]}
            """;
        _lists["https://example.org/show/s1"] = details;
        var id = await AddSourceAsync("https://example.org/list", playlist: false);

        await CheckAsync(id);

        (await StoredAsync()).Select(v => v.Url).Should().Equal("https://example.org/show/s1", "https://example.org/show/s2");
        _fetched.Should().Equal("https://example.org/list", "https://example.org/show/s1");
    }

    [Theory]
    [InlineData("BandcampAlbum", "https://example.org/x", true)]
    [InlineData("BilibiliSeriesList", "https://example.org/x", true)]
    [InlineData("YoutubeTab", "https://www.youtube.com/playlist?list=PL123", true)]
    [InlineData("SoundcloudSet", "https://soundcloud.com/a/sets/b", true)]
    [InlineData("TwitchVod", "https://www.twitch.tv/videos/1", false)]
    [InlineData("Vimeo", "https://vimeo.com/album/1/video/2", false)]
    [InlineData("", "https://a.bandcamp.com/album/b?from=x", true)]
    [InlineData("", "https://a.bandcamp.com/track/album", false)]
    [InlineData("", "https://example.org/series/one/episode-1", false)]
    public void AList_ShouldBeRecognised(string extractor, string url, bool expected) =>
        SubscriptionEntries.IsList(new VideoData { ResultType = MetadataType.Url, ExtractorKey = extractor, Url = url, ID = "1" }).Should().Be(expected);

    private async Task<Video> AddWrongAsync(int sourceId, bool playlist, string videoId, Action<Video>? change = null)
    {
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={videoId}",
            Title = "One",
            ChannelId = playlist ? null : sourceId,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };
        change?.Invoke(video);
        video = await _videos.AddAsync(video);
        if (playlist)
            await _playlists.AddVideosAsync(sourceId, [video.Id]);
        return video;
    }
}
