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
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using Check = MakeItOffline.Tests.Services.SubscriptionServiceTests.ChannelCheck;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A channel saved with its plain address: yt-dlp lists its tabs (Videos, Shorts), each with its videos inside.
/// </summary>
public sealed class ChannelHomeCheckTests : IDisposable
{
    private const string Home = "https://www.youtube.com/@several";
    private const string ChannelId = "UCaaaaaaaaaaaaaaaaaaaaaa";
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };
    private readonly List<(string Url, string Options)> _asked = [];
    private string[] _errors = [];

    public ChannelHomeCheckTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(factory);
        _playlists = new PlaylistRepository(factory);
        _videos = new VideoRepository(factory);
    }

    public void Dispose() => _connection.Dispose();

    private static VideoData[] Videos(params string[] ids) => ids.Select(id => new VideoData { ID = id, Title = $"Video {id}" }).ToArray();

    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
    {
        FetchHandler = (url, options, _) =>
        {
            _asked.Add((url, options?.ToString() ?? ""));
            VideoData Tab(string name, params string[] ids) =>
                new() { ID = ChannelId, Title = name, WebpageUrl = $"{Home}/{name}", Entries = Videos(ids) };
            var videos = Tab("videos", "video000001", "video000002", "both0000001");
            var shorts = Tab("shorts", "short000001", "both0000001");
            var data = url.EndsWith("/videos", StringComparison.Ordinal) ? videos
                : url.EndsWith("/shorts", StringComparison.Ordinal) ? shorts
                : new VideoData { ID = "@several", Title = "Several", Entries = [videos, shorts] };
            return Task.FromResult(new RunResult<VideoData>(true, _errors, data));
        }
    });

    private async Task<List<string>> CheckAsync(Check check, int id, List<string>? output = null)
    {
        var service = Service();
        var found = check switch
        {
            Check.Background => await service.CheckChannelForNewVideosAsync(id),
            Check.Details => (await service.CheckChannelForNewVideosWithDetailsAsync(id)).NewVideos,
            _ => (await service.CheckChannelForNewVideosStreamingAsync(id, line => output?.Add(line))).NewVideos
        };
        return found.Select(v => v.Url[^11..]).ToList();
    }

    [Theory]
    [InlineData(Check.Background)]
    [InlineData(Check.Details)]
    [InlineData(Check.Streaming)]
    public async Task Check_ShouldFindTheVideosOfEveryTab(Check check)
    {
        var channel = await _channels.AddAsync(new Channel { Url = Home, Name = "Several", IsSubscribed = true });

        (await CheckAsync(check, channel.Id)).Should().BeEquivalentTo("video000001", "video000002", "both0000001", "short000001");
        _asked.Should().ContainSingle("the plain address already has the videos of its tabs");
    }

    [Fact]
    public async Task Check_WithARange_ShouldReadItFromEachTab()
    {
        var channel = await _channels.AddAsync(new Channel { Url = Home, Name = "Several", IsSubscribed = true, PlaylistStart = 1, PlaylistEnd = 2 });

        (await CheckAsync(Check.Streaming, channel.Id)).Should().BeEquivalentTo("video000001", "video000002", "short000001", "both0000001");
        _asked.Select(a => a.Url).Should().Equal(Home, $"{Home}/videos", $"{Home}/shorts");
        _asked.Skip(1).Should().OnlyContain(a => a.Options.Contains("--playlist-end"));
    }

    [Fact]
    public async Task Check_ShouldShowItsCommandBeforeTheLog()
    {
        var channel = await _channels.AddAsync(new Channel { Url = Home, Name = "Several", IsSubscribed = true });
        var output = new List<string>();

        await CheckAsync(Check.Streaming, channel.Id, output);

        output[0].Should().StartWith("> yt-dlp ").And.Contain("--flat-playlist").And.EndWith($"-- \"{Home}\"");
        output.Count(line => line.StartsWith("> yt-dlp", StringComparison.Ordinal)).Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Check_ShouldShowErrorsAndCommands_OnlyWhenTheTerminalShowsThem(bool shown)
    {
        _errors = ["WARNING: refused https://cdn.example.com/a?token=abc123"];
        _settings.TerminalCheckErrors = _settings.TerminalCommands = shown;
        var channel = await _channels.AddAsync(new Channel { Url = Home, Name = "Several", IsSubscribed = true });
        var streamed = new List<string>();

        await CheckAsync(Check.Streaming, channel.Id, streamed);
        var details = (await Service().CheckChannelForNewVideosWithDetailsAsync(channel.Id)).ToolOutput;

        foreach (var output in new[] { streamed, details })
        {
            output.Any(l => l.StartsWith("> yt-dlp", StringComparison.Ordinal)).Should().Be(shown);
            output.Any(l => l.EndsWith("yt-dlp stderr:", StringComparison.Ordinal)).Should().Be(shown);
            output.Contains("  WARNING: refused https://cdn.example.com/a?token=***").Should().Be(shown);
            output.Should().Contain(l => l.Contains("Running yt-dlp data fetch"), "Jo3ba's own lines stay");
        }
    }
}
