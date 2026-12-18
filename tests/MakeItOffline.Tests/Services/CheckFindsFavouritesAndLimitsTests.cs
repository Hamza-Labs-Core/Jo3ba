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

/// <summary>
/// What a check records on the videos it finds: favourite from a favourite playlist or library folder (SU9), and the
/// age limit and expected size that rules judge (SC5).
/// </summary>
public sealed class CheckFindsFavouritesAndLimitsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };

    public CheckFindsFavouritesAndLimitsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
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

    private static FakeYtDlpRunner Returning(params VideoData[] entries) => new()
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { Title = "List", Entries = entries }))
    };

    private SubscriptionService Service(params VideoData[] entries) => new(_channels, _playlists, _videos, _settings, Returning(entries));

    [Fact]
    public async Task APlaylistCheck_ShouldMarkNewVideosFavourite_WhenThePlaylistIsAFavourite()
    {
        var playlist = await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=fav",
            Name = "Favourite",
            IsSubscribed = true,
            IsFavorite = true,
            CreatedAt = DateTime.UtcNow
        });

        var result = await Service(new VideoData { ID = "fav00000001", Title = "One" })
            .CheckPlaylistForNewVideosStreamingAsync(playlist.Id, _ => { });

        result.NewVideos.Should().ContainSingle().Which.IsFavorite.Should().BeTrue();
    }

    [Fact]
    public async Task AChannelCheck_ShouldMarkNewVideosFavourite_WhenItsLibraryFolderIsInAFavouriteFolder()
    {
        int folderId;
        await using (var context = _factory.CreateDbContext())
        {
            var favourite = new Folder { Name = "Favourite", IsFavorite = true };
            var inside = new Folder { Name = "Inside", ParentFolder = favourite };
            context.Folders.AddRange(favourite, inside);
            await context.SaveChangesAsync();
            folderId = inside.Id;
        }

        var channel = await _channels.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@infolder",
            Name = "In folder",
            IsSubscribed = true,
            LibraryFolderId = folderId,
            CreatedAt = DateTime.UtcNow
        });

        var result = await Service(new VideoData { ID = "fld00000001", Title = "One" })
            .CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.NewVideos.Should().ContainSingle().Which.IsFavorite.Should().BeTrue();
    }

    [Fact]
    public async Task ACheck_ShouldNotMarkNewVideosFavourite_WhenNothingIsAFavourite()
    {
        var channel = await _channels.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@plain",
            Name = "Plain",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var result = await Service(new VideoData { ID = "pln00000001", Title = "One" })
            .CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.NewVideos.Should().ContainSingle().Which.IsFavorite.Should().BeFalse();
    }

    [Fact]
    public async Task ACheck_ShouldRecordTheAgeLimitAndTheExpectedSizeOfThePickedFormats()
    {
        var channel = await _channels.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@sizes",
            Name = "Sizes",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        var entry = new VideoData
        {
            ID = "siz00000001",
            Title = "Big",
            AgeLimit = 18,
            FormatID = "137+140",
            Formats =
            [
                new FormatData { FormatId = "137", FileSize = 300_000_000 },
                new FormatData { FormatId = "140", ApproximateFileSize = 20_000_000 },
                new FormatData { FormatId = "22", FileSize = 900_000_000 }
            ]
        };

        var result = await Service(entry).CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        var video = result.NewVideos.Should().ContainSingle().Subject;
        video.AgeLimit.Should().Be(18);
        video.ExpectedFileSizeBytes.Should().Be(320_000_000, "the picked video and audio formats together");
    }

    [Fact]
    public void ExpectedFileSize_ShouldFallBackToTheLargestFormat_AndBeNullWithoutSizes()
    {
        ExpectedFileSize.Of(new VideoData { Formats = [new FormatData { FormatId = "a", FileSize = 5 }, new FormatData { FormatId = "b", ApproximateFileSize = 9 }] })
            .Should().Be(9);
        ExpectedFileSize.Of(new VideoData { FormatID = "x", Formats = [new FormatData { FormatId = "y" }] }).Should().BeNull();
        ExpectedFileSize.Of(null).Should().BeNull();
    }
}
