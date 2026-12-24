using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

public class SubscriptionsContextMenuAndDetailsTests : IDisposable
{
    private readonly Mock<ISubscriptionService> _service = new();
    private readonly Mock<IChannelAvatarService> _avatarService = new();
    private readonly AppSettings _settings = new();
    private readonly SubscriptionsViewModel _viewModel;
    private readonly string _tempDir;

    public SubscriptionsContextMenuAndDetailsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio-sub-vm-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(Array.Empty<Channel>());
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(Array.Empty<Playlist>());
        _service.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());

        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:1080";

        _viewModel = new SubscriptionsViewModel(
            _service.Object,
            new BackgroundPollingService(_service.Object, _settings),
            _settings,
            avatarService: _avatarService.Object);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Remove_WhileTheListIsReadAgain_ShouldTakeTheRowOut(bool channel)
    {
        // Every read returns new objects, as the database does
        var removed = false;
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(() => removed && channel ? [] : [new Channel { Id = 1, Name = "Chan", Url = "https://www.youtube.com/@chan" }]);
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(() => removed && !channel ? [] : [new Playlist { Id = 1, Name = "PL", Url = "https://www.youtube.com/playlist?list=PL1" }]);
        await _viewModel.ReloadAsync();
        object row = channel ? _viewModel.Channels.Single() : _viewModel.Playlists.Single();

        var oldRead = new TaskCompletionSource<IEnumerable<Playlist>>();
        Task? reading = null;
        _viewModel.RemoveEntryAsync = async _ =>
        {
            await _viewModel.ReloadAsync();
            _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).Returns(oldRead.Task);
            reading = _viewModel.ReloadAsync();
            await Task.Delay(100);
            _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(() => channel ? [new Playlist { Id = 1, Name = "PL", Url = "https://www.youtube.com/playlist?list=PL1" }] : []);
            removed = true;
        };
        await _viewModel.RemovePendingEntryCoreAsync(row);
        oldRead.SetResult([new Playlist { Id = 1, Name = "PL", Url = "https://www.youtube.com/playlist?list=PL1" }]);
        await reading!;

        _viewModel.Channels.Should().HaveCount(channel ? 0 : 1);
        _viewModel.Playlists.Should().HaveCount(channel ? 1 : 0);
        _viewModel.FilteredChannels.Should().HaveCount(channel ? 0 : 1);
        _viewModel.FilteredPlaylists.Should().HaveCount(channel ? 1 : 0);
    }

    [Fact]
    public async Task CopySubscriptionUrlCommand_ShouldCopyChannelAndPlaylistUrls()
    {
        string? copied = null;
        _viewModel.CopyTextAsync = text =>
        {
            copied = text;
            return Task.FromResult(true);
        };

        var channel = new Channel { Id = 1, Name = "Chan", Url = "https://www.youtube.com/@chan" };
        await _viewModel.CopySubscriptionUrlCommand.ExecuteAsync(channel);
        copied.Should().Be("https://www.youtube.com/@chan");

        var playlist = new Playlist { Id = 2, Name = "PL", Url = "https://www.youtube.com/playlist?list=PL123" };
        await _viewModel.CopySubscriptionUrlCommand.ExecuteAsync(playlist);
        copied.Should().Be("https://www.youtube.com/playlist?list=PL123");
    }

    [Fact]
    public async Task EditVpnRouteCommand_ForChannel_ShouldOpenDialogAndSaveRoute()
    {
        var channel = new Channel { Id = 5, Name = "Routed Channel", Url = "https://www.youtube.com/@routed", VpnRoute = null };

        _viewModel.EditVpnRouteCommand.Execute(channel);

        _viewModel.IsEditVpnRouteOpen.Should().BeTrue();
        _viewModel.EditingVpnRouteName.Should().Be("Routed Channel");
        _viewModel.EditingVpnRouteChoice.Should().Be(VpnRoutes.Default);

        _viewModel.EditingVpnRouteChoice = "Proton 1";
        await _viewModel.SaveVpnRouteCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetChannelVpnRouteAsync(5, "Proton 1"), Times.Once);
        _viewModel.IsEditVpnRouteOpen.Should().BeFalse();
    }

    [Fact]
    public async Task EditVpnRouteCommand_ForPlaylist_ShouldSaveDirectAndCancelCleanly()
    {
        var playlist = new Playlist { Id = 8, Name = "Routed Playlist", Url = "https://www.youtube.com/playlist?list=PL8", VpnRoute = "Direct" };

        _viewModel.EditVpnRouteCommand.Execute(playlist);
        _viewModel.IsEditVpnRouteOpen.Should().BeTrue();
        _viewModel.EditingVpnRouteChoice.Should().Be(VpnRoutes.Direct);

        _viewModel.CancelEditVpnRouteCommand.Execute(null);
        _viewModel.IsEditVpnRouteOpen.Should().BeFalse();
        _service.Verify(s => s.SetPlaylistVpnRouteAsync(It.IsAny<int>(), It.IsAny<string?>()), Times.Never);

        _viewModel.EditVpnRouteCommand.Execute(playlist);
        _viewModel.EditingVpnRouteChoice = VpnRoutes.Default;
        await _viewModel.SaveVpnRouteCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetPlaylistVpnRouteAsync(8, null), Times.Once);
    }

    [Fact]
    public async Task ShowChannelDetailsCommand_ShouldLoadStatisticsAndAutoCacheMissingAvatar()
    {
        var cachedAvatar = Path.Combine(_tempDir, "avatar.jpg");
        var cachedBanner = Path.Combine(_tempDir, "banner.jpg");
        await File.WriteAllBytesAsync(cachedAvatar, new byte[] { 1, 2, 3 });
        await File.WriteAllBytesAsync(cachedBanner, new byte[] { 4, 5, 6 });

        var channel = new Channel
        {
            Id = 20,
            Name = "Detail Channel",
            Url = "https://www.youtube.com/@detail",
            ThumbnailUrl = "https://cdn.example.com/avatar.jpg",
            ThumbnailFilePath = Path.Combine(_tempDir, "missing-avatar.jpg"), // does not exist on disk
            BannerUrl = "https://cdn.example.com/banner.jpg",
            VpnRoute = VpnRoutes.Direct
        };

        var expectedStats = new ChannelStatistics
        {
            ChannelId = 20,
            TotalVideos = 40,
            DownloadedCount = 25,
            PendingCount = 15,
            MissingCount = 2,
            FavoritesCount = 5,
            WatchedCount = 10,
            TotalSizeBytes = 2L * 1024 * 1024 * 1024,
            TotalDurationSeconds = 7200,
            SubscriberCount = 50_000,
            LastChecked = DateTime.UtcNow
        };

        _service.Setup(s => s.GetChannelVideosAsync(20, It.IsAny<int>()))
            .ReturnsAsync([new Video { Id = 1, Url = "https://www.youtube.com/watch?v=a", Title = "Vid A" }]);
        _service.Setup(s => s.GetChannelStatisticsAsync(20))
            .ReturnsAsync(expectedStats);
        _avatarService.Setup(a => a.CacheChannelMediaAsync(channel, null, null, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChannelMediaCacheResult(cachedAvatar, cachedBanner));

        await _viewModel.ShowChannelDetailsCommand.ExecuteAsync(channel);

        _viewModel.IsChannelDetailsOpen.Should().BeTrue();
        _viewModel.DetailsStats.Should().BeSameAs(expectedStats);
        _viewModel.ChannelVideos.Should().HaveCount(1);
        channel.ThumbnailFilePath.Should().Be(cachedAvatar);
        channel.BannerFilePath.Should().Be(cachedBanner);
        _service.Verify(s => s.UpdateChannelMediaPathsAsync(20, cachedAvatar, cachedBanner), Times.Once);
    }

    [Fact]
    public async Task RefreshChannelAvatarCommand_ShouldForceRefreshAndPersistPaths()
    {
        var freshAvatar = Path.Combine(_tempDir, "fresh-avatar.jpg");
        await File.WriteAllBytesAsync(freshAvatar, new byte[] { 7, 8, 9 });

        var channel = new Channel
        {
            Id = 21,
            Name = "Refresh Channel",
            Url = "https://www.youtube.com/@refresh",
            ThumbnailUrl = "https://cdn.example.com/avatar.jpg",
            ThumbnailFilePath = freshAvatar
        };

        _avatarService.Setup(a => a.CacheChannelMediaAsync(channel, null, null, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChannelMediaCacheResult(freshAvatar, null));

        await _viewModel.RefreshChannelAvatarCommand.ExecuteAsync(channel);

        _avatarService.Verify(a => a.CacheChannelMediaAsync(channel, null, null, true, It.IsAny<CancellationToken>()), Times.Once);
        _service.Verify(s => s.UpdateChannelMediaPathsAsync(21, freshAvatar, null), Times.Once);
    }

    [Fact]
    public async Task ShowChannelDetailsCommand_ShouldSkipDirectMediaCache_WhenAutomaticVpnGatewayConfigured()
    {
        var channel = new Channel
        {
            Id = 22,
            Name = "VPN Channel",
            Url = "https://www.youtube.com/@vpn",
            ThumbnailUrl = "https://cdn.example.com/avatar.jpg",
            BannerUrl = "https://cdn.example.com/banner.jpg",
            VpnRoute = null // App default uses configured automatic VPN gateways
        };

        _service.Setup(s => s.GetChannelVideosAsync(22, It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<Video>());
        _service.Setup(s => s.GetChannelStatisticsAsync(22))
            .ReturnsAsync(new ChannelStatistics { ChannelId = 22 });

        await _viewModel.ShowChannelDetailsCommand.ExecuteAsync(channel);

        _viewModel.IsChannelDetailsOpen.Should().BeTrue();
        _avatarService.Verify(
            a => a.CacheChannelMediaAsync(It.IsAny<Channel>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
