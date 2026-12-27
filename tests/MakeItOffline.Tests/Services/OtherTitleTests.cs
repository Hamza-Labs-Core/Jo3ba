using System;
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

namespace MakeItOffline.Tests.Services;

/// <summary>YouTube lists a video with its English title, and a download gives the uploader's own: a check keeps both.</summary>
public sealed class OtherTitleTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();

    public OtherTitleTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    [Theory]
    [InlineData("صفة الصلاة", "The prayer", "The prayer")]
    [InlineData("Talk: part 1?", "Talk： part 1？", null)]
    [InlineData("Talk part 1", "Talk part 1 - with a longer ending", null)]
    [InlineData("Talk", "TALK", null)]
    [InlineData("Talk", null, "Kept")]
    [InlineData("Talk", "!!!", "Kept")]
    public void OtherTitleFrom_ShouldOnlyTakeAnotherTitle(string title, string? listed, string? expected)
    {
        new Video { Title = title, Url = "u", OtherTitle = "Kept" }.OtherTitleFrom(listed).Should().Be(expected);
    }

    [Fact]
    public async Task Check_KeepsTheTitleOfTheListBesideTheLibrarysOwn_AndDropsItWhenTheyAreTheSameAgain()
    {
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        await using (var context = new MakeItOfflineDbContext(options))
            await context.Database.EnsureCreatedAsync();
        var factory = new TestDbContextFactory(options);
        var channels = new ChannelRepository(factory);
        var videos = new VideoRepository(factory);
        var listed = "The prayer";
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Channel",
                Entries = [new VideoData { ID = "sU4JIFbPhDI", Title = listed }]
            }))
        };
        var settings = new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };
        var service = new SubscriptionService(channels, new PlaylistRepository(factory), videos, settings, runner);
        var channel = new Channel { Name = "Channel", Url = "https://www.youtube.com/@channel/videos", IsSubscribed = true };
        await channels.AddAsync(channel);
        var video = await videos.AddAsync(new Video
        {
            Title = "صفة الصلاة",
            Url = SubscriptionEntries.YouTubeWatchUrl + "sU4JIFbPhDI",
            ChannelId = channel.Id
        });

        await service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);
        var found = await videos.GetByIdAsync(video.Id);
        (found!.Title, found.OtherTitle).Should().Be(("صفة الصلاة", "The prayer"));

        listed = "صفة الصلاة";
        await service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);
        (await videos.GetByIdAsync(video.Id))!.OtherTitle.Should().BeNull();
    }
}
