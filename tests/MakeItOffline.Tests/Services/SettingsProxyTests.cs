using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using static MakeItOffline.Tests.Helpers.DownloadHarness;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The proxy of Settings → Network for everything yt-dlp reads besides downloads: checks, playlist lists, comments and
/// metadata, as in Tartube. No network and no real yt-dlp.
/// </summary>
public sealed class SettingsProxyTests : IAsyncLifetime
{
    private const string One = "socks5://user:secret@one.invalid:1080";
    private const string First = "http://user:secret@first.invalid:8001";
    private const string Second = "socks5://second.invalid:1080";
    private const string Home = "https://www.youtube.com/@channel";
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync()
    {
        _harness = await CreateAsync();
        _harness.Settings.VpnGateways = string.Empty;
        _harness.Settings.Proxy = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Socks5,
            Host = "one.invalid",
            Port = 1080,
            Username = "user",
            Password = "secret"
        };
        _harness.Details = new VideoData
        {
            ID = "list",
            Title = "List",
            Entries = [new VideoData { ID = "bbbbbbbbbbb", Title = "One", Url = "https://www.youtube.com/watch?v=bbbbbbbbbbb" }]
        };
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private void UseList(string list = First + "\n" + Second) =>
        _harness.Settings.Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = list };

    private void UseVpnPool() => _harness.Settings.VpnGateways = $"{Route}={RouteAddress}";

    private SubscriptionService Subscriptions() => new(new ChannelRepository(_harness.Factory), new PlaylistRepository(_harness.Factory),
        _harness.Videos, _harness.Settings, _harness.Runner);

    private Task<Channel> AddChannelAsync(string? route = null) => new ChannelRepository(_harness.Factory).AddAsync(
        new Channel { Url = Home + "/videos", Name = "Channel", IsSubscribed = true, VpnRoute = route, CreatedAt = DateTime.UtcNow });

    private Task<Playlist> AddPlaylistAsync() => new PlaylistRepository(_harness.Factory).AddAsync(
        new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Playlist", IsSubscribed = true, CreatedAt = DateTime.UtcNow });

    private IEnumerable<string?> FetchProxies => _harness.Fetches.Select(run => Last(run, "--proxy"));

    [Fact]
    public async Task EveryReadOfASource_ShouldUseTheProxy()
    {
        var service = Subscriptions();
        var channel = await AddChannelAsync();
        var playlist = await AddPlaylistAsync();

        await service.CheckChannelForNewVideosAsync(channel.Id);
        await service.CheckPlaylistForNewVideosAsync(playlist.Id);
        await service.FetchChannelMetadataAsync(channel);
        await service.FetchPlaylistMetadataAsync(playlist);
        await service.FetchVideoAsync(Url, null);
        await service.FetchVideoWithCommentsAsync(Url, null);
        await service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.Videos | ChannelSourceKinds.Playlists);

        FetchProxies.Should().HaveCount(8).And.OnlyContain(proxy => proxy == One);
    }

    [Theory]
    [InlineData(null, RouteAddress)]
    [InlineData(Route, RouteAddress)]
    [InlineData(VpnRoutes.Direct, One)]
    public async Task AVpnRoute_ShouldReplaceTheProxy_AsForDownloads(string? route, string proxy)
    {
        UseVpnPool();

        await Subscriptions().CheckChannelForNewVideosAsync((await AddChannelAsync(route)).Id);
        await new PlaylistInfoService(_harness.Runner, _harness.Logger, _harness.Settings).GetPlaylistInfoAsync("https://www.youtube.com/playlist?list=PL1", route);
        FetchProxies.Should().HaveCount(2).And.OnlyContain(used => used == proxy);

        _harness.Fetches.Clear();
        await _harness.Service().FetchVideoInfoAsync(new DownloadItem { Url = Url, VpnRoute = route });
        FetchProxies.Should().Equal([proxy], "a download's own fetch goes the same way");
    }

    [Fact]
    public async Task TheList_ShouldGiveEachReadItsNextProxy_AndSkipOneThatRests()
    {
        UseList();
        var downloads = _harness.Service();
        var service = Subscriptions();
        service.ProxyRotator = downloads.ProxyRotator;
        var channel = await AddChannelAsync();

        await service.CheckChannelForNewVideosAsync(channel.Id);
        await service.CheckChannelForNewVideosAsync(channel.Id);
        FetchProxies.Should().Equal(First, Second);

        downloads.ProxyRotator.Rest(First, "RateLimited");
        await service.CheckChannelForNewVideosAsync(channel.Id);
        FetchProxies.Last().Should().Be(Second);
    }

    [Fact]
    public async Task AListWithoutAUsableProxy_ShouldFailTheCheck_NotGoOutDirectly()
    {
        UseList("nothing usable");
        var channel = await AddChannelAsync();

        var result = await Subscriptions().CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        _harness.Runner.FetchCalls.Should().BeEmpty();
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(Loc.T("Download.ProxyListNoUsableProxy"));
    }

    [Fact]
    public async Task APlaylistsList_ShouldUseTheProxy()
    {
        var service = new PlaylistInfoService(_harness.Runner, _harness.Logger, _harness.Settings);

        await service.GetPlaylistInfoAsync("https://www.youtube.com/playlist?list=PL1");
        await service.GetPlaylistVideosAsync("https://www.youtube.com/playlist?list=PL1");

        FetchProxies.Should().Equal(One, One);
    }

    [Theory]
    [InlineData(false, One)]
    [InlineData(true, RouteAddress)]
    public async Task CommentsAndSideFiles_ShouldUseTheProxy_UnlessARouteReplacesIt(bool vpn, string proxy)
    {
        if (vpn)
            UseVpnPool();
        var file = Path.Combine(_harness.Folder, "Talk.mp4");
        await File.WriteAllTextAsync(file, "video");
        var video = await _harness.Videos.AddAsync(new Video
        {
            Url = Url,
            Title = "Talk",
            FilePath = file,
            Status = Avalonia.Models.Data.DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.FetchVideoAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .ReturnsAsync(new RunResult<VideoData>(true, [], new VideoData { Title = "Talk" }));
        // The site access of the app, which comes after the route, must not put the proxy back
        var access = _harness.Service().ApplySiteAccessOptions;

        await new VideoCommentsService(_harness.Videos, _harness.Settings, _harness.Runner, access).FetchAsync(video);
        await new MetadataRefreshService(_harness.Videos, subscriptions.Object, _harness.Settings, _harness.Runner, access,
            _ => Mock.Of<IOperationLog>(), (_, _) => Task.FromResult(true), null).RefreshAsync([video.Id], "Test");

        _harness.Runner.DownloadCalls.Select(call => call.Options!.Proxy).Should().Equal(proxy, proxy);
    }

    [Fact]
    public async Task ThePictureOfAMetadataRefresh_ShouldUseTheProxy()
    {
        using var proxy = new FakeProxyServer();
        UseList($"http://{FakeProxyServer.Login}@127.0.0.1:{proxy.Port}");
        var picture = Path.Combine(_harness.Folder, "talk.jpg");
        await File.WriteAllTextAsync(picture, "old");
        var video = await _harness.Videos.AddAsync(new Video { Url = Url, Title = "Talk", ThumbnailFilePath = picture, CreatedAt = DateTime.UtcNow });
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.FetchVideoAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .ReturnsAsync(new RunResult<VideoData>(true, [], new VideoData { Title = "Talk", Thumbnail = "http://pictures.invalid/talk.jpg" }));

        await new MetadataRefreshService(_harness.Videos, subscriptions.Object, _harness.Settings, _harness.Runner, null,
            _ => Mock.Of<IOperationLog>(), null, null).RefreshAsync([video.Id], "Test");

        proxy.Requests.Should().Equal("http http://pictures.invalid/talk.jpg");
        (await File.ReadAllTextAsync(picture)).Should().Be(FakeProxyServer.Body);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheShownCommand_ShouldNameTheProxyWithoutItsLogin_AndOnlyOnce(bool list)
    {
        if (list)
            UseList(First);
        var lines = new List<string>();

        await Subscriptions().CheckChannelForNewVideosStreamingAsync((await AddChannelAsync()).Id, lines.Add);

        var command = lines.Where(line => line.StartsWith("> yt-dlp", StringComparison.Ordinal)).Should().ContainSingle().Subject;
        command.Should().Contain("--proxy").And.Contain("***@").And.Contain(list ? "first.invalid" : "one.invalid");
        lines.Should().NotContain(line => line.Contains("secret"));
    }

    [Fact]
    public async Task AnErrorThatNamesTheProxy_ShouldNotShowItsLogin()
    {
        var ytDlp = Path.Combine(_harness.Folder, OperatingSystem.IsWindows() ? "yt-dlp.cmd" : "yt-dlp");
        await File.WriteAllTextAsync(ytDlp, OperatingSystem.IsWindows()
            ? $"@echo off\r\necho ERROR: no connection to {One} 1>&2\r\nexit /b 1\r\n"
            : $"#!/bin/sh\necho 'ERROR: no connection to {One}' >&2\nexit 1\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(ytDlp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var runner = new YoutubeDlRunner(_harness.Settings) { YoutubeDLPath = ytDlp, FFmpegPath = "ffmpeg", OutputFolder = _harness.Folder };

        var fetched = await runner.RunVideoDataFetchAsync(Url);
        var downloaded = await runner.RunVideoDownloadAsync(Url);

        foreach (var output in new[] { fetched.ErrorOutput, downloaded.ErrorOutput })
            string.Join("\n", output).Should().Contain("one.invalid").And.NotContain("secret");
    }
}
