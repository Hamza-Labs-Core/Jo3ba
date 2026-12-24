using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Search;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;
using SavedStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>Comment threads kept in the database (Tartube's store_comments_in_db, DL27).</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class StoredCommentsTests : IAsyncLifetime
{
    private const string Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa";
    private const string InfoJson = """
        {"id":"x","comments":[
          {"id":"c1","parent":"root","author":"Ann","text":"Great roses","like_count":4,"timestamp":1681560000,"is_pinned":true},
          {"id":"c2","parent":"c1","author":"Uploader","text":"Thanks","author_is_uploader":true,"is_favorited":true}]}
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"stored-comments-{Guid.NewGuid():N}");
    private readonly FakeYtDlpRunner _runner = new();
    private string _database = null!;
    private AppSettings _settings = null!;
    private TestDbContextFactory _factory = null!;
    private VideoRepository _videos = null!;
    private CommentSearchIndex _index = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = Path.Combine(_folder, "library.db");
        await new DatabaseService(_database).InitializeAsync();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_database}").Options);
        _videos = new VideoRepository(_factory);
        _settings = new AppSettings { DownloadFolder = _folder, DelayBetweenDownloadsMs = 0 };
        _settings.Download.WriteComments = true;
        _settings.Download.StoreComments = true;
        _settings.Download.CheckComments = true;
        _index = new CommentSearchIndex(_factory, _settings);
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
        return Task.CompletedTask;
    }

    private string InfoFile => Path.Combine(_folder, "Talk.info.json");

    private VideoCommentsService Comments() => new(_videos, _settings, _runner, null) { SearchIndex = _index };

    private async Task<Video> AddAsync(string? infoJson = null, bool withFile = true, bool simulate = false)
    {
        var file = Path.Combine(_folder, "Talk.mp4");
        if (withFile)
            await File.WriteAllBytesAsync(file, [1]);
        if (infoJson != null)
            await File.WriteAllTextAsync(InfoFile, infoJson);
        return await _videos.AddAsync(new Video
        {
            Url = Url,
            Title = "Talk",
            FilePath = withFile ? file : null,
            AlwaysSimulate = simulate,
            Status = withFile ? SavedStatus.Complete : SavedStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });
    }

    private static VideoComment Comment(string id, string text) => new(id, null, "Ann", text, 1, null, false, false, false);

    private async Task<int> FoundAsync(string text) =>
        await _videos.CountAsync(new LibraryFilter { SearchText = text, SearchIn = SearchFields.Comments });

    private async Task<int> ThreadsAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.VideoCommentThreads.CountAsync();
    }

    [Fact]
    public async Task Clear_ShouldForgetOneVideosComments_AndLeaveTheFile()
    {
        var video = await AddAsync(InfoJson);
        var comments = await Comments().LoadAsync(video);
        await _videos.SaveCommentsAsync(video.Id, comments!);
        var word = comments![0].Text.Split(' ')[0];
        (await FoundAsync(word)).Should().Be(1);

        await Comments().ClearAsync(video);

        (await ThreadsAsync()).Should().Be(0);
        (await FoundAsync(word)).Should().Be(0);
        await _index.IndexMissingAsync();
        (await FoundAsync(word)).Should().Be(0, "a file that did not change is not read for searching again");
        File.Exists(InfoFile).Should().BeTrue();
    }

    [Fact]
    public async Task Load_WhenTheFileIsGone_ShouldReadTheKeptThreadWithEverythingItSays()
    {
        var video = await AddAsync(InfoJson);
        var fromFile = await Comments().LoadAsync(video);
        await _videos.SaveCommentsAsync(video.Id, fromFile!);

        File.Delete(InfoFile);

        (await Comments().LoadAsync(video)).Should().Equal(fromFile!).And.HaveCount(2);
    }

    [Fact]
    public async Task Load_ShouldPreferTheFile_AndUseTheThreadWhenTheFileHasNoComments()
    {
        var video = await AddAsync(InfoJson);
        await _videos.SaveCommentsAsync(video.Id, [Comment("old", "Older")]);

        (await Comments().LoadAsync(video))!.Select(c => c.Id).Should().Equal("c1", "c2");
        await File.WriteAllTextAsync(InfoFile, """{"id":"x"}""");
        (await Comments().LoadAsync(video))!.Select(c => c.Id).Should().Equal("old");
        (await FoundAsync("older")).Should().Be(1, "searching follows what the window shows");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetComments_ShouldKeepThemOnlyWhenTurnedOn(bool on)
    {
        _settings.Download.StoreComments = on;
        var video = await AddAsync();
        _runner.DownloadHandler = (_, _, _, _, options) =>
        {
            File.WriteAllText(options!.Output.Replace("%(ext)s", "info.json"), InfoJson);
            return Task.FromResult(new RunResult<string>(true, [], string.Empty));
        };

        (await Comments().FetchAsync(video)).Success.Should().BeTrue();

        (await ThreadsAsync()).Should().Be(on ? 1 : 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Download_ShouldKeepTheComments_AlsoWhenTheInfoFileIsDeletedAfterwards(bool on)
    {
        _settings.Download.StoreComments = on;
        _settings.Download.InfoJsonPlacement = CompanionPlacement.DeleteAfterDownload;
        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { Title = "Talk", Duration = 60 }));
        _runner.DownloadHandler = async (_, _, _, _, _) =>
        {
            var file = Path.Combine(_folder, "Talk.mp4");
            await File.WriteAllBytesAsync(file, [1, 2, 3]);
            await File.WriteAllTextAsync(InfoFile, InfoJson);
            return new RunResult<string>(true, [], file);
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await new DownloadService(_settings, _videos, new TestLoggerService(), null, _runner).DownloadVideoAsync(item)).Should().BeTrue(item.ErrorMessage);

        File.Exists(InfoFile).Should().BeFalse();
        var video = (await _videos.GetByUrlAsync(Url))!;
        var kept = await Comments().LoadAsync(video);
        if (on)
            kept.Should().HaveCount(2);
        else
            kept.Should().BeNull();
        (await FoundAsync("roses")).Should().Be(on ? 1 : 0);
    }

    [Fact]
    public async Task CheckOfASimulatedVideo_ShouldKeepItsCommentsOnce()
    {
        var video = await AddAsync(withFile: false, simulate: true);
        var asked = new List<string>();
        _runner.FetchHandler = (_, options, _) =>
        {
            asked.Add(options!.ToString());
            return Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Talk",
                Comments =
                [
                    new CommentData { ID = "c1", Parent = "root", Author = "Ann", Text = "Great roses", LikeCount = 4, Timestamp = new DateTime(2023, 4, 15, 12, 0, 0, DateTimeKind.Utc) },
                    new CommentData { ID = "c2", Parent = "c1", Author = "Uploader", Text = "Thanks", AuthorIsUploader = true, IsFavorited = true }
                ]
            }));
        };
        var service = new DownloadService(_settings, _videos, new TestLoggerService(), null, _runner);

        for (var i = 0; i < 2; i++)
            await service.DownloadVideoAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct });

        asked.Should().HaveCount(2);
        asked[0].Should().Contain("--write-comments").And.Contain("youtube:max_comments=500").And.NotContain("--write-info-json");
        asked[1].Should().NotContain("--write-comments", "a check does not read them again");
        (await Comments().LoadAsync(video)).Should().Equal(
            new VideoComment("c1", null, "Ann", "Great roses", 4, new DateTime(2023, 4, 15, 12, 0, 0, DateTimeKind.Utc), false, false, false),
            new VideoComment("c2", "c1", "Uploader", "Thanks", null, null, false, true, true));
        (await FoundAsync("roses")).Should().Be(1);
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, false, false)]
    public async Task RefreshMetadata_ShouldAskForCommentsWhenDownloadsOrChecksDo_AndTheDatabaseKeepsThem(bool write, bool check, bool store, bool asks)
    {
        _settings.Download.CheckComments = check;
        _settings.Download.WriteComments = write;
        _settings.Download.StoreComments = store;
        var video = await AddAsync(withFile: false);
        var subscriptions = new Mock<ISubscriptionService>();
        var plain = new RunResult<VideoData>(true, [], new VideoData { Title = "Talk" });
        subscriptions.Setup(s => s.FetchVideoAsync(Url, null)).ReturnsAsync(plain);
        subscriptions.Setup(s => s.FetchVideoWithCommentsAsync(Url, null)).ReturnsAsync(new RunResult<VideoData>(true, [],
            new VideoData { Title = "Talk", Comments = [new CommentData { ID = "c", Author = "Ann", Text = "Hi" }] }));
        var refresh = new MetadataRefreshService(_videos, subscriptions.Object, _settings, _runner, null,
            _ => Mock.Of<IOperationLog>(), (_, _) => Task.FromResult(true), null);

        await refresh.RefreshAsync([video.Id], "Talk");
        await refresh.RefreshAsync([video.Id], "Talk");

        subscriptions.Verify(s => s.FetchVideoWithCommentsAsync(Url, null), asks ? Times.Once() : Times.Never());
        (await ThreadsAsync()).Should().Be(asks ? 1 : 0);
    }

    private const string NewVideo = "https://www.youtube.com/watch?v=bbbbbbbbbbb";
    private const string BrokenVideo = "https://www.youtube.com/watch?v=ccccccccccc";

    /// <summary>A list with the downloaded video, a new one, and one that cannot be read; gives the runs for one video.</summary>
    private List<string> AnswerAList(Action<string>? onVideo = null)
    {
        var asked = new List<string>();
        _runner.FetchHandler = (url, options, _) =>
        {
            if (!url.Contains("watch?v=", StringComparison.Ordinal))
            {
                return Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
                {
                    ID = "list",
                    Title = "List",
                    Entries =
                    [
                        new VideoData { ID = "aaaaaaaaaaa", Title = "Talk", Url = Url },
                        new VideoData { ID = "ccccccccccc", Title = "Broken", Url = BrokenVideo },
                        new VideoData { ID = "bbbbbbbbbbb", Title = "New", Url = NewVideo }
                    ]
                }));
            }

            options!.ToString().Should().Contain("--write-comments").And.Contain("youtube:max_comments=500");
            asked.Add(url);
            onVideo?.Invoke(url);
            return Task.FromResult(url == BrokenVideo
                ? new RunResult<VideoData>(false, ["ERROR: [youtube] ccccccccccc: Video unavailable"], null!)
                : new RunResult<VideoData>(true, [], new VideoData { Title = "x", Comments = [new CommentData { ID = "c", Author = "Ann", Text = "Great roses" }] }));
        };
        return asked;
    }

    private SubscriptionService Subscriptions() => new(new ChannelRepository(_factory), new PlaylistRepository(_factory), _videos, _settings, _runner);

    private async Task<int> AddSourceAsync(bool playlist) => playlist
        ? (await new PlaylistRepository(_factory).AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "P", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id
        : (await new ChannelRepository(_factory).AddAsync(new Channel { Url = "https://www.youtube.com/@c/videos", Name = "C", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;

    private static async Task CheckAsync(SubscriptionService service, bool playlist, int id, string way)
    {
        switch (way)
        {
            case "background" when playlist: await service.CheckPlaylistForNewVideosAsync(id); break;
            case "background": await service.CheckChannelForNewVideosAsync(id); break;
            case "output" when playlist: await service.CheckPlaylistForNewVideosWithDetailsAsync(id); break;
            case "output": await service.CheckChannelForNewVideosWithDetailsAsync(id); break;
            case "live" when playlist: await service.CheckPlaylistForNewVideosStreamingAsync(id, _ => { }); break;
            default: await service.CheckChannelForNewVideosStreamingAsync(id, _ => { }); break;
        }

        await service.ReadCommentsOfChecksAsync();
    }

    /// <summary>A list of new videos, whose single requests <paramref name="answer"/> answers; gives those requests.</summary>
    private List<string> AnswerNewVideos(int count, Func<int, RunResult<VideoData>> answer)
    {
        var asked = new List<string>();
        _runner.FetchHandler = (url, _, _) =>
        {
            if (!url.Contains("watch?v=", StringComparison.Ordinal))
            {
                return Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
                {
                    ID = "list",
                    Title = "List",
                    Entries = Enumerable.Range(0, count).Select(n => new VideoData { ID = $"video{n:000000}", Title = $"V{n}", Url = VideoAt(n) }).ToArray()
                }));
            }

            asked.Add(url);
            return Task.FromResult(answer(asked.Count));
        };
        return asked;
    }

    private static string VideoAt(int number) => $"https://www.youtube.com/watch?v=video{number:000000}";

    private static readonly RunResult<VideoData> NoComments = new(true, [], new VideoData { Title = "x" });

    private static RunResult<VideoData> Failure(string error) => new(false, [$"ERROR: [youtube] x: {error}"], null!);

    private async Task<string?> WarningsAsync(int channel) => (await new ChannelRepository(_factory).GetByIdAsync(channel))!.LastCheckWarnings;

    [Fact]
    public async Task AVideoWithoutComments_ShouldBeAskedOnce_UntilTheCommentsAreCleared()
    {
        var asked = AnswerNewVideos(1, _ => NoComments);
        var id = await AddSourceAsync(false);
        var service = Subscriptions();

        await CheckAsync(service, false, id, "live");
        await CheckAsync(service, false, id, "live");
        asked.Should().Equal(VideoAt(0));

        // A copy loaded before must not forget it
        var video = (await _videos.GetByUrlAsync(VideoAt(0)))!;
        video.CommentsReadAt.Should().NotBeNull();
        video.CommentsReadAt = null;
        await _videos.UpdateAsync(video);
        (await _videos.AreCommentsReadAsync(video.Id)).Should().BeTrue();

        await _index.ClearVideoAsync(video);
        await CheckAsync(service, false, id, "live");
        await _index.ClearAsync();
        await CheckAsync(service, false, id, "live");
        asked.Should().HaveCount(3);
    }

    [Fact]
    public async Task ACheckOfAWaitingStream_ShouldNotAskForItsComments()
    {
        var asked = new List<string>();
        _runner.FetchHandler = (url, _, _) =>
        {
            asked.Add(url);
            return Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "List",
                Entries = [new VideoData { ID = "video000000", Title = "Soon", Url = VideoAt(0), LiveStatus = LiveStatus.IsUpcoming }]
            }));
        };

        await CheckAsync(Subscriptions(), false, await AddSourceAsync(false), "live");

        asked.Should().NotContain(VideoAt(0));
    }

    [Fact]
    public async Task TenFailuresInARow_ShouldStopReading_AndShowInTheCheck()
    {
        // The fifth one works, so the row starts again
        var asked = AnswerNewVideos(40, n => n == 5 ? NoComments : Failure("Video unavailable"));
        var id = await AddSourceAsync(false);
        var lines = new List<string>();
        var service = Subscriptions();

        await service.CheckChannelForNewVideosStreamingAsync(id, lines.Add);
        await service.ReadCommentsOfChecksAsync();

        asked.Should().HaveCount(15);
        lines.Should().Contain(line => line.Contains("Reading comments stopped after 10 failures in a row. Videos left for the next check: 39."));
        (await WarningsAsync(id)).Should().Contain("after 10 failures");
    }

    [Fact]
    public async Task ABotCheck_ShouldStopReadingAtOnce_ForEveryChannelOfTheSite()
    {
        var asked = AnswerNewVideos(5, _ => Failure("Sign in to confirm you’re not a bot"));
        var channels = new ChannelRepository(_factory);
        var first = await AddSourceAsync(false);
        var second = (await channels.AddAsync(new Channel { Url = "https://www.youtube.com/@d/videos", Name = "D", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;
        await channels.RecordCheckAsync(first, DateTime.UtcNow, null, "WARNING: old");
        var service = Subscriptions();

        await service.CheckAllSubscriptionsForNewVideosAsync();
        await service.ReadCommentsOfChecksAsync();

        asked.Should().ContainSingle();
        (await WarningsAsync(first)).Should().Contain("not a bot").And.NotContain("old");
        (await WarningsAsync(second)).Should().Contain("not a bot");
    }

    [Fact]
    public async Task ACheck_ShouldHandOverItsVideosBeforeAnyCommentIsRead()
    {
        var release = new TaskCompletionSource();
        var asked = AnswerNewVideos(2, _ => NoComments);
        var list = _runner.FetchHandler!;
        _runner.FetchHandler = async (url, options, token) =>
        {
            if (url.Contains("watch?v=", StringComparison.Ordinal))
                await release.Task;
            return await list(url, options, token);
        };
        var id = await AddSourceAsync(false);
        var service = Subscriptions();
        var channels = new ChannelRepository(_factory);
        var channel = (await channels.GetByIdAsync(id))!;
        channel.AutoDownload = true;
        await channels.UpdateAsync(channel);
        var queue = new Mock<IDownloadQueueManager>();
        using var polling = new BackgroundPollingService(service, _settings,
            new AutoDownloadService(service, queue.Object, new PlaylistRepository(_factory)));

        await polling.CheckAllSubscriptionsAsync().WaitAsync(TimeSpan.FromSeconds(30));
        queue.Invocations.Count(i => i.Method.Name.StartsWith("Add", StringComparison.Ordinal)).Should().Be(2, "the downloads do not wait for the comments");
        asked.Should().BeEmpty();

        // Another check does not wait for them either, and its own come after them
        (await service.CheckChannelForNewVideosStreamingAsync(id, _ => { }).WaitAsync(TimeSpan.FromSeconds(30))).Success.Should().BeTrue();
        var second = service.ReadCommentsOfChecksAsync();
        release.SetResult();
        await second;
        asked.Should().BeEquivalentTo(VideoAt(0), VideoAt(1));
    }

    [Fact]
    public async Task AFailedCommentRequest_ShouldNotTouchTheVpnConnection()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18120\nProton 2=socks5h://127.0.0.1:18121";
        var asked = AnswerNewVideos(3, _ => Failure("Sign in to confirm you’re not a bot"));
        var vpn = new Mock<IVpnGatewayManager>();
        vpn.Setup(v => v.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((true, (string?)null));
        var service = new SubscriptionService(new ChannelRepository(_factory), new PlaylistRepository(_factory), _videos, _settings, _runner, vpn.Object);
        await service.CheckChannelForNewVideosStreamingAsync(await AddSourceAsync(false), _ => { });
        vpn.Invocations.Clear();

        await service.ReadCommentsOfChecksAsync();

        asked.Should().ContainSingle();
        _runner.FetchCalls[^1].Options!.Proxy.Should().StartWith("socks5h://127.0.0.1:1812");
        vpn.Verify(v => v.RotateRouteAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        vpn.Verify(v => v.LeaseRouteAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Never, "no download waits for a comment");
    }

    [Theory]
    [InlineData(false, "background")]
    [InlineData(false, "output")]
    [InlineData(false, "live")]
    [InlineData(true, "background")]
    [InlineData(true, "output")]
    [InlineData(true, "live")]
    public async Task CheckOfAWholeList_ShouldKeepTheCommentsOfEveryVideoWithoutAny(bool playlist, string way)
    {
        var talk = await AddAsync();
        var asked = AnswerAList();
        var id = await AddSourceAsync(playlist);
        var service = Subscriptions();

        await CheckAsync(service, playlist, id, way);

        asked.Should().BeEquivalentTo(Url, BrokenVideo, NewVideo);
        (await _videos.HasCommentsAsync(talk.Id)).Should().BeTrue("a downloaded video is checked too");
        (await FoundAsync("roses")).Should().Be(2, "a video that cannot be read does not stop the others");

        asked.Clear();
        await CheckAsync(service, playlist, id, way);
        asked.Should().Equal([BrokenVideo], "comments the database has are not read again");
    }

    [Theory]
    [InlineData(false, true, "yt-dlp")]
    [InlineData(true, false, "yt-dlp")]
    [InlineData(true, true, "youtube-dl")]
    public async Task CheckOfAWholeList_ShouldNotAskForComments_WhenOffOrImpossible(bool check, bool store, string program)
    {
        _settings.Download.CheckComments = check;
        _settings.Download.StoreComments = store;
        _settings.YtDlpPath = program;
        var asked = AnswerAList();

        await CheckAsync(Subscriptions(), false, await AddSourceAsync(false), "background");

        asked.Should().BeEmpty();
        (await _videos.GetByUrlAsync(NewVideo)).Should().NotBeNull();
    }

    [Fact]
    public async Task CheckCancelledWhileReadingComments_ShouldKeepWhatItFound()
    {
        using var stop = new CancellationTokenSource();
        var asked = AnswerAList(_ => stop.Cancel());
        var lines = new List<string>();

        var service = Subscriptions();

        var result = await service.CheckChannelForNewVideosStreamingAsync(await AddSourceAsync(false), lines.Add, stop.Token);
        await service.ReadCommentsOfChecksAsync();

        asked.Should().ContainSingle();
        result.NewVideos.Should().HaveCount(3);
        lines.Should().Contain(line => line.Contains("Stopped while reading comments"));
    }

    [Fact]
    public async Task Load_ShouldKeepACommentWithHalfAnEmoji_AndTheThreadOfAFileWithAnEmptyList()
    {
        var video = await AddAsync("""{"id":"x","comments":[{"id":"c1","author":"Ann","text":"Nice \ud83d"},{"id":"c2","author":"Bo","text":"Roses"}]}""");

        var read = (await Comments().LoadAsync(video))!;
        read.Select(c => c.Text).Should().Equal("Nice \uFFFD", "Roses");

        await _videos.SaveCommentsAsync(video.Id, read);
        await File.WriteAllTextAsync(InfoFile, """{"id":"x","comments":[]}""");
        (await Comments().LoadAsync(video)).Should().HaveCount(2);
        (await FoundAsync("roses")).Should().Be(1);
    }

    [Fact]
    public async Task IndexMissing_ShouldPassADamagedThread_AndAVideoAnotherWriterStored()
    {
        for (var i = 1; i <= 3; i++)
        {
            var video = await _videos.AddAsync(new Video { Url = $"https://example.com/{i}", Title = $"Video {i}", CreatedAt = DateTime.UtcNow });
            await using var context = _factory.CreateDbContext();
            await CommentThreads.StoreAsync(context, video.Id, [Comment("a", $"Text {i}")], default);
            if (i == 1)
                await context.VideoCommentThreads.Where(t => t.VideoId == video.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.Data, new byte[] { 1, 2, 3 }));
        }

        (await _index.IndexMissingAsync()).Should().BeEquivalentTo(new { Videos = 3, WithComments = 2 });

        // The same row from several writers at once
        var id = (await _videos.GetByUrlAsync("https://example.com/2"))!.Id;
        await _index.ClearAsync(keepThreads: true);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(n => _videos.SaveCommentsAsync(id, [Comment("b", $"Writer {n}")])).Cast<Task>()
            .Append(_index.IndexMissingAsync()));
        (await FoundAsync("text")).Should().BeGreaterThanOrEqualTo(1);
        (await ThreadsAsync()).Should().Be(3);
    }

    [Fact]
    public async Task Save_WithoutComments_ShouldKeepTheOldOnes()
    {
        var video = await AddAsync();
        await _videos.SaveCommentsAsync(video.Id, [Comment("a", "First")]);

        (await _videos.SaveCommentsAsync(video.Id, [])).Should().BeFalse();
        (await _videos.GetCommentsAsync(video.Id)).Should().ContainSingle();
        (await _videos.SaveCommentsAsync(video.Id, [Comment("b", "Second"), Comment("c", "Third")])).Should().BeTrue();
        (await _videos.GetCommentsAsync(video.Id)).Should().HaveCount(2);
        (await _videos.SaveCommentsAsync(9999, [Comment("a", "First")])).Should().BeFalse("there is no such video");
    }

    [Fact]
    public async Task ManyComments_ShouldTakeLittleSpace()
    {
        var many = Enumerable.Range(0, 50_000).Select(i => Comment($"Ugx{i}", $"Comment number {i} says that this is a really nice video")).ToList();

        var packed = CommentThreads.Pack(many);

        packed.Length.Should().BeLessThan(1_500_000);
        CommentThreads.Unpack(packed).Should().Equal(many);
        var video = await AddAsync();
        await _videos.SaveCommentsAsync(video.Id, many);
        (await _videos.GetCommentsAsync(video.Id)).Should().HaveCount(50_000);
    }

    [Fact]
    public async Task RemovedVideo_ShouldTakeItsThreadAlong()
    {
        var video = await AddAsync();
        await _videos.SaveCommentsAsync(video.Id, [Comment("a", "First")]);

        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Id == video.Id).ExecuteDeleteAsync();

        (await ThreadsAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ReadCommentsAgain_ShouldKeepThoseOfTheFiles_AndThreadsWhoseFileIsGone()
    {
        var details = new SavedDetailsMaintenance(_factory, () => _index);
        var video = await AddAsync(InfoJson);

        (await details.RebuildCommentsAsync()).Found.Should().Be(1);
        File.Delete(InfoFile);
        (await details.RebuildCommentsAsync()).Found.Should().Be(1);
        (await FoundAsync("roses")).Should().Be(1);
        (await Comments().LoadAsync(video)).Should().HaveCount(2);

        (await details.ClearCommentsAsync()).Videos.Should().Be(1);
        (await Comments().LoadAsync(video)).Should().BeNull();
        (await FoundAsync("roses")).Should().Be(0);
    }

    [Fact]
    public async Task ReadCommentsAgain_ShouldNotKeepThreads_WhenTurnedOff()
    {
        _settings.Download.StoreComments = false;
        await AddAsync(InfoJson);

        (await new SavedDetailsMaintenance(_factory, () => _index).RebuildCommentsAsync()).Found.Should().Be(1);

        (await ThreadsAsync()).Should().Be(0);
    }

    [Fact]
    public async Task SearchPass_ShouldReadTheThreadOfAVideoWithoutAnyFile()
    {
        var video = await AddAsync(withFile: false);
        await _videos.SaveCommentsAsync(video.Id, [Comment("a", "Great roses")]);
        await using (var context = _factory.CreateDbContext())
            await context.VideoCommentTexts.ExecuteDeleteAsync();

        (await _index.IndexMissingAsync()).WithComments.Should().Be(1);

        (await FoundAsync("roses")).Should().Be(1);
    }

    [Fact]
    public async Task ListingTheLibrary_ShouldNotReadThreads()
    {
        await using var context = _factory.CreateDbContext();
        context.Model.FindEntityType(typeof(Video))!.GetNavigations().Should().NotContain(n => n.TargetEntityType.ClrType == typeof(VideoCommentThread));
    }

    [Fact]
    public async Task OldDatabase_ShouldGetTheTable_AndLoseNothing()
    {
        var video = await AddAsync();
        await _index.SaveAsync(video.Id, [Comment("a", "Great roses")], null);
        await using (var old = _factory.CreateDbContext())
            await old.Database.ExecuteSqlRawAsync("DROP TABLE VideoCommentThreads");

        await new DatabaseService(_database).InitializeAsync();

        (await _videos.GetByIdAsync(video.Id))!.Title.Should().Be("Talk");
        (await FoundAsync("roses")).Should().Be(1);
        (await _videos.SaveCommentsAsync(video.Id, [Comment("a", "Kept")])).Should().BeTrue();
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteDeleteAsync();
        (await ThreadsAsync()).Should().Be(0, "the added table is emptied with its video too");
    }

    [Fact]
    public void Setting_ShouldBeOffAtFirst_AndBeCopied()
    {
        new DownloadSettings().StoreComments.Should().BeFalse();
        new DownloadSettings().CheckComments.Should().BeFalse();
        var copy = new DownloadSettings { StoreComments = true, CheckComments = true }.Clone();
        copy.StoreComments.Should().BeTrue();
        copy.CheckComments.Should().BeTrue();
    }
}
