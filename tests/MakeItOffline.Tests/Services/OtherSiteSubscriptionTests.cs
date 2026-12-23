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
          {"_type":"url","ie_key":"Vimeo","id":"76979871","title":"One","url":"https://vimeo.com/76979871","extractor_key":"Vimeo"},
          {"_type":"url","ie_key":"Vimeo","id":"22439234","title":"Two","url":"https://vimeo.com/22439234","extractor_key":"Vimeo"}]}
        """;

    private const string Twitch = """
        {"_type":"playlist","id":"someone","webpage_url":"https://www.twitch.tv/someone/videos","extractor_key":"TwitchVideos","entries":[
          {"_type":"url_transparent","ie_key":"TwitchVod","id":"v2101234567","title":"Stream","url":"https://www.twitch.tv/videos/2101234567","extractor_key":"TwitchVod"}]}
        """;

    // The API address is no page; the page is in webpage_url
    private const string SoundCloud = """
        {"_type":"playlist","id":"1","webpage_url":"https://soundcloud.com/someone/tracks","extractor_key":"SoundcloudUser","entries":[
          {"_type":"url","ie_key":"Soundcloud","id":"62986583","title":"Track","url":"https://api.soundcloud.com/tracks/62986583",
           "webpage_url":"https://soundcloud.com/someone/track","extractor_key":"Soundcloud"}]}
        """;

    // No ID in the list
    private const string Rumble = """
        {"_type":"playlist","id":"someone","webpage_url":"https://rumble.com/c/someone","extractor_key":"RumbleChannel","entries":[
          {"_type":"url","ie_key":"Rumble","url":"https://rumble.com/v2abcd-a-title.html","extractor_key":"Rumble"}]}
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
          {"_type":"url","ie_key":"Youtube","url":"https://www.youtube.com/embed/dQw4w9WgXcQ","extractor_key":"Youtube"}]}
        """;

    private const string YouTube = """
        {"_type":"playlist","id":"UCaaaaaaaaaaaaaaaaaaaaaa","webpage_url":"https://www.youtube.com/@someone/videos","extractor_key":"YoutubeTab","entries":[
          {"_type":"url","ie_key":"Youtube","id":"dQw4w9WgXcQ","title":"Video","url":"https://www.youtube.com/watch?v=dQw4w9WgXcQ","extractor_key":"Youtube"},
          {"_type":"url","ie_key":"Youtube","id":"jNQXAC9IVRw","title":"Short","url":"https://www.youtube.com/shorts/jNQXAC9IVRw","extractor_key":"Youtube"}]}
        """;

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads", TrackRemovedVideos = true };
    private string _list = Vimeo;

    public OtherSiteSubscriptionTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(_factory);
        _playlists = new PlaylistRepository(_factory);
        _videos = new VideoRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], JsonConvert.DeserializeObject<VideoData>(_list)!))
    });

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
    [InlineData("""{"_type":"url","id":"dQw4w9WgXcQ","url":"dQw4w9WgXcQ","extractor_key":"Youtube"}""", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("""{"_type":"url","url":"https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ","extractor_key":"Youtube"}""", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("""{"_type":"url_transparent","id":"article-7","url":"https://youtu.be/dQw4w9WgXcQ","extractor_key":"Youtube"}""", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("""{"_type":"url","id":"PL123","url":"https://www.youtube.com/playlist?list=PL123","extractor_key":"YoutubeTab"}""", "https://www.youtube.com/playlist?list=PL123")]
    [InlineData("""{"_type":"url","id":"7","url":"kaltura:1:7","extractor_key":"Kaltura"}""", "")]
    [InlineData("""{"id":"7","url":"https://cdn.example.org/7.mp4"}""", "")]
    [InlineData("""{"id":"7"}""", "")]
    public void AnEntryOfAnotherSite_ShouldGetTheAddressItCanBeDownloadedFrom(string entry, string expected)
    {
        var list = JsonConvert.DeserializeObject<VideoData>($$"""{"_type":"playlist","entries":[{{entry}}]}""")!;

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
                JsonConvert.DeserializeObject<VideoData>(url == VimeoList ? Vimeo : YouTube)!))
        });

        await service.CheckChannelForNewVideosAsync(channel.Id);

        (await StoredAsync()).Select(v => v.Url).Should().Equal("https://vimeo.com/76979871", "https://vimeo.com/22439234",
            "https://www.youtube.com/watch?v=dQw4w9WgXcQ", "https://www.youtube.com/watch?v=jNQXAC9IVRw");
    }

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
