using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

public class SubscriptionServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly ChannelRepository _channelRepository;
    private readonly PlaylistRepository _playlistRepository;
    private readonly VideoRepository _videoRepository;
    private readonly SubscriptionService _service;
    private readonly AppSettings _settings;

    public SubscriptionServiceTests()
    {
        // Create in-memory database
        _connection = TestDatabase.InMemory();
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();

        _contextFactory = new TestDbContextFactory(options);
        _channelRepository = new ChannelRepository(_contextFactory);
        _playlistRepository = new PlaylistRepository(_contextFactory);
        _videoRepository = new VideoRepository(_contextFactory);

        _settings = new AppSettings
        {
            YtDlpPath = "yt-dlp",
            FFmpegPath = "ffmpeg",
            DownloadFolder = "/tmp/downloads"
        };

        _service = new SubscriptionService(
            _channelRepository,
            _playlistRepository,
            _videoRepository,
            _settings);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task PendingDownloads_ReloadFromSqlite_CountSharedVideosOnceAndExcludeUnavailableFiles()
    {
        var channel = new Channel { Name = "C", Url = "c", IsSubscribed = true, VpnRoute = "West" };
        var playlist = new Playlist { Name = "P", Url = "p", IsSubscribed = true, VpnRoute = "East" };
        Video Add(string url)
        {
            var video = new Video { Channel = channel, Title = url, Url = url };
            _context.Videos.Add(video);
            return video;
        }
        var shared = Add("shared");
        shared.Status = DownloadStatus.Failed;
        shared.FilePath = "";
        shared.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = shared });
        Add("queued");
        Add("complete").Status = DownloadStatus.Complete;
        Add("file").FilePath = "saved.mp4";
        Add("missing").IsMissing = true;
        Add("live").LiveStatus = VideoLiveStatus.Live;
        Add("upcoming").LiveStatus = VideoLiveStatus.Upcoming;
        Add("other").Channel = null;
        await _context.SaveChangesAsync();

        var reloaded = new SubscriptionService(new ChannelRepository(_contextFactory),
            new PlaylistRepository(_contextFactory), new VideoRepository(_contextFactory), _settings);
        (await reloaded.GetAllChannelSubscriptionsAsync()).Single().PendingDownloadsText.Should().Be("2 to download");
        (await reloaded.GetAllPlaylistSubscriptionsAsync()).Single().PendingDownloadCount.Should().Be(1);
        (await reloaded.GetSubscriptionStatsAsync()).TotalPendingDownloads.Should().Be(2);
        (await reloaded.GetPendingDownloadsAsync(channel.Id, null)).Select(v => v.Url).Should().BeEquivalentTo("shared", "queued");
        (await reloaded.GetPendingDownloadsAsync(null, playlist.Id)).Single().VpnRoute.Should().Be("East");
        (await reloaded.GetPendingDownloadsAsync(null, null)).Should().HaveCount(2).And.OnlyContain(v => v.VpnRoute == "West");

        shared.Status = DownloadStatus.Complete;
        await _context.SaveChangesAsync();
        (await reloaded.GetAllPlaylistSubscriptionsAsync()).Single().HasPendingDownloads.Should().BeFalse();
        (await reloaded.GetSubscriptionStatsAsync()).TotalPendingDownloads.Should().Be(1);
    }

    #region Channel Subscription Tests

    private async Task<DownloadProfile> AddProfileAsync(string name)
    {
        await using var context = _contextFactory.CreateDbContext();
        var profile = new DownloadProfile { Name = name, AudioOnly = true, AudioFormat = "mp3" };
        context.DownloadProfiles.Add(profile);
        await context.SaveChangesAsync();
        return profile;
    }

    [Fact]
    public async Task ChannelProfile_SetAndClear_ShouldKeepTheFolderAddressesAndRoute()
    {
        var profile = await AddProfileAsync("Music MP3");
        var channel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@music",
            ExtraUrls = "https://www.youtube.com/@music/streams",
            Name = "Music",
            DownloadFolder = "/library/Music",
            VpnRoute = "Direct",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        await _service.SetChannelDownloadProfileAsync(channel.Id, profile.Id);

        var listed = (await _service.GetAllChannelSubscriptionsAsync()).Single(c => c.Id == channel.Id);
        listed.DownloadProfileId.Should().Be(profile.Id);
        listed.ProfileDisplay.Should().Be("Profile: Music MP3");
        listed.DownloadFolder.Should().Be("/library/Music");
        listed.ExtraUrls.Should().Be("https://www.youtube.com/@music/streams");
        listed.VpnRoute.Should().Be("Direct");

        await _service.SetChannelDownloadProfileAsync(channel.Id, null);

        var cleared = (await _channelRepository.GetByIdAsync(channel.Id))!;
        cleared.DownloadProfileId.Should().BeNull();
        cleared.DownloadFolder.Should().Be("/library/Music");
        cleared.ExtraUrls.Should().Be("https://www.youtube.com/@music/streams");
        (await _service.GetAllChannelSubscriptionsAsync()).Single(c => c.Id == channel.Id).ProfileDisplay.Should().BeEmpty();
    }

    [Fact]
    public async Task ChannelFileNames_SetAndClear_ShouldChangeOnlyThem()
    {
        var channel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@names",
            Name = "Names",
            DownloadFolder = "/library/Names",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        await _service.SetChannelFileNamesAsync(channel.Id, new FileNameRules { Template = "%(channel)s - %(title)s.%(ext)s", MaxLength = 80 });

        var saved = (await _channelRepository.GetByIdAsync(channel.Id))!;
        saved.FileNameRules!.Template.Should().Be("%(channel)s - %(title)s.%(ext)s");
        saved.FileNameRules.MaxLength.Should().Be(80);
        saved.DownloadFolder.Should().Be("/library/Names");

        await _service.SetChannelFileNamesAsync(channel.Id, new FileNameRules());

        (await _channelRepository.GetByIdAsync(channel.Id))!.FileNames.Should().BeNull("rules that set nothing follow the profile and Settings");
    }

    [Fact]
    public async Task FileNames_ThatAreNotAllowed_ShouldBeRefused()
    {
        var playlist = await _playlistRepository.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=names", Name = "Names" });

        var act = () => _service.SetPlaylistFileNamesAsync(playlist.Id, new FileNameRules { Template = "%(title)s/%(id)s.%(ext)s" });

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("file name only");
        (await _playlistRepository.GetByIdAsync(playlist.Id))!.FileNames.Should().BeNull();
    }

    [Fact]
    public async Task PlaylistPlace_ShouldCountFromOneInThePlaylistsOrderAndPreferAPlaylistWithFileNames()
    {
        var videos = new List<Video>();
        for (var i = 0; i < 3; i++)
            videos.Add(await _videoRepository.AddAsync(new Video { Url = $"https://www.youtube.com/watch?v=place{i}", Title = $"Place {i}", CreatedAt = DateTime.UtcNow }));
        var plain = await _playlistRepository.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=a", Name = "A plain" });
        var named = await _playlistRepository.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=b", Name = "B named" });
        await _playlistRepository.AddVideosAsync(plain.Id, videos.Select(v => v.Id));
        await _playlistRepository.AddVideosAsync(named.Id, [videos[2].Id, videos[1].Id]);
        await _service.SetPlaylistFileNamesAsync(named.Id, new FileNameRules { Template = "%(playlist_index)03d - %(title)s.%(ext)s" });

        var place = (await _videoRepository.GetPlaylistPlaceAsync(videos[1].Id))!;
        place.PlaylistName.Should().Be("B named");
        place.Index.Should().Be(2);
        place.Rules!.Template.Should().Be("%(playlist_index)03d - %(title)s.%(ext)s");

        var first = (await _videoRepository.GetPlaylistPlaceAsync(videos[0].Id))!;
        first.PlaylistName.Should().Be("A plain");
        first.Index.Should().Be(1);
        first.Rules.Should().BeNull();
    }

    [Fact]
    public async Task ChannelProfile_ShouldSurviveASaveOfTheChannelReadBeforeIt()
    {
        var profile = await AddProfileAsync("Chosen while loading");
        var stale = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@loading",
            Name = "Loading...",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        var stalePlaylist = await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=loading",
            Name = "Loading...",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        await _service.SetChannelDownloadProfileAsync(stale.Id, profile.Id);
        await _service.SetPlaylistDownloadProfileAsync(stalePlaylist.Id, profile.Id);
        stale.Name = "Real name";
        stalePlaylist.Name = "Real name";
        await _channelRepository.UpdateAsync(stale);
        await _playlistRepository.UpdateAsync(stalePlaylist);

        var channel = (await _channelRepository.GetByIdAsync(stale.Id))!;
        channel.Name.Should().Be("Real name");
        channel.DownloadProfileId.Should().Be(profile.Id, "the background fetch of its name must not undo the choice");
        (await _playlistRepository.GetByIdAsync(stalePlaylist.Id))!.DownloadProfileId.Should().Be(profile.Id);
    }

    [Fact]
    public async Task ChannelProfile_UnknownProfile_ShouldBeRefused()
    {
        var channel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@noprofile",
            Name = "No profile",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var act = () => _service.SetChannelDownloadProfileAsync(channel.Id, 9999);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*does not exist*");
        (await _channelRepository.GetByIdAsync(channel.Id))!.DownloadProfileId.Should().BeNull();
    }

    [Fact]
    public async Task ChannelProfile_UnknownChannel_ShouldBeRefused()
    {
        var profile = await AddProfileAsync("Orphan");

        var act = () => _service.SetChannelDownloadProfileAsync(424242, profile.Id);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task PlaylistProfile_SetAndClear_ShouldKeepTheFolder()
    {
        var profile = await AddProfileAsync("Playlist MP3");
        var playlist = await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=profiled",
            Name = "Profiled playlist",
            DownloadFolder = "/library/Mix",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        await _service.SetPlaylistDownloadProfileAsync(playlist.Id, profile.Id);
        var listed = (await _service.GetAllPlaylistSubscriptionsAsync()).Single(p => p.Id == playlist.Id);
        listed.ProfileDisplay.Should().Be("Profile: Playlist MP3");
        listed.DownloadFolder.Should().Be("/library/Mix");

        await _service.SetPlaylistDownloadProfileAsync(playlist.Id, null);
        (await _playlistRepository.GetByIdAsync(playlist.Id))!.DownloadProfileId.Should().BeNull();

        var act = () => _service.SetPlaylistDownloadProfileAsync(playlist.Id, 9999);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ChangingRoutes_ShouldPreserveAutoDownloadOnActiveSubscriptions()
    {
        var channel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@routed",
            Name = "Routed channel",
            IsSubscribed = true,
            AutoDownload = true
        });
        var playlist = await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=routed",
            Name = "Routed playlist",
            IsSubscribed = true,
            AutoDownload = true
        });

        await _service.SubscribeToChannelAsync(channel.Url, false, "West");
        await _service.SubscribeToPlaylistAsync(playlist.Url, false, "East");

        (await _channelRepository.GetByIdAsync(channel.Id)).Should()
            .BeEquivalentTo(new { AutoDownload = true, VpnRoute = "West" });
        (await _playlistRepository.GetByIdAsync(playlist.Id)).Should()
            .BeEquivalentTo(new { AutoDownload = true, VpnRoute = "East" });
    }

    [Fact]
    public async Task AutoDownload_ShouldQueueAnEnabledOccurrenceAfterADisabledOne()
    {
        var subscriptions = new Mock<ISubscriptionService>();
        var queue = new Mock<IDownloadQueueManager>();
        var playlists = new Mock<IPlaylistRepository>();
        const string url = "https://www.youtube.com/watch?v=shared";
        subscriptions.Setup(service => service.GetChannelByIdAsync(2))
            .ReturnsAsync(new Channel { Url = url, Name = "Enabled", IsSubscribed = true, AutoDownload = true, VpnRoute = "West" });
        var service = new AutoDownloadService(subscriptions.Object, queue.Object, playlists.Object);
        var enabled = new Video { Id = 2, Url = url, Title = "Shared", ChannelId = 2 };

        var count = await service.QueueVideosForAutoDownloadAsync([new Video { Id = 1, Url = url, Title = "Shared" }, enabled, enabled]);

        count.Should().Be(1);
        queue.Verify(manager => manager.AddToQueueAsync(url, MakeItOffline.Avalonia.Models.DownloadPriority.Normal, "West"), Times.Once);
    }

    [Fact]
    public async Task Switches_ShouldBeSavedAndKeepTheSubscription()
    {
        var channel = await _channelRepository.AddAsync(new Channel { Url = "https://www.youtube.com/@switch", Name = "Switch", IsSubscribed = true, AutoDownload = true });
        var playlist = await _playlistRepository.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=switch", Name = "Switch list", IsSubscribed = true });

        await _service.SetChannelSwitchesAsync(channel.Id, dontCheck: true, dontDownload: false);
        await _service.SetPlaylistSwitchesAsync(playlist.Id, dontCheck: false, dontDownload: true);
        await _service.SetChannelAlwaysSimulateAsync(channel.Id, true);
        await _service.SetPlaylistAlwaysSimulateAsync(playlist.Id, true);

        (await _channelRepository.GetByIdAsync(channel.Id)).Should()
            .BeEquivalentTo(new { IsSubscribed = true, AutoDownload = true, DontCheck = true, DontDownload = false, AlwaysSimulate = true });
        (await _playlistRepository.GetByIdAsync(playlist.Id)).Should()
            .BeEquivalentTo(new { IsSubscribed = true, DontCheck = false, DontDownload = true, AlwaysSimulate = true });
        await _service.Invoking(s => s.SetChannelSwitchesAsync(9999, true, true)).Should().ThrowAsync<InvalidOperationException>();
        await _service.Invoking(s => s.SetPlaylistSwitchesAsync(9999, true, true)).Should().ThrowAsync<InvalidOperationException>();
        await _service.Invoking(s => s.SetChannelAlwaysSimulateAsync(9999, true)).Should().ThrowAsync<InvalidOperationException>();
        await _service.Invoking(s => s.SetPlaylistAlwaysSimulateAsync(9999, true)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task CheckAllSubscriptions_WhenStopped_ShouldEndTheCheckUnderWay_AndStartNoOther()
    {
        var first = await _channelRepository.AddAsync(new Channel { Url = "https://www.youtube.com/@first", Name = "First", IsSubscribed = true });
        await _channelRepository.AddAsync(new Channel { Url = "https://www.youtube.com/@second", Name = "Second", IsSubscribed = true });
        var playlist = await _playlistRepository.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=third", Name = "Third", IsSubscribed = true });
        using var stop = new CancellationTokenSource();
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = async (_, _, token) =>
            {
                await stop.CancelAsync();
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException("not reached");
            }
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner, folderRepository: new FolderRepository(_contextFactory));

        await service.Invoking(s => s.CheckAllSubscriptionsForNewVideosAsync(stop.Token)).Should().ThrowAsync<OperationCanceledException>();

        runner.FetchCalls.Should().ContainSingle();
        (await _channelRepository.GetByIdAsync(first.Id))!.LastChecked.Should().BeNull("it was not checked");
        (await _playlistRepository.GetByIdAsync(playlist.Id))!.LastChecked.Should().BeNull();
    }

    [Fact]
    public async Task CheckAllSubscriptions_ShouldSkipDontCheckSubscriptions()
    {
        // Only "Don't check" subscriptions: nothing is fetched, so nothing is marked as checked
        var channel = await _channelRepository.AddAsync(new Channel { Url = "https://www.youtube.com/@quiet", Name = "Quiet", IsSubscribed = true, DontCheck = true });
        var playlist = await _playlistRepository.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=quiet", Name = "Quiet list", IsSubscribed = true, DontCheck = true });

        var found = await _service.CheckAllSubscriptionsForNewVideosAsync();

        found.Should().BeEmpty();
        (await _channelRepository.GetByIdAsync(channel.Id))!.LastChecked.Should().BeNull();
        (await _playlistRepository.GetByIdAsync(playlist.Id))!.LastChecked.Should().BeNull();
    }

    [Fact]
    public async Task LibrarySwitches_ParentSkipsBothSourcesButOwnCheckStillRuns()
    {
        var parent = new Folder { Name = "Paused", DontCheck = true };
        var child = new Folder { Name = "Child", ParentFolder = parent };
        _context.Folders.Add(child);
        await _context.SaveChangesAsync();
        var channel = await AddChannelAsync();
        var playlist = await AddPlaylistAsync();
        await _context.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.LibraryFolderId, child.Id));
        await _context.Playlists.ExecuteUpdateAsync(u => u.SetProperty(p => p.LibraryFolderId, child.Id));
        var service = CreateServiceReturning("aaaaaaaaaaa");

        (await service.CheckAllSubscriptionsForNewVideosAsync()).Should().BeEmpty();
        (await _context.Videos.CountAsync()).Should().Be(0);
        (await service.CheckChannelForNewVideosAsync(channel.Id)).Should().ContainSingle();
        (await service.CheckPlaylistForNewVideosAsync(playlist.Id)).Should().ContainSingle();
        (await _channelRepository.GetByIdAsync(channel.Id))!.DontCheck.Should().BeFalse();
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task LibrarySwitches_VideoCanSkipChecksOrRemainInLibraryWithoutQueuing(ChannelCheck check)
    {
        var channel = await AddChannelAsync();
        var playlist = await AddPlaylistAsync();
        var folder = new Folder { Name = "Quiet", DontCheck = true };
        var skipped = new Video { Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa", Title = "Skipped", DontCheck = true };
        var held = new Video { Url = "https://www.youtube.com/watch?v=bbbbbbbbbbb", Title = "Held", DontDownload = true };
        var inherited = new Video { Url = "https://www.youtube.com/watch?v=ccccccccccc", Title = "Inherited", Folder = folder };
        _context.AddRange(skipped, held, inherited);
        await _context.SaveChangesAsync();
        var service = CreateServiceReturning("aaaaaaaaaaa", "bbbbbbbbbbb", "ccccccccccc", "ddddddddddd");

        var channelVideos = await RunCheckAsync(service, check, channel.Id);
        var playlistVideos = await RunPlaylistCheckAsync(service, check, playlist.Id);
        foreach (var videos in new[] { channelVideos, playlistVideos })
        {
            videos.Should().HaveCount(2);
            videos.Single(v => v.Id == held.Id).SkipAutomaticDownload.Should().BeTrue();
            videos.Single(v => v.Url.EndsWith("ddddddddddd")).SkipAutomaticDownload.Should().BeFalse();
        }
        (await _context.PlaylistVideos.CountAsync()).Should().Be(4);
        (await _context.Videos.CountAsync()).Should().Be(4);
        (await _videoRepository.GetByIdAsync(skipped.Id))!.ChannelId.Should().BeNull();
    }

    [Fact]
    public async Task LibrarySwitches_PendingAndAutoDownloadsRespectTheCurrentFolderAndVideo()
    {
        var parent = new Folder { Name = "Check only", DontDownload = true };
        var child = new Folder { Name = "Child", ParentFolder = parent };
        _context.Folders.Add(child);
        await _context.SaveChangesAsync();
        var channel = await AddChannelAsync();
        var playlist = await AddPlaylistAsync();
        await _context.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.LibraryFolderId, child.Id).SetProperty(c => c.AutoDownload, true));
        await _context.Playlists.ExecuteUpdateAsync(u => u.SetProperty(p => p.LibraryFolderId, child.Id).SetProperty(p => p.AutoDownload, true));
        var service = CreateServiceReturning("aaaaaaaaaaa");
        var video = (await service.CheckChannelForNewVideosAsync(channel.Id)).Single();
        await service.CheckPlaylistForNewVideosAsync(playlist.Id);
        var queue = new Mock<IDownloadQueueManager>();
        var automatic = new AutoDownloadService(service, queue.Object, _playlistRepository);

        (await automatic.QueueVideosForAutoDownloadAsync([video])).Should().Be(0);
        queue.VerifyNoOtherCalls();
        (await service.GetPendingDownloadsAsync(null, null)).Should().BeEmpty();
        (await service.GetSubscriptionStatsAsync()).TotalPendingDownloads.Should().Be(0);
        (await service.GetAllChannelSubscriptionsAsync()).Single().PendingDownloadCount.Should().Be(0);
        (await service.GetAllPlaylistSubscriptionsAsync()).Single().PendingDownloadCount.Should().Be(0);
        (await service.GetPendingDownloadsAsync(channel.Id, null)).Should().BeEmpty();
        (await service.GetPendingDownloadsAsync(null, playlist.Id)).Should().BeEmpty();
        (await _playlistRepository.GetAutoDownloadPlaylistForVideoAsync(video.Id)).Should().BeNull();
        (await _videoRepository.GetByIdAsync(video.Id))!.DontDownload.Should().BeFalse();

        child.ParentFolder = null;
        child.ParentFolderId = null;
        await _context.SaveChangesAsync();
        (await service.GetPendingDownloadsAsync(null, null)).Should().ContainSingle();
        (await service.GetSubscriptionStatsAsync()).TotalPendingDownloads.Should().Be(1);
        await _context.Videos.ExecuteUpdateAsync(u => u.SetProperty(v => v.DontDownload, true));
        (await service.GetPendingDownloadsAsync(null, null)).Should().BeEmpty();
    }

    [Fact]
    public async Task LiveNow_ShouldListTheStreamsBroadcastingOfAChannelOrPlaylist_WhichPendingLeavesOut()
    {
        var channel = new Channel { Name = "Live channel", Url = "live-channel", IsSubscribed = true, VpnRoute = "West" };
        var list = new Playlist { Name = "Live list", Url = "live-list", IsSubscribed = true };
        var live = new Video { Channel = channel, Title = "live", Url = "live", LiveStatus = VideoLiveStatus.Live };
        live.PlaylistVideos.Add(new PlaylistVideo { Playlist = list, Video = live });
        _context.Videos.AddRange(live,
            new Video { Channel = channel, Title = "upcoming", Url = "upcoming", LiveStatus = VideoLiveStatus.Upcoming },
            new Video { Channel = channel, Title = "ended", Url = "ended", LiveStatus = VideoLiveStatus.WasLive },
            new Video { Channel = channel, Title = "refused", Url = "refused", LiveStatus = VideoLiveStatus.Live, DontDownload = true });
        await _context.SaveChangesAsync();

        (await _service.GetLiveNowAsync(channel.Id, null)).Should().ContainSingle(v => v.Url == "live" && v.Channel!.VpnRoute == "West");
        (await _service.GetLiveNowAsync(null, list.Id)).Select(v => v.Url).Should().Equal("live");
        (await _service.GetPendingDownloadsAsync(channel.Id, null)).Select(v => v.Url).Should().Equal("ended");
    }

    [Fact]
    public async Task PendingDownloads_OfAllSubscriptions_ShouldLeaveOutDontDownload()
    {
        var off = new Channel { Name = "Off", Url = "off", IsSubscribed = true, DontDownload = true };
        var on = new Channel { Name = "On", Url = "on", IsSubscribed = true };
        var offList = new Playlist { Name = "Off list", Url = "off-list", IsSubscribed = true, DontDownload = true };
        _context.Videos.Add(new Video { Channel = off, Title = "a", Url = "a" });
        _context.Videos.Add(new Video { Channel = on, Title = "b", Url = "b" });
        var listed = new Video { Title = "c", Url = "c" };
        listed.PlaylistVideos.Add(new PlaylistVideo { Playlist = offList, Video = listed });
        _context.Videos.Add(listed);
        await _context.SaveChangesAsync();

        (await _service.GetPendingDownloadsAsync(null, null)).Select(v => v.Url).Should().Equal("b");
        // Its own row still lists them; the Subscriptions screen refuses to queue them
        (await _service.GetPendingDownloadsAsync(off.Id, null)).Select(v => v.Url).Should().Equal("a");
        (await _service.GetPendingDownloadsAsync(null, offList.Id)).Select(v => v.Url).Should().Equal("c");
    }

    [Fact]
    public async Task AutoDownloadPlaylist_WithDontDownload_ShouldNotBeFound()
    {
        var playlist = new Playlist { Name = "Auto", Url = "auto", IsSubscribed = true, AutoDownload = true, DontDownload = true };
        var video = new Video { Title = "v", Url = "v" };
        video.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video });
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        (await _playlistRepository.GetAutoDownloadPlaylistForVideoAsync(video.Id)).Should().BeNull();
    }

    [Fact]
    public async Task AutoDownload_WithDontDownloadOnTheChannel_ShouldQueueNothing()
    {
        var subscriptions = new Mock<ISubscriptionService>();
        var queue = new Mock<IDownloadQueueManager>();
        var playlists = new Mock<IPlaylistRepository>();
        const string url = "https://www.youtube.com/watch?v=held";
        subscriptions.Setup(service => service.GetChannelByIdAsync(2)).ReturnsAsync(new Channel
        {
            Url = "https://www.youtube.com/@held",
            Name = "Held",
            IsSubscribed = true,
            AutoDownload = true,
            DontDownload = true
        });
        var service = new AutoDownloadService(subscriptions.Object, queue.Object, playlists.Object);

        var count = await service.QueueVideosForAutoDownloadAsync([new Video { Id = 2, Url = url, Title = "Held", ChannelId = 2 }]);

        count.Should().Be(0);
        queue.VerifyNoOtherCalls();
        playlists.Verify(p => p.GetAutoDownloadPlaylistForVideoAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task SubscribeToChannelAsync_NewChannel_ShouldCreateSubscription()
    {
        // Arrange
        var url = "https://youtube.com/@testchannel";

        // Act
        var result = await _service.SubscribeToChannelAsync(url, autoDownload: true);

        // Assert
        result.Should().NotBeNull();
        result.Url.Should().Be(url);
        result.IsSubscribed.Should().BeTrue();
        result.AutoDownload.Should().BeTrue();
        result.Id.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task SubscribeToChannelAsync_ExistingChannel_ShouldUpdateSubscription()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@existing",
            Name = "Existing Channel",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        };
        await _channelRepository.AddAsync(channel);

        // Act
        var result = await _service.SubscribeToChannelAsync(channel.Url, autoDownload: true);

        // Assert
        result.Id.Should().Be(channel.Id);
        result.IsSubscribed.Should().BeTrue();
        result.AutoDownload.Should().BeTrue();
    }

    [Fact]
    public async Task UnsubscribeFromChannelAsync_ShouldUpdateSubscription()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@subscribed",
            Name = "Subscribed Channel",
            IsSubscribed = true,
            AutoDownload = true,
            CreatedAt = DateTime.UtcNow
        };
        await _channelRepository.AddAsync(channel);

        // Act
        await _service.UnsubscribeFromChannelAsync(channel.Id);

        // Assert
        var updated = await _channelRepository.GetByIdAsync(channel.Id);
        updated!.IsSubscribed.Should().BeFalse();
        updated.AutoDownload.Should().BeFalse();
    }

    [Fact]
    public async Task GetAllChannelSubscriptionsAsync_ShouldReturnOnlySubscribed()
    {
        // Arrange
        await _channelRepository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@sub1",
            Name = "Sub 1",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _channelRepository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@sub2",
            Name = "Sub 2",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _channelRepository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@notsub",
            Name = "Not Sub",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _service.GetAllChannelSubscriptionsAsync();

        // Assert
        results.Should().HaveCount(2);
        results.Should().AllSatisfy(c => c.IsSubscribed.Should().BeTrue());
    }

    [Fact]
    public async Task UpdateChannelSettingsAsync_ShouldUpdateAutoDownload()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@test",
            Name = "Test",
            IsSubscribed = true,
            AutoDownload = false,
            CreatedAt = DateTime.UtcNow
        };
        await _channelRepository.AddAsync(channel);

        // Act
        await _service.UpdateChannelSettingsAsync(channel.Id, autoDownload: true);

        // Assert
        var updated = await _channelRepository.GetByIdAsync(channel.Id);
        updated!.AutoDownload.Should().BeTrue();
    }

    #endregion

    #region Playlist Subscription Tests

    [Fact]
    public async Task SubscribeToPlaylistAsync_NewPlaylist_ShouldCreateSubscription()
    {
        // Arrange
        var url = "https://youtube.com/playlist?list=PLtest";

        // Act
        var result = await _service.SubscribeToPlaylistAsync(url, autoDownload: true);

        // Assert
        result.Should().NotBeNull();
        result.Url.Should().Be(url);
        result.IsSubscribed.Should().BeTrue();
        result.AutoDownload.Should().BeTrue();
        result.Id.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task SubscribeToPlaylistAsync_ExistingPlaylist_ShouldUpdateSubscription()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLexisting",
            Name = "Existing Playlist",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        };
        await _playlistRepository.AddAsync(playlist);

        // Act
        var result = await _service.SubscribeToPlaylistAsync(playlist.Url, autoDownload: true);

        // Assert
        result.Id.Should().Be(playlist.Id);
        result.IsSubscribed.Should().BeTrue();
        result.AutoDownload.Should().BeTrue();
    }

    [Fact]
    public async Task UnsubscribeFromPlaylistAsync_ShouldUpdateSubscription()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLsub",
            Name = "Subscribed Playlist",
            IsSubscribed = true,
            AutoDownload = true,
            CreatedAt = DateTime.UtcNow
        };
        await _playlistRepository.AddAsync(playlist);

        // Act
        await _service.UnsubscribeFromPlaylistAsync(playlist.Id);

        // Assert
        var updated = await _playlistRepository.GetByIdAsync(playlist.Id);
        updated!.IsSubscribed.Should().BeFalse();
        updated.AutoDownload.Should().BeFalse();
    }

    [Fact]
    public async Task GetAllPlaylistSubscriptionsAsync_ShouldReturnOnlySubscribed()
    {
        // Arrange
        await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL1",
            Name = "Sub 1",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL2",
            Name = "Sub 2",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL3",
            Name = "Not Sub",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _service.GetAllPlaylistSubscriptionsAsync();

        // Assert
        results.Should().HaveCount(2);
        results.Should().AllSatisfy(p => p.IsSubscribed.Should().BeTrue());
    }

    [Fact]
    public async Task UpdatePlaylistSettingsAsync_ShouldUpdateAutoDownload()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLtest",
            Name = "Test",
            IsSubscribed = true,
            AutoDownload = false,
            CreatedAt = DateTime.UtcNow
        };
        await _playlistRepository.AddAsync(playlist);

        // Act
        await _service.UpdatePlaylistSettingsAsync(playlist.Id, autoDownload: true);

        // Assert
        var updated = await _playlistRepository.GetByIdAsync(playlist.Id);
        updated!.AutoDownload.Should().BeTrue();
    }

    #endregion

    #region Statistics Tests

    [Fact]
    public async Task GetSubscriptionStatsAsync_ShouldReturnCorrectCounts()
    {
        // Arrange
        await _channelRepository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@c1",
            Name = "C1",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _channelRepository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@c2",
            Name = "C2",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        });

        await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL1",
            Name = "P1",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        await _videoRepository.AddAsync(new Video
        {
            Url = "https://youtube.com/watch?v=1",
            Title = "Video 1",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var stats = await _service.GetSubscriptionStatsAsync();

        // Assert
        stats.TotalChannels.Should().Be(2);
        stats.SubscribedChannels.Should().Be(1);
        stats.TotalPlaylists.Should().Be(1);
        stats.SubscribedPlaylists.Should().Be(1);
        stats.NewVideosToday.Should().Be(1);
    }

    #endregion

    #region Get By ID Tests

    [Fact]
    public async Task GetChannelByIdAsync_WhenExists_ShouldReturnChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@test",
            Name = "Test",
            CreatedAt = DateTime.UtcNow
        };
        await _channelRepository.AddAsync(channel);

        // Act
        var result = await _service.GetChannelByIdAsync(channel.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(channel.Id);
    }

    [Fact]
    public async Task GetPlaylistByIdAsync_WhenExists_ShouldReturnPlaylist()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLtest",
            Name = "Test",
            CreatedAt = DateTime.UtcNow
        };
        await _playlistRepository.AddAsync(playlist);

        // Act
        var result = await _service.GetPlaylistByIdAsync(playlist.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(playlist.Id);
    }

    #endregion

    #region Channel Check Duplicate Tests

    public enum ChannelCheck
    {
        Background,
        Details,
        Streaming
    }

    private SubscriptionService CreateServiceReturning(params string[] videoIds) =>
        CreateServiceWithEntries(videoIds.Select(id => new VideoData { ID = id, Title = $"Video {id}" }).ToArray());

    private SubscriptionService CreateServiceWithEntries(params VideoData[] entries)
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(
                true,
                Array.Empty<string>(),
                new VideoData
                {
                    Title = "Channel",
                    Entries = entries
                }))
        };

        return new SubscriptionService(
            _channelRepository, _playlistRepository, _videoRepository, _settings, runner, folderRepository: new FolderRepository(_contextFactory));
    }

    [Fact]
    public void CheckRoutes_ShouldUseTheVpnPoolForAppDefault()
    {
        var gateways = "Proton 1=socks5h://127.0.0.1:18120\nProton 2=socks5h://127.0.0.1:18121\nProton 3=socks5h://127.0.0.1:18122\nProton 4=socks5h://127.0.0.1:18123";

        SubscriptionService.CheckRoutes(null, gateways).Should().HaveCount(4).And.OnlyHaveUniqueItems().And.OnlyContain(route => route!.StartsWith("Proton "));
        SubscriptionService.CheckRoutes(null, "").Should().Equal([null], "without gateways a check is direct");
        SubscriptionService.CheckRoutes("Proton 2", gateways).Should().Equal("Proton 2");
        SubscriptionService.CheckRoutes(VpnRoutes.Direct, gateways).Should().Equal(VpnRoutes.Direct);
    }

    [Fact]
    public async Task Check_OneProtonConnectionRetriesWithAReplacementServer()
    {
        var vpn = SingleProtonConnection();
        vpn.SetupSequence(v => v.CheckRouteHealthAsync("Proton 1", false, It.IsAny<CancellationToken>()))
            .ReturnsAsync("Could not establish a proxy tunnel")
            .ReturnsAsync((string?)null);
        var channel = await AddChannelAsync();
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true,
                ["WARNING: SocksHTTPSConnectionPool: Read timed out. Retrying (1/1)..."], ChannelPage("abc12345678")))
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner, vpn.Object);

        var result = await service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        result.Success.Should().BeTrue();
        result.NewVideos.Should().ContainSingle();
        runner.FetchCalls.Should().ContainSingle().Which.Options!.Proxy.Should().StartWith("socks5h://127.0.0.1:").And.NotEndWith(":18120", "the relay can change the server while yt-dlp runs");
        runner.FetchCalls[0].Options!.ExtractorRetries.ToString().Should().Be("10", "giving up on a page loses all pages before it");
        vpn.Verify(v => v.RotateRouteAsync("Proton 1", false, nameof(YtDlpErrorType.VpnRouteUnavailable), It.IsAny<CancellationToken>()), Times.Once);
        var saved = (await _channelRepository.GetByIdAsync(channel.Id))!;
        saved.LastCheckError.Should().BeNull();
        saved.LastCheckWarnings.Should().Contain("Read timed out");
        saved.IsSourceMissing.Should().BeFalse();
    }

    [Fact]
    public async Task Check_PinnedProtonConnectionStopsAfterThreeFailuresAndKeepsDiagnostics()
    {
        var vpn = SingleProtonConnection();
        _settings.VpnGateways += "\nOther=socks5h://127.0.0.1:18121";
        var playlist = await AddPlaylistAsync();
        playlist.VpnRoute = "Proton 1";
        await _playlistRepository.UpdateAsync(playlist);
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(false, ["ERROR: Socks5Error: Host unreachable"], null!))
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner, vpn.Object);

        var result = await service.CheckPlaylistForNewVideosStreamingAsync(playlist.Id, _ => { });

        result.Success.Should().BeFalse();
        runner.FetchCalls.Should().HaveCount(3).And.OnlyContain(c => c.Options!.Proxy!.StartsWith("socks5h://127.0.0.1:"));
        var saved = (await _playlistRepository.GetByIdAsync(playlist.Id))!;
        saved.LastCheckError.Should().Contain("Host unreachable");
        saved.IsSourceMissing.Should().BeFalse();
    }

    [Fact]
    public async Task Check_MissingAddressDoesNotRotateTheServer()
    {
        var vpn = SingleProtonConnection();
        var channel = await AddChannelAsync();
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(false,
                ["WARNING: Socks5Error: Host unreachable", "ERROR: [youtube:tab] @gone/videos: Unable to download API page: HTTP Error 404: Not Found"], null!))
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner, vpn.Object);

        await service.CheckChannelForNewVideosAsync(channel.Id);

        runner.FetchCalls.Should().ContainSingle();
        (await _channelRepository.GetByIdAsync(channel.Id))!.IsSourceMissing.Should().BeTrue();
        vpn.Verify(v => v.RotateRouteAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private Mock<IVpnGatewayManager> SingleProtonConnection()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18120";
        _settings.ManagedVpnRoutes = [new ManagedVpnRoute { Name = "Proton 1", IsProtonPool = true }];
        var vpn = new Mock<IVpnGatewayManager>();
        vpn.Setup(v => v.LeaseRouteAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> candidates, CancellationToken _) => new RouteLease(candidates[0], () => { }));
        vpn.Setup(v => v.EnsureRouteRunningAsync("Proton 1", It.IsAny<CancellationToken>())).ReturnsAsync((true, (string?)null));
        return vpn;
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("ERROR: VPN route unavailable: 'Proton 1'. No answer.", false)]
    [InlineData("ERROR: [youtube:tab] HTTP Error 429: Too Many Requests", false)]
    [InlineData("ERROR: [youtube] abc: HTTP Error 404: Not Found", false)]
    [InlineData("ERROR: [youtube:tab] Unable to download thumbnail: HTTP Error 404", false)]
    [InlineData("ERROR: This playlist is private", false)]
    [InlineData("ERROR: This channel does not exist\nERROR: VPN route unavailable", false)]
    [InlineData("ERROR: This channel does not exist", true)]
    [InlineData("ERROR: This playlist has been deleted", true)]
    [InlineData("ERROR: [youtube:tab] HTTP Error 410: Gone", true)]
    public void LibraryBadge_OnlyMarksMissingSources(string? error, bool missing)
    {
        const string warning = "WARNING: [youtube:tab] HTTP Error 404: Not Found. Retrying...";
        var channel = new Channel { Name = "Channel", Url = "https://youtube.com/@test", LastCheckError = error, LastCheckWarnings = warning };
        var playlist = new Playlist { Name = "Playlist", Url = "https://youtube.com/playlist?list=test", LastCheckError = error, LastCheckWarnings = warning };
        channel.IsSourceMissing.Should().Be(missing);
        playlist.IsSourceMissing.Should().Be(missing);
        channel.CheckProblemsText.Should().Contain(warning);
        playlist.CheckProblemsText.Should().Contain(warning);
    }

    [Fact]
    public async Task Check_ShouldGoThroughTheVpnPoolAndMoveOnWhenYouTubeBlocksAServer()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18120\nProton 2=socks5h://127.0.0.1:18121";
        var channel = await AddChannelAsync();
        var vpn = new Mock<IVpnGatewayManager>();
        vpn.Setup(manager => manager.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, (string?)null));
        var leased = new List<string>();
        vpn.Setup(manager => manager.LeaseRouteAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> candidates, CancellationToken _) =>
            {
                leased.Add(candidates[0]);
                return new RouteLease(candidates[0], () => { });
            });
        var proxies = new List<string?>();
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, options, _) =>
            {
                proxies.Add(options?.Proxy);
                return Task.FromResult(proxies.Count == 1
                    ? new RunResult<VideoData>(false, ["ERROR: [youtube] Sign in to confirm you're not a bot"], null!)
                    : new RunResult<VideoData>(true, [], new VideoData { Title = "Channel", Entries = [new VideoData { ID = "abc12345678", Title = "New" }] }));
            }
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner, vpn.Object);

        var videos = (await service.CheckChannelForNewVideosAsync(channel.Id)).ToList();

        videos.Should().ContainSingle();
        proxies.Should().HaveCount(2).And.OnlyContain(proxy => proxy != null && proxy.StartsWith("socks5h://127.0.0.1:1812"));
        proxies.Should().OnlyHaveUniqueItems("the blocked server's gateway is not tried twice");
        leased.Should().HaveCount(2).And.OnlyHaveUniqueItems("each attempt takes its own connection");
        vpn.Verify(manager => manager.RotateRouteAsync(It.IsAny<string>(), true, nameof(YtDlpErrorType.BotDetection), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckChannel_ShouldReadEveryAddressAndMergeTheVideos(ChannelCheck check)
    {
        var channel = await AddChannelAsync();
        await _service.UpdateChannelUrlsAsync(channel.Id, ["https://www.youtube.com/@oldhandle", "https://www.youtube.com/@newhandle/videos", "https://www.youtube.com/@newhandle/shorts"]);
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (url, _, _) => Task.FromResult(url switch
            {
                _ when url.Contains("oldhandle") => new RunResult<VideoData>(false, ["ERROR: [youtube:tab] @oldhandle: Unable to download API page: HTTP Error 404: Not Found"], null!),
                _ when url.EndsWith("/videos") => new RunResult<VideoData>(true, [], new VideoData { Title = "Channel", Entries = [new VideoData { ID = "aaaaaaaaaaa", Title = "A" }, new VideoData { ID = "bbbbbbbbbbb", Title = "B" }] }),
                _ => new RunResult<VideoData>(true, [], new VideoData { Title = "Channel", Entries = [new VideoData { ID = "bbbbbbbbbbb", Title = "B" }, new VideoData { ID = "ccccccccccc", Title = "C" }] })
            })
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner);

        var found = await RunCheckAsync(service, check, channel.Id);

        runner.FetchCalls.Select(call => call.Url).Should().HaveCount(3);
        found.Select(video => video.Url).Should().BeEquivalentTo(
            "https://www.youtube.com/watch?v=aaaaaaaaaaa", "https://www.youtube.com/watch?v=bbbbbbbbbbb", "https://www.youtube.com/watch?v=ccccccccccc");
        (await _channelRepository.GetByIdAsync(channel.Id))!.LastCheckError.Should().BeNull("the other addresses answered");
        found.Should().OnlyContain(video => video.FoundAt != null, "the Recent view shows what a check found");
    }

    [Fact]
    public async Task CheckChannel_WhenEveryAddressFails_ShouldFailWithTheirErrors()
    {
        var channel = await AddChannelAsync();
        await _service.UpdateChannelUrlsAsync(channel.Id, ["https://www.youtube.com/@one", "https://www.youtube.com/@two"]);
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (url, _, _) => Task.FromResult(new RunResult<VideoData>(false, [$"ERROR: [youtube:tab] {url}: HTTP Error 404: Not Found"], null!))
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner);

        var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("@one").And.Contain("@two");
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task PlaylistCheck_ShouldUseTheEditedAddress(ChannelCheck check)
    {
        var playlist = await AddPlaylistAsync();
        const string address = "https://www.youtube.com/playlist?list=Moved";
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], ChannelPage("aaaaaaaaaaa")))
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner);

        await service.UpdatePlaylistUrlAsync(playlist.Id, address);
        await RunPlaylistCheckAsync(service, check, playlist.Id);

        runner.FetchCalls.Select(call => call.Url).Should().Equal(address);
    }

    [Fact]
    public async Task UpdatePlaylistUrl_ShouldKeepVideosAndSettingsAndUseTheNewExternalId()
    {
        var playlist = new Playlist
        {
            Name = "My list",
            Url = "https://www.youtube.com/playlist?list=Old",
            PlaylistId = "Old",
            IsSubscribed = true,
            DownloadFolder = "/videos",
            VpnRoute = "West"
        };
        var video = new Video { Title = "Saved", Url = "https://example.org/watch/1", FilePath = "/videos/Saved.mp4" };
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video });
        await _context.SaveChangesAsync();

        const string address = "https://www.youtube.com/watch?v=123&list=New-ID";
        await _service.UpdatePlaylistUrlAsync(playlist.Id, $"  {address}  ");

        var saved = (await _playlistRepository.GetByIdAsync(playlist.Id))!;
        saved.Url.Should().Be(address);
        saved.PlaylistId.Should().Be("New-ID");
        saved.Name.Should().Be("My list");
        saved.DownloadFolder.Should().Be("/videos");
        saved.VpnRoute.Should().Be("West");
        saved.IsSubscribed.Should().BeTrue();
        (await _context.PlaylistVideos.AsNoTracking().Include(pv => pv.Video).SingleAsync(pv => pv.PlaylistId == playlist.Id)).Video.FilePath.Should().Be("/videos/Saved.mp4");
        (await _playlistRepository.GetByPlaylistIdAsync("Old")).Should().BeNull();

        await _service.UpdatePlaylistUrlAsync(playlist.Id, "https://example.org/series/1");
        (await _playlistRepository.GetByIdAsync(playlist.Id))!.PlaylistId.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad address")]
    [InlineData("file:///tmp/list")]
    [InlineData("https://example.org/a\nhttps://example.org/b")]
    [InlineData("https://www.youtube.com/watch?v=123&list=Taken")]
    [InlineData("http://youtube.com/playlist?list=Taken")]
    public async Task UpdatePlaylistUrl_ShouldRejectInvalidAndDuplicateAddresses(string address)
    {
        const string original = "https://example.org/series";
        var playlist = await _playlistRepository.AddAsync(new Playlist { Name = "Current", Url = original });
        await _playlistRepository.AddAsync(new Playlist { Name = "Other", Url = "https://www.youtube.com/playlist?list=Taken" });

        var action = () => _service.UpdatePlaylistUrlAsync(playlist.Id, address);
        await action.Should().ThrowAsync<ArgumentException>();
        (await _playlistRepository.GetByIdAsync(playlist.Id))!.Url.Should().Be(original);
    }

    [Fact]
    public async Task UpdateChannelUrls_ShouldKeepTheFirstAsMainAndDropBlanksAndRepeats()
    {
        var channel = await AddChannelAsync();

        var saved = await _service.UpdateChannelUrlsAsync(channel.Id, [" https://www.youtube.com/@new ", "", "https://www.youtube.com/@old", "https://www.youtube.com/@NEW"]);

        saved.Url.Should().Be("https://www.youtube.com/@new");
        var stored = await _channelRepository.GetByIdAsync(channel.Id);
        stored!.Url.Should().Be("https://www.youtube.com/@new");
        stored.ExtraUrls.Should().Be("https://www.youtube.com/@old");
        stored.AllUrls.Should().Equal("https://www.youtube.com/@new", "https://www.youtube.com/@old");

        await _service.UpdateChannelUrlsAsync(channel.Id, ["https://www.youtube.com/@only"]);
        (await _channelRepository.GetByIdAsync(channel.Id))!.ExtraUrls.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://example.com/x")]
    public async Task UpdateChannelUrls_ShouldRejectMissingOrInvalidAddresses(string url)
    {
        var channel = await AddChannelAsync();

        var act = () => _service.UpdateChannelUrlsAsync(channel.Id, [url]);

        await act.Should().ThrowAsync<ArgumentException>();
        (await _channelRepository.GetByIdAsync(channel.Id))!.Url.Should().Be("https://youtube.com/@duplicates");
    }

    private async Task<Channel> AddChannelAsync()
    {
        return await _channelRepository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@duplicates",
            Name = "Duplicates",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
    }

    private static VideoData ChannelPage(params string[] videoIds) => new()
    {
        Title = "Duplicates - Videos",
        Channel = "Duplicates",
        Description = "Talks about medicine",
        ChannelID = "UCduplicates00000000000",
        ChannelFollowerCount = 1234,
        Thumbnails =
        [
            new ThumbnailData { ID = "0", Url = "http://127.0.0.1:9/banner.jpg", Width = 1060, Height = 175 },
            new ThumbnailData { ID = "7", Url = "http://127.0.0.1:9/avatar900.jpg", Width = 900, Height = 900 },
            new ThumbnailData { ID = "avatar_uncropped", Url = "http://127.0.0.1:9/avatar.jpg" }
        ],
        Entries = videoIds.Select(id => new VideoData { ID = id, Title = $"Video {id}" }).ToArray()
    };

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckChannel_ShouldFillInTheChannelsMissingDetails(ChannelCheck check)
    {
        var channel = await AddChannelAsync();
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], ChannelPage("aaaaaaaaaaa")))
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner);

        await RunCheckAsync(service, check, channel.Id);

        var saved = (await _channelRepository.GetByIdAsync(channel.Id))!;
        saved.Description.Should().Be("Talks about medicine");
        saved.ChannelId.Should().Be("UCduplicates00000000000");
        saved.SubscriberCount.Should().Be(1234);
        saved.ThumbnailUrl.Should().Be("http://127.0.0.1:9/avatar.jpg", "a channel's picture is its avatar, not a banner");
        saved.Name.Should().Be("Duplicates", "a check never renames a channel");
    }

    [Fact]
    public async Task CheckChannel_ShouldKeepTheDetailsTheChannelAlreadyHas()
    {
        var channel = await AddChannelAsync();
        channel.Description = "Mine";
        channel.ThumbnailUrl = "https://example.com/mine.jpg";
        channel.ChannelId = "UCmine";
        await _channelRepository.UpdateAsync(channel);
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], ChannelPage("aaaaaaaaaaa")))
        };
        var service = new SubscriptionService(_channelRepository, _playlistRepository, _videoRepository, _settings, runner);

        await service.CheckChannelForNewVideosAsync(channel.Id);

        var saved = (await _channelRepository.GetByIdAsync(channel.Id))!;
        saved.Description.Should().Be("Mine");
        saved.ThumbnailUrl.Should().Be("https://example.com/mine.jpg");
        saved.ChannelId.Should().Be("UCmine");
        saved.SubscriberCount.Should().Be(1234, "the follower count is always the latest");
    }

    [Fact]
    public void FillMissingDetails_ShouldNotSetAPictureAddressForAChannelCheckedThroughAVpn()
    {
        var channel = new Channel { Url = "https://youtube.com/@x", Name = "X", VpnRoute = "Proton 1" };

        var filled = SubscriptionService.FillMissingDetails(channel, ChannelPage());

        channel.ThumbnailUrl.Should().BeNull();
        filled.Should().Contain(nameof(Channel.Description));
    }

    [Fact]
    public void ChannelPicture_ShouldBeTheLargestSquareThumbnailWhenThereIsNoUncroppedAvatar()
    {
        var data = new VideoData
        {
            Thumbnails =
            [
                new ThumbnailData { ID = "0", Url = "https://x/banner", Width = 2560, Height = 424 },
                new ThumbnailData { ID = "1", Url = "https://x/small", Width = 88, Height = 88 },
                new ThumbnailData { ID = "2", Url = "https://x/large", Width = 900, Height = 900 }
            ]
        };

        SubscriptionService.ChannelPicture(data).Should().Be("https://x/large");
        SubscriptionService.ChannelPicture(new VideoData()).Should().BeNull();
        SubscriptionService.ChannelPicture(new VideoData { Thumbnail = "https://x/one" }).Should().Be("https://x/one");
    }

    private static async Task<Video[]> RunCheckAsync(SubscriptionService service, ChannelCheck check, int channelId)
    {
        return check switch
        {
            ChannelCheck.Background => (await service.CheckChannelForNewVideosAsync(channelId)).ToArray(),
            ChannelCheck.Details => (await service.CheckChannelForNewVideosWithDetailsAsync(channelId)).NewVideos.ToArray(),
            _ => (await service.CheckChannelForNewVideosStreamingAsync(channelId, _ => { })).NewVideos.ToArray()
        };
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckChannel_WhenRunTwice_ShouldNotAddDuplicateRows(ChannelCheck check)
    {
        var channel = await AddChannelAsync();
        var service = CreateServiceReturning("aaaaaaaaaaa", "bbbbbbbbbbb");

        await RunCheckAsync(service, check, channel.Id);
        await RunCheckAsync(service, check, channel.Id);

        (await _videoRepository.GetAllAsync()).Should().HaveCount(2);
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckChannel_WhenVideoIsKnownButNotDownloaded_ShouldStillReportExistingRow(ChannelCheck check)
    {
        var channel = await AddChannelAsync();
        var service = CreateServiceReturning("aaaaaaaaaaa");

        var first = await RunCheckAsync(service, check, channel.Id);
        var second = await RunCheckAsync(service, check, channel.Id);

        second.Should().ContainSingle().Which.Id.Should().Be(first.Single().Id);
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckChannel_WhenVideoIsDownloaded_ShouldSkipIt(ChannelCheck check)
    {
        var channel = await AddChannelAsync();
        await _videoRepository.AddAsync(new Video
        {
            Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa",
            Title = "Downloaded",
            ChannelId = channel.Id,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        var found = await RunCheckAsync(CreateServiceReturning("aaaaaaaaaaa"), check, channel.Id);

        found.Should().BeEmpty();
        (await _videoRepository.GetAllAsync()).Should().ContainSingle();
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckChannel_WhenKnownVideoHasNoChannel_ShouldGiveItThisChannel(ChannelCheck check)
    {
        // A video added on its own (pasted link, an earlier download) has no channel, so it would download
        // into the app's default folder instead of the channel's folder
        var channel = await AddChannelAsync();
        channel.DownloadFolder = @"O:\Youtube\Duplicates";
        await _channelRepository.UpdateAsync(channel);
        var orphan = await _videoRepository.AddAsync(new Video
        {
            Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa",
            Title = "Added on its own",
            Status = DownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        });

        var found = await RunCheckAsync(CreateServiceReturning("aaaaaaaaaaa"), check, channel.Id);

        found.Should().ContainSingle().Which.ChannelId.Should().Be(channel.Id);
        var stored = await _videoRepository.GetByUrlAsync(orphan.Url);
        stored!.ChannelId.Should().Be(channel.Id);
        stored.Channel!.DownloadFolder.Should().Be(@"O:\Youtube\Duplicates", "the download reads the folder from the stored channel");
    }

    [Fact]
    public async Task CheckChannel_WhenKnownVideoBelongsToAnotherChannel_ShouldLeaveItThere()
    {
        var channel = await AddChannelAsync();
        var other = await _channelRepository.AddAsync(new Channel { Url = "https://youtube.com/@other", Name = "Other", CreatedAt = DateTime.UtcNow });
        await _videoRepository.AddAsync(new Video
        {
            Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa",
            Title = "Collab",
            ChannelId = other.Id,
            CreatedAt = DateTime.UtcNow
        });

        await RunCheckAsync(CreateServiceReturning("aaaaaaaaaaa"), ChannelCheck.Streaming, channel.Id);

        (await _videoRepository.GetByUrlAsync("https://www.youtube.com/watch?v=aaaaaaaaaaa"))!.ChannelId.Should().Be(other.Id);
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckChannel_WhenSameEntryIsListedTwice_ShouldReportItOnce(ChannelCheck check)
    {
        var channel = await AddChannelAsync();

        var found = await RunCheckAsync(CreateServiceReturning("aaaaaaaaaaa", "aaaaaaaaaaa"), check, channel.Id);

        found.Should().ContainSingle();
        (await _videoRepository.GetAllAsync()).Should().ContainSingle();
    }

    #endregion

    [Theory]
    [InlineData(ChannelCheck.Background, false)]
    [InlineData(ChannelCheck.Details, false)]
    [InlineData(ChannelCheck.Streaming, false)]
    [InlineData(ChannelCheck.Background, true)]
    [InlineData(ChannelCheck.Details, true)]
    [InlineData(ChannelCheck.Streaming, true)]
    public async Task Checks_RejectImportedPartialMatchesAcrossChannels(ChannelCheck check, bool playlistCheck)
    {
        var channel = await AddChannelAsync();
        var playlist = await AddPlaylistAsync();
        await _channelRepository.AddAsync(new Channel { Name = "Other", Url = "other" });
        await FileLinkRepair.RunOnceAsync(_context);
        var video = await AddVideoAsync("aaaaaaaaaaa", channel.Id);
        video.Title = "Lesson 41 - A phrase from another talk";
        video.FilePath = Path.Combine("root", "Other", "A phrase from another talk.webm");
        video.Status = DownloadStatus.Complete;
        video.DownloadedAt = DateTime.UtcNow;
        video.FileSizeBytes = 42;
        if (playlistCheck)
            video.Url = "https://youtu.be/aaaaaaaaaaa";
        await _videoRepository.UpdateAsync(video);
        var service = CreateServiceReturning("aaaaaaaaaaa");

        var found = playlistCheck
            ? await RunPlaylistCheckAsync(service, check, playlist.Id)
            : await RunCheckAsync(service, check, channel.Id);

        found.Single().Id.Should().Be(video.Id);
        var saved = (await _videoRepository.GetByIdAsync(video.Id))!;
        saved.ShowDownloadAction.Should().BeTrue();
        saved.DownloadedAt.Should().BeNull();
        saved.FileSizeBytes.Should().BeNull();
        var pending = await service.GetPendingDownloadsAsync(playlistCheck ? null : channel.Id, playlistCheck ? playlist.Id : null);
        pending.Single().Url.Should().Be(video.Url);
    }

    [Fact]
    public async Task ChannelListings_ShouldNeverBeQueuedAsVideosOrTruncatedToVideoIds()
    {
        const string channelId = "UC12345678901234567890_-";
        const string videoId = "UC123456789";
        var channel = await AddChannelAsync();
        var listing = await AddVideoAsync(channelId, channel.Id);
        var service = CreateServiceReturning(channelId, videoId);

        var found = await RunCheckAsync(service, ChannelCheck.Streaming, channel.Id);

        found.Single().Url.Should().Be($"https://www.youtube.com/watch?v={videoId}");
        (await _videoRepository.GetByIdAsync(listing.Id)).Should().NotBeNull();
        (await _videoRepository.GetPendingCountsAsync(false))[channel.Id].Should().Be(1);
        (await _videoRepository.GetPendingDownloadsAsync(null, null)).Single().Url.Should().Be(found.Single().Url);
    }

    [Fact]
    public async Task Upgrade_RepairsOnlyWeakConflictingLinksAndKeepsTheOriginalMetadata()
    {
        var mine = await AddChannelAsync();
        await _channelRepository.AddAsync(new Channel { Name = "Other", Url = "other" });
        var shared = Path.Combine("root", mine.Name, "Episode 1.mp4");
        var foreign = Path.Combine("root", "Other", "A shared phrase.mp4");
        Video Saved(string id, string title, string path) => _context.Videos.Add(new Video
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = title,
            FilePath = path,
            ThumbnailFilePath = Path.ChangeExtension(path, ".jpg"),
            FileSizeBytes = 100,
            ChannelId = mine.Id,
            Status = DownloadStatus.Complete,
            IsFavorite = true,
            DownloadedAt = DateTime.UtcNow
        }).Entity;
        var wrong = Saved("aaaaaaaaaaa", "Series 41 - A shared phrase", foreign);
        Saved("bbbbbbbbbbb", "Episode 1", shared);
        var duplicate = Saved("ccccccccccc", "Episode 10", shared);
        Saved("ddddddddddd", "A shared phrase", foreign);
        Saved("eeeeeeeeeee", "Different title", foreign);
        Saved("fffffffffff", "Part 2 - A shared phrase", foreign).InfoJsonPath = "metadata.info.json";
        Saved("ggggggggggg", "Part 3 - A shared phrase", foreign).IsArchived = true;
        Saved("hhhhhhhhhhh", "Part 4 - A shared phrase", foreign).FileRemovedAt = DateTime.UtcNow;
        Saved("iiiiiiiiiii", "Part 5 - A shared phrase", foreign).Quality = "720p";
        Saved("jjjjjjjjjjj", "Part 6 - Clip [jjjjjjjjjjj]", Path.Combine("Other", "Clip [jjjjjjjjjjj].mp4"));
        Saved("kkkkkkkkkkk", "Episode 3 extended", Path.Combine(mine.Name, "Episode 3.mp4"));
        await _context.SaveChangesAsync();

        (await FileLinkRepair.RunOnceAsync(_context)).Should().Be(2);
        (await FileLinkRepair.RunOnceAsync(_context)).Should().Be(0);
        var pending = await _context.Videos.AsNoTracking().Where(v => v.Status == DownloadStatus.Queued).ToListAsync();
        pending.Select(v => v.Id).Should().BeEquivalentTo(new[] { wrong.Id, duplicate.Id });
        pending.Should().OnlyContain(v => v.FilePath == null && v.ThumbnailFilePath == null &&
            v.FileSizeBytes == null && v.DownloadedAt == null && v.IsFavorite);
        var backups = await _context.Database.SqlQueryRaw<string>("SELECT FilePath AS Value FROM RepairedFileLinks").ToListAsync();
        backups.Should().BeEquivalentTo(new[] { shared, foreign });
    }

    [Fact]
    public async Task Upgrade_ReusesAnotherCopyOfTheSameVideoWithoutSchedulingDuplicates()
    {
        var channel = await AddChannelAsync();
        var other = await _channelRepository.AddAsync(new Channel { Name = "Other", Url = "other" });
        var correct = Path.Combine(channel.Name, "Episode 1.mp4");
        foreach (var id in new[] { "aaaaaaaaaaa", "bbbbbbbbbbb" })
        {
            var wrong = await AddVideoAsync(id, channel.Id);
            wrong.Status = DownloadStatus.Complete;
            wrong.Title = "Series 1";
            wrong.FilePath = Path.Combine(other.Name, "1.mp4");
            await _videoRepository.UpdateAsync(wrong);
            var saved = await AddVideoAsync(id, id == "aaaaaaaaaaa" ? channel.Id : other.Id);
            saved.Status = DownloadStatus.Complete;
            saved.Title = "Episode 1";
            saved.FilePath = id == "aaaaaaaaaaa" ? correct : Path.Combine(other.Name, "Episode 1.mp4");
            await _videoRepository.UpdateAsync(saved);
        }

        (await FileLinkRepair.RunOnceAsync(_context)).Should().Be(2);
        var rows = await _context.Videos.AsNoTracking().OrderBy(v => v.Id).ToListAsync();
        rows[0].FilePath.Should().Be(correct);
        rows[0].IsDownloaded.Should().BeTrue();
        rows[2].FilePath.Should().BeNull();
        (await _videoRepository.GetPendingDownloadsAsync(null, null)).Should().BeEmpty();
        (await _videoRepository.CheckSubscriptionEntryAsync("bbbbbbbbbbb", false))!.Id.Should().Be(rows[3].Id);
    }

    [Fact]
    public async Task DetailedCheck_DistinguishesAccessibleOfflineAndUnverifiedFiles()
    {
        var channel = await AddChannelAsync();
        await _channelRepository.AddAsync(new Channel { Name = "Other", Url = "other" });
        var file = typeof(SubscriptionServiceTests).Assembly.Location;
        var ids = new[] { "aaaaaaaaaaa", "bbbbbbbbbbb", "ccccccccccc", "ddddddddddd" };
        string?[] paths = [file, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()), Path.Combine("Other", "ccccccccccc.mp4"), null];
        for (var i = 0; i < ids.Length; i++)
        {
            var video = await AddVideoAsync(ids[i], channel.Id);
            video.Status = DownloadStatus.Complete;
            video.FilePath = paths[i];
            await _videoRepository.UpdateAsync(video);
        }

        var result = await CreateServiceReturning(ids).CheckChannelForNewVideosWithDetailsAsync(channel.Id);
        result.ToolOutput.Should().ContainSingle(line => line.Contains("Downloaded: aaaaaaaaaaa") && line.Contains(file));
        result.ToolOutput.Should().Contain(line => line.Contains("File unavailable or drive offline: bbbbbbbbbbb"));
        result.ToolOutput.Should().Contain(line => line.Contains("Unverified file in another channel: ccccccccccc"));
        result.ToolOutput.Should().Contain(line => line.Contains("Marked complete without a linked file: ddddddddddd"));
        result.NewVideos.Should().BeEmpty();
    }

    #region Video Count Tests

    private async Task<Video> AddVideoAsync(string id, int? channelId)
    {
        return await _videoRepository.AddAsync(new Video
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = id,
            ChannelId = channelId,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });
    }

    private async Task<Playlist> AddPlaylistAsync()
    {
        return await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=counts",
            Name = "Counts",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
    }

    private static async Task<Video[]> RunPlaylistCheckAsync(SubscriptionService service, ChannelCheck check, int playlistId)
    {
        return check switch
        {
            ChannelCheck.Background => (await service.CheckPlaylistForNewVideosAsync(playlistId)).ToArray(),
            ChannelCheck.Details => (await service.CheckPlaylistForNewVideosWithDetailsAsync(playlistId)).NewVideos.ToArray(),
            _ => (await service.CheckPlaylistForNewVideosStreamingAsync(playlistId, _ => { })).NewVideos.ToArray()
        };
    }

    [Theory]
    [InlineData("https://youtu.be/removed0001")]
    [InlineData("https://www.youtube.com/shorts/removed0001")]
    [InlineData("https://www.youtube.com/watch?v=removed0001&list=uploads")]
    public async Task Checks_RecognizeUnavailableAlternateLinksWithoutMatchingPlaylistParameters(string url)
    {
        var channel = await AddChannelAsync();
        await _videoRepository.AddAsync(new Video
        {
            Title = "Removed",
            Url = url,
            ChannelId = channel.Id,
            Status = DownloadStatus.Failed,
            ErrorMessage = "[VideoUnavailable] Removed"
        });
        await _videoRepository.AddAsync(new Video
        {
            Title = "Unrelated",
            Url = "https://www.youtube.com/watch?v=eeeeeeeeeee&list=bbbbbbbbbbb",
            Status = DownloadStatus.Complete
        });

        var service = CreateServiceReturning("removed0001", "bbbbbbbbbbb");
        var found = await RunCheckAsync(service, ChannelCheck.Background, channel.Id);

        found.Should().ContainSingle().Which.Url.Should().Be("https://www.youtube.com/watch?v=bbbbbbbbbbb");
        (await _videoRepository.GetByUrlAsync(url))!.IsMissing.Should().BeTrue();
    }

    [Theory]
    [InlineData(ChannelCheck.Background, false)]
    [InlineData(ChannelCheck.Details, false)]
    [InlineData(ChannelCheck.Streaming, false)]
    [InlineData(ChannelCheck.Background, true)]
    [InlineData(ChannelCheck.Details, true)]
    [InlineData(ChannelCheck.Streaming, true)]
    public async Task Checks_SkipUnavailableVideosAndKeepRetryableFailures(ChannelCheck check, bool playlistCheck)
    {
        var channel = await AddChannelAsync();
        var playlist = await AddPlaylistAsync();
        var removed = await AddVideoAsync("removed0001", channel.Id);
        removed.Status = DownloadStatus.Failed;
        removed.ErrorMessage = "[VideoUnavailable] ERROR: Video unavailable. Copyright removal request";
        await _videoRepository.UpdateAsync(removed);
        var missing = await AddVideoAsync("bbbbbbbbbbb", channel.Id);
        missing.IsMissing = true;
        await _videoRepository.UpdateAsync(missing);
        var queued = await AddVideoAsync("ccccccccccc", channel.Id);
        var retry = await AddVideoAsync("ddddddddddd", channel.Id);
        retry.Status = DownloadStatus.Failed;
        retry.ErrorMessage = "[NetworkError] Connection timed out";
        await _videoRepository.UpdateAsync(retry);
        var saved = await AddVideoAsync("eeeeeeeeeee", channel.Id);
        saved.Status = DownloadStatus.Complete;
        await _videoRepository.UpdateAsync(saved);
        var service = CreateServiceWithEntries(
            new VideoData { ID = "removed0001", Title = "youtube video #removed0001" },
            new VideoData { ID = "bbbbbbbbbbb", Title = "Already missing" },
            new VideoData { ID = "ccccccccccc", Title = " [PRIVATE VIDEO] " },
            new VideoData { ID = "ddddddddddd", Title = "Try again" },
            new VideoData { ID = "eeeeeeeeeee", Title = "[Deleted video]" },
            new VideoData { ID = "fffffffffff", Title = "[Deleted video]" },
            new VideoData { ID = "ggggggggggg", Title = "[Private video]" },
            new VideoData { ID = "hhhhhhhhhhh", Title = "How to share a private video" });

        var found = playlistCheck
            ? await RunPlaylistCheckAsync(service, check, playlist.Id)
            : await RunCheckAsync(service, check, channel.Id);

        found.Select(v => v.Title).Should().BeEquivalentTo(["Try again", "How to share a private video"], "a title that is only the ID gives way to the list's");
        (await _videoRepository.GetAllAsync()).Should().HaveCount(6);
        (await _videoRepository.GetByIdAsync(removed.Id))!.IsMissing.Should().BeTrue();
        (await _videoRepository.GetByIdAsync(queued.Id))!.IsMissing.Should().BeTrue();
        (await _videoRepository.GetByIdAsync(saved.Id))!.IsMissing.Should().BeFalse();
        var pending = await service.GetPendingDownloadsAsync(playlistCheck ? null : channel.Id, playlistCheck ? playlist.Id : null);
        pending.Select(v => v.Url).Should().BeEquivalentTo(found.Select(v => v.Url));
    }

    [Fact]
    public async Task GetAllChannelSubscriptionsAsync_ShouldIncludeVideoCounts()
    {
        var channel = await AddChannelAsync();
        await AddVideoAsync("aaaaaaaaaaa", channel.Id);
        await AddVideoAsync("bbbbbbbbbbb", channel.Id);
        await AddVideoAsync("ccccccccccc", null);

        var result = (await _service.GetAllChannelSubscriptionsAsync()).Single();

        result.VideoCount.Should().Be(2);
    }

    [Fact]
    public async Task GetChannelVideosAsync_ShouldReturnNewestVideosUpToTheLimit()
    {
        var channel = await AddChannelAsync();
        await AddVideoAsync("aaaaaaaaaaa", channel.Id);
        await AddVideoAsync("bbbbbbbbbbb", channel.Id);
        await AddVideoAsync("ccccccccccc", null);

        (await _service.GetChannelVideosAsync(channel.Id, 10)).Should().HaveCount(2);
        (await _service.GetChannelVideosAsync(channel.Id, 1)).Should().HaveCount(1);
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckPlaylist_ShouldStoreWhichVideosBelongToIt(ChannelCheck check)
    {
        var playlist = await AddPlaylistAsync();
        var service = CreateServiceReturning("aaaaaaaaaaa", "bbbbbbbbbbb", "bbbbbbbbbbb");

        await RunPlaylistCheckAsync(service, check, playlist.Id);
        await RunPlaylistCheckAsync(service, check, playlist.Id);

        (await _service.GetAllPlaylistSubscriptionsAsync()).Single().VideoCount.Should().Be(2);
        (await _context.PlaylistVideos.CountAsync(pv => pv.PlaylistId == playlist.Id)).Should().Be(2);
    }

    [Theory]
    [InlineData(ChannelCheck.Background)]
    [InlineData(ChannelCheck.Details)]
    [InlineData(ChannelCheck.Streaming)]
    public async Task CheckPlaylist_WhenVideoIsKnownButNotDownloaded_ShouldStillReportIt(ChannelCheck check)
    {
        var playlist = await AddPlaylistAsync();
        var service = CreateServiceReturning("aaaaaaaaaaa");

        await RunPlaylistCheckAsync(service, check, playlist.Id);
        var second = await RunPlaylistCheckAsync(service, check, playlist.Id);

        second.Should().ContainSingle();
    }

    #endregion
}
