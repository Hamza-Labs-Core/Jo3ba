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
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using Check = MakeItOffline.Tests.Services.SubscriptionServiceTests.ChannelCheck;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Downloaded videos gone from the list of their channel or playlist (LI19, Tartube's track_missing_videos_flag and
/// track_missing_time_days): marked only by a check that read the whole list, and unmarked when they are back.
/// </summary>
public sealed class RemovedFromListTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads", TrackRemovedVideos = true };
    private VideoData[] _list = [];
    private string[] _errors = [];

    public RemovedFromListTests()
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

    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, _errors, new VideoData { Title = "List", Entries = _list }))
    }, folderRepository: new FolderRepository(_factory))
    {
        RenameLogFactory = title => new Lines(_shown, title)
    };

    /// <summary>What the renames after the checks showed.</summary>
    private readonly List<string> _shown = [];

    private sealed class Lines(List<string> shown, string title) : IOperationLog
    {
        public void Line(string text) => shown.Add(text);
        public void Progress(int done, int total) { }
        public void Finish(bool success, string summary) => shown.Add($"{title} | {summary}");
    }

    private static VideoData Entry(string id, int daysAgo = 1) =>
        new() { ID = id, Title = $"Video {id}", Timestamp = DateTime.UtcNow.AddDays(-daysAgo) };

    /// <summary>
    /// Checks the channel or playlist, and does what is left for after the check; gives the videos the check found to download.
    /// </summary>
    private async Task<IReadOnlyList<Video>> CheckAsync(Check check, int? channelId, int? playlistId)
    {
        var service = Service();
        var found = await CheckOnlyAsync(service, check, channelId, playlistId);
        await service.RunAfterChecksAsync();
        return found;
    }

    private static async Task<IReadOnlyList<Video>> CheckOnlyAsync(SubscriptionService service, Check check, int? channelId, int? playlistId)
    {
        if (channelId is { } channel)
        {
            return check switch
            {
                Check.Background => (await service.CheckChannelForNewVideosAsync(channel)).ToList(),
                Check.Details => (await service.CheckChannelForNewVideosWithDetailsAsync(channel)).NewVideos,
                _ => (await service.CheckChannelForNewVideosStreamingAsync(channel, _ => { })).NewVideos
            };
        }

        return check switch
        {
            Check.Background => (await service.CheckPlaylistForNewVideosAsync(playlistId!.Value)).ToList(),
            Check.Details => (await service.CheckPlaylistForNewVideosWithDetailsAsync(playlistId!.Value)).NewVideos,
            _ => (await service.CheckPlaylistForNewVideosStreamingAsync(playlistId!.Value, _ => { })).NewVideos
        };
    }

    /// <summary>A channel or playlist whose three listed videos are downloaded; the third is 100 days old.</summary>
    private async Task<(int? Channel, int? Playlist)> SeedAsync(bool playlist = false)
    {
        _list = [Entry("remove00001"), Entry("remove00002", 5), Entry("remove00003", 100)];
        int? channelId = null, playlistId = null;
        if (playlist)
            playlistId = (await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=rem", Name = "List", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;
        else
            channelId = (await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@removed", Name = "Channel", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;
        await CheckAsync(Check.Background, channelId, playlistId);
        await using var context = _factory.CreateDbContext();
        await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, DownloadStatus.Complete).SetProperty(v => v.FilePath, "/tmp/downloads/a.mp4"));
        return (channelId, playlistId);
    }

    private async Task<string[]> MissingAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Where(v => v.IsMissing).OrderBy(v => v.Url).Select(v => v.Url.Substring(v.Url.Length - 1)).ToArrayAsync();
    }

    [Theory]
    [InlineData(Check.Background)]
    [InlineData(Check.Details)]
    [InlineData(Check.Streaming)]
    public Task AVideoMovedToAnotherChannelOrPlaylist_ShouldStayThere_AndNeverCountAsRemoved(Check check) => InFolderAsync(async folder =>
    {
        var (first, _) = await SeedAsync();
        var second = (await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@second", Name = "Second", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;
        var playlist = (await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=own", Name = "Own", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;
        int moved, added;
        await using (var context = _factory.CreateDbContext())
        {
            var ids = await context.Videos.OrderBy(v => v.Url).Select(v => v.Id).ToListAsync();
            (moved, added) = (ids[0], ids[1]);
            foreach (var id in ids)
            {
                var file = Path.Combine(folder, $"{id}.mp4");
                await File.WriteAllTextAsync(file, "video");
                await context.Videos.Where(v => v.Id == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.FilePath, file));
            }
        }

        var mover = new SourceVideoMover(_factory, () => folder, Moq.Mock.Of<ILoggerService>());
        (await mover.MoveToChannelAsync([moved], second)).Moved.Should().Be(1);
        (await mover.AddToPlaylistAsync([added], playlist)).Moved.Should().Be(1);

        // The old channel still lists all three; the new channel and the playlist list none of them
        (await CheckAsync(check, first, null)).Should().BeEmpty("the moved video is known");
        _list = [Entry("another0001")];
        await CheckAsync(check, second, null);
        await CheckAsync(check, null, playlist);

        (await MissingAsync()).Should().BeEmpty();
        await using var after = _factory.CreateDbContext();
        (await after.Videos.CountAsync()).Should().Be(4, "no video is added a second time");
        (await after.Videos.SingleAsync(v => v.Id == moved)).ChannelId.Should().Be(second);
        (await after.PlaylistVideos.AnyAsync(p => p.VideoId == added && p.PlaylistId == playlist)).Should().BeTrue();

        // The old channel's list no longer has it: it is not that channel's any more
        await CheckAsync(check, first, null);
        (await MissingAsync()).Should().Equal(["2", "3"], "the control: the videos that stayed are gone from their list");
    });

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task ACheck_ShouldGiveTheRealTitleToAVideoNamedAfterItsId_AndLeaveOtherTitles(Check check, bool playlist)
    {
        var (channelId, playlistId) = await SeedAsync(playlist);
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).ToListAsync();
            stored[0].Title = "youtube video #remove00001";
            stored[1].Title = "Named by me";
            stored[1].OriginalTitle = "youtube video #remove00002";
            stored[2].Title = "An older title";
            await context.SaveChangesAsync();
        }

        await CheckAsync(check, channelId, playlistId);

        await using var after = _factory.CreateDbContext();
        var videos = await after.Videos.OrderBy(v => v.Url).ToListAsync();
        videos.Select(v => v.Title).Should().Equal("Video remove00001", "Named by me", "An older title");
        videos[1].OriginalTitle.Should().Be("Video remove00002");
        videos.Should().OnlyContain(v => v.Status == DownloadStatus.Complete && v.FilePath == "/tmp/downloads/a.mp4", "only the title changes");
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task ACheck_ShouldNameTheFilesAfterTheRealTitle_AndNeverAskForTheVideoAgain(Check check, bool playlist)
    {
        var folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"titles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var (channelId, playlistId) = await SeedAsync(playlist);
            string At(string name) => Path.Combine(folder, name);
            await File.WriteAllTextAsync(At("youtube video #remove00001.mp4"), "video");
            await File.WriteAllTextAsync(At("youtube video #remove00001.jpg"), "picture");
            await using (var context = _factory.CreateDbContext())
            {
                var stored = await context.Videos.OrderBy(v => v.Url).ToListAsync();
                stored[0].Title = "youtube video #remove00001";
                stored[0].FilePath = At("youtube video #remove00001.mp4");
                stored[0].ThumbnailFilePath = At("youtube video #remove00001.jpg");
                // Its drive is not there now
                stored[1].Title = "youtube video #remove00002";
                stored[1].FilePath = At("gone/youtube video #remove00002.mp4");
                await context.SaveChangesAsync();
            }

            // The second check must find everything as the first left it
            for (var run = 0; run < 2; run++)
            {
                (await CheckAsync(check, channelId, playlistId)).Should().BeEmpty("every video is downloaded");

                Directory.GetFiles(folder).Select(Path.GetFileName).Should().BeEquivalentTo("Video remove00001.mp4", "Video remove00001.jpg");
                await using var after = _factory.CreateDbContext();
                var videos = await after.Videos.OrderBy(v => v.Url).ToListAsync();
                videos.Should().HaveCount(3).And.OnlyContain(v => v.IsDownloaded && !v.IsMissing);
                videos[0].FilePath.Should().Be(At("Video remove00001.mp4"));
                videos[0].ThumbnailFilePath.Should().Be(At("Video remove00001.jpg"));
                videos[1].Title.Should().Be("Video remove00002");
                videos[1].FilePath.Should().Be(At("gone/youtube video #remove00002.mp4"), "a file that is not there now is not renamed");
                (await Service().GetPendingDownloadsAsync(channelId, playlistId)).Should().BeEmpty();
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Runs <paramref name="test"/> with a folder of its own, and removes the folder.</summary>
    private static async Task InFolderAsync(Func<string, Task> test)
    {
        var folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"titles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            await test(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string[] FilesIn(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public Task ACheck_ShouldTakeEveryFileNamedAfterTheIdAlong() => InFolderAsync(async folder =>
    {
        const string old = "youtube video #remove00001";
        string[] endings =
        [
            ".mp4", ".webp", ".jpg", ".info.json", ".description", ".ar.srt", ".ar.vtt", ".es.m4a", ".f251.mp4", ".f137.mp4.part",
            ".nfo", "-poster.jpg"
        ];
        string[] places = [".thumbs/{0}.jpg", ".data/{0}.info.json", ".subs/{0}.en.vtt", "covers/{0}.png"];
        string[] Named(string name) =>
            [.. endings.Select(e => name + e).Concat(places.Select(p => string.Format(p, name))).Append("Another talk.jpg").Order(StringComparer.Ordinal)];
        var (channelId, _) = await SeedAsync();
        foreach (var file in Named(old))
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, file.EndsWith(".info.json") ? $$"""{"title":"{{old}}"}""" : "text");
        }
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
            stored.Title = old;
            stored.FilePath = Path.Combine(folder, old + ".mp4");
            stored.ThumbnailFilePath = Path.Combine(folder, ".thumbs", old + ".jpg");
            stored.ThumbnailUrl = stored.ThumbnailFilePath;
            stored.InfoJsonPath = Path.Combine(folder, ".data", old + ".info.json");
            stored.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "ar", Format = "srt", FilePath = Path.Combine(folder, old + ".ar.srt") });
            await context.SaveChangesAsync();
        }

        (await CheckAsync(Check.Background, channelId, null)).Should().BeEmpty();

        FilesIn(folder).Should().Equal(Named("Video remove00001"));
        await using var after = _factory.CreateDbContext();
        var video = await after.Videos.Include(v => v.SubtitleFiles).OrderBy(v => v.Url).FirstAsync();
        video.FilePath.Should().Be(Path.Combine(folder, "Video remove00001.mp4"));
        video.ThumbnailFilePath.Should().Be(Path.Combine(folder, ".thumbs", "Video remove00001.jpg"));
        video.ThumbnailUrl.Should().Be(video.ThumbnailFilePath);
        video.InfoJsonPath.Should().Be(Path.Combine(folder, ".data", "Video remove00001.info.json"));
        video.SubtitleFiles.Should().ContainSingle().Which.FilePath.Should().Be(Path.Combine(folder, "Video remove00001.ar.srt"));
    });

    [Theory]
    [InlineData("remove00001", true)]
    [InlineData("another0001", false)]
    public Task AFileOfTwoEntries_ShouldBeRenamedForBoth_OnlyWhenTheyAreTheSameVideo(string otherId, bool renamed) => InFolderAsync(async folder =>
    {
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        await File.WriteAllTextAsync(Path.Combine(folder, old + ".mp4"), "video");
        await File.WriteAllTextAsync(Path.Combine(folder, old + ".jpg"), "picture");
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
            stored.Title = old;
            stored.FilePath = Path.Combine(folder, old + ".mp4");
            stored.ThumbnailFilePath = Path.Combine(folder, old + ".jpg");
            context.Videos.Add(new Video
            {
                Url = $"https://www.youtube.com/watch?v={otherId}",
                Title = old,
                ChannelId = channelId,
                Status = DownloadStatus.Complete,
                FilePath = stored.FilePath,
                ThumbnailFilePath = stored.ThumbnailFilePath,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        for (var run = 0; run < 2; run++)
            (await CheckAsync(Check.Background, channelId, null)).Should().BeEmpty();

        var name = renamed ? "Video remove00001" : old;
        FilesIn(folder).Should().Equal(name + ".jpg", name + ".mp4");
        await using var after = _factory.CreateDbContext();
        var both = await after.Videos.Where(v => v.Url.EndsWith("remove00001") || v.Url.EndsWith(otherId)).ToListAsync();
        both.Should().HaveCount(2).And.OnlyContain(v => v.IsDownloaded &&
            v.FilePath == Path.Combine(folder, name + ".mp4") && v.ThumbnailFilePath == Path.Combine(folder, name + ".jpg"));
        both.Count(v => v.Title == "Video remove00001").Should().Be(renamed ? 2 : 1);
    });

    [Fact]
    public Task FilesOfAnotherVideoOrBehindALink_ShouldStay() => InFolderAsync(root => InFolderAsync(async elsewhere =>
    {
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        string[] own = [".mp4", ".jpg", ".Part3.jpg"];
        // The files of the second video, of the third in "Archive", and of one that has a file in "covers" recorded
        string[] theirs =
        [
            old + ".Part2.mp4", old + ".Part2.jpg", old + ".Part2-poster.jpg", old + ".Part2.en.srt", "covers/" + old + ".Part2.png",
            "covers/" + old + ".png", "Archive/" + old + ".mp4", "Archive/" + old + ".jpg", "Archive/" + old + ".Part3.mp4",
            "Archive/Subtitles/" + old + ".Part3.ar.srt"
        ];
        foreach (var file in own.Select(e => old + e).Concat(theirs))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file))!);
            await File.WriteAllTextAsync(Path.Combine(root, file), "text");
        }
        await File.WriteAllTextAsync(Path.Combine(elsewhere, old + ".jpg"), "kept elsewhere");
        // Windows lets only some accounts make a link
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "backup"), elsewhere);
            // This one is followed, but the file in it is recorded for another video, by its real path
            Directory.CreateSymbolicLink(Path.Combine(root, ".thumbs"), elsewhere);
        }
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).ToListAsync();
            stored[0].Title = old;
            stored[0].FilePath = Path.Combine(root, old + ".mp4");
            stored[0].SubtitleFiles.Add(new SubtitleFile { LanguageCode = "en", Format = "srt", FilePath = Path.Combine(root, old + ".Part2.en.srt") });
            stored[0].SubtitleFiles.Add(new SubtitleFile { LanguageCode = "ar", Format = "srt", FilePath = Path.Combine(root, "Archive", "Subtitles", old + ".Part3.ar.srt") });
            stored[1].FilePath = Path.Combine(root, old + ".Part2.mp4");
            stored[1].ThumbnailFilePath = Path.Combine(root, old + ".Part2.jpg");
            stored[1].SeparateFiles = Path.Combine(elsewhere, old + ".jpg");
            stored[2].FilePath = Path.Combine(root, "Archive", old + ".mp4");
            context.Videos.Add(new Video
            {
                Url = "https://www.youtube.com/watch?v=another0004",
                Title = "Another talk",
                Status = DownloadStatus.Complete,
                FilePath = Path.Combine(root, "Another talk.mp4"),
                SeparateFiles = Path.Combine(root, "covers", old + ".png"),
                CreatedAt = DateTime.UtcNow
            });
            context.Videos.Add(new Video
            {
                Url = "https://www.youtube.com/watch?v=another0003",
                Title = "Part 3",
                Status = DownloadStatus.Complete,
                FilePath = Path.Combine(root, "Archive", old + ".Part3.mp4"),
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        (await CheckAsync(Check.Background, channelId, null)).Should().BeEmpty();

        await using (var after = _factory.CreateDbContext())
            (await after.Set<SubtitleFile>().Select(s => s.FilePath).ToListAsync()).Should().HaveCount(2).And.OnlyContain(f => File.Exists(f));
        var folders = new[] { "", "covers", "Archive", "Archive/Subtitles" };
        folders.SelectMany(f => Directory.GetFiles(Path.Combine(root, f))).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Should().BeEquivalentTo(own.Select(e => "Video remove00001" + e).Concat(theirs));
        FilesIn(elsewhere).Should().Equal(old + ".jpg");
    }));

    [Fact]
    public Task APictureRecordedByTwoPaths_ShouldBeRenamedOnce_AndFoundByBothEntries() => InFolderAsync(root => InFolderAsync(async pictures =>
    {
        // Windows lets only some accounts make a link
        if (OperatingSystem.IsWindows())
            return;
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        await File.WriteAllTextAsync(Path.Combine(root, old + ".mp4"), "video");
        await File.WriteAllTextAsync(Path.Combine(pictures, old + ".jpg"), "picture");
        Directory.CreateSymbolicLink(Path.Combine(root, ".thumbs"), pictures);
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
            stored.Title = old;
            stored.FilePath = Path.Combine(root, old + ".mp4");
            stored.ThumbnailFilePath = Path.Combine(pictures, old + ".jpg");
            context.Videos.Add(new Video
            {
                Url = stored.Url,
                Title = old,
                ChannelId = channelId,
                Status = DownloadStatus.Complete,
                FilePath = stored.FilePath,
                ThumbnailFilePath = Path.Combine(root, ".thumbs", old + ".jpg"),
                SeparateFiles = Path.Combine(pictures, old + ".jpg"),
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        (await CheckAsync(Check.Background, channelId, null)).Should().BeEmpty();

        FilesIn(pictures).Should().Equal("Video remove00001.jpg");
        await using var after = _factory.CreateDbContext();
        var both = await after.Videos.Where(v => v.Url.EndsWith("remove00001")).ToListAsync();
        both.Should().HaveCount(2).And.OnlyContain(v => v.FilePath == Path.Combine(root, "Video remove00001.mp4") && File.Exists(v.ThumbnailFilePath));
        both.Where(v => v.SeparateFiles != null).Should().ContainSingle().Which.SeparateFiles.Should().EndWith("Video remove00001.jpg");
    }));

    [Theory]
    [InlineData("remove00001", true)]
    [InlineData("another0001", false)]
    public Task ALibraryFolderReachedThroughALink_ShouldBeKnownAsTheSamePlace(string otherId, bool renamed) => InFolderAsync(async root =>
    {
        // Windows lets only some accounts make a link
        if (OperatingSystem.IsWindows())
            return;
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        var real = Path.Combine(root, "disk", "Talks");
        var linked = Path.Combine(root, "library", "Talks");
        Directory.CreateDirectory(real);
        Directory.CreateSymbolicLink(Path.Combine(root, "library"), Path.Combine(root, "disk"));
        await File.WriteAllTextAsync(Path.Combine(real, old + ".mp4"), "video");
        await File.WriteAllTextAsync(Path.Combine(real, old + ".jpg"), "picture");
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
            stored.Title = old;
            stored.FilePath = Path.Combine(linked, old + ".mp4");
            stored.ThumbnailUrl = Path.Combine(linked, old + ".jpg");
            context.Videos.Add(new Video
            {
                Url = $"https://www.youtube.com/watch?v={otherId}",
                Title = old,
                ChannelId = channelId,
                Status = DownloadStatus.Complete,
                FilePath = Path.Combine(real, old + ".mp4"),
                ThumbnailFilePath = Path.Combine(real, old + ".jpg"),
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        (await CheckAsync(Check.Background, channelId, null)).Should().BeEmpty();

        var name = renamed ? "Video remove00001" : old;
        FilesIn(real).Should().Equal(name + ".jpg", name + ".mp4");
        await using var after = _factory.CreateDbContext();
        var both = await after.Videos.Where(v => v.Url.EndsWith("remove00001") || v.Url.EndsWith(otherId)).ToListAsync();
        both.Should().HaveCount(2).And.OnlyContain(v => v.IsDownloaded && File.Exists(v.FilePath) && File.Exists(v.ThumbnailFilePath ?? v.ThumbnailUrl));
    });

    [Fact]
    public Task ARelativeLinkInALinkedLibrary_ShouldStartFromItsRealFolder() => InFolderAsync(async root =>
    {
        // Windows lets only some accounts make a link
        if (OperatingSystem.IsWindows())
            return;
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        var archive = Path.Combine(root, "disk", "archive");
        Directory.CreateDirectory(archive);
        Directory.CreateDirectory(Path.Combine(root, "disk", "Talks"));
        Directory.CreateDirectory(Path.Combine(root, "home"));
        Directory.CreateSymbolicLink(Path.Combine(root, "home", "library"), Path.Combine(root, "disk", "Talks"));
        Directory.CreateSymbolicLink(Path.Combine(root, "disk", "Talks", "current"), "../archive");
        await File.WriteAllTextAsync(Path.Combine(archive, old + ".mp4"), "video");
        await AddTwoAsync(channelId, old, Path.Combine(root, "home", "library", "current", old + ".mp4"), Path.Combine(archive, old + ".mp4"));

        (await CheckAsync(Check.Background, channelId, null)).Should().BeEmpty();

        FilesIn(archive).Should().Equal(old + ".mp4");
    });

    [Fact]
    public Task APictureInALinkedSubFolder_ShouldStayWithTheVideoItIsNamedAfter() => InFolderAsync(async root =>
    {
        // Windows lets only some accounts make a link
        if (OperatingSystem.IsWindows())
            return;
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        var talks = Path.Combine(root, "disk", "Talks");
        var pictures = Path.Combine(root, "pictures");
        Directory.CreateDirectory(talks);
        Directory.CreateDirectory(pictures);
        Directory.CreateSymbolicLink(Path.Combine(root, "library"), Path.Combine(root, "disk"));
        Directory.CreateSymbolicLink(Path.Combine(talks, ".thumbs"), pictures);
        foreach (var file in new[] { Path.Combine(talks, old + ".mp4"), Path.Combine(talks, old + ".Part2.mp4"),
                     Path.Combine(pictures, old + ".jpg"), Path.Combine(pictures, old + ".Part2.jpg") })
            await File.WriteAllTextAsync(file, "text");
        await AddTwoAsync(channelId, old, Path.Combine(root, "library", "Talks", old + ".mp4"), Path.Combine(talks, old + ".Part2.mp4"));
        // Even when the first video has the other's picture recorded, by its real path
        await using (var context = _factory.CreateDbContext())
        {
            (await context.Videos.SingleAsync(v => v.Title == old)).ThumbnailFilePath = Path.Combine(pictures, old + ".Part2.jpg");
            await context.SaveChangesAsync();
        }

        (await CheckAsync(Check.Background, channelId, null)).Should().BeEmpty();

        Directory.GetFiles(talks).Select(Path.GetFileName).Should().BeEquivalentTo("Video remove00001.mp4", old + ".Part2.mp4");
        FilesIn(pictures).Should().BeEquivalentTo("Video remove00001.jpg", old + ".Part2.jpg");
    });

    [Fact]
    public Task AFileRecordedInOtherCasing_ShouldBeKnownAsTheSameFile() => InFolderAsync(async root =>
    {
        // On Linux these are two folders
        if (OperatingSystem.IsLinux())
            return;
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        Directory.CreateDirectory(Path.Combine(root, "Talks"));
        await File.WriteAllTextAsync(Path.Combine(root, "Talks", old + ".mp4"), "video");
        await AddTwoAsync(channelId, old, Path.Combine(root, "Talks", old + ".mp4"), Path.Combine(root, "talks", old + ".mp4"));

        (await CheckAsync(Check.Background, channelId, null)).Should().BeEmpty();

        FilesIn(Path.Combine(root, "Talks")).Should().Equal(old + ".mp4");
    });

    /// <summary>Gives the first video of the list the file <paramref name="own"/>, and adds another video with <paramref name="other"/>.</summary>
    private async Task AddTwoAsync(int? channelId, string title, string own, string other)
    {
        await using var context = _factory.CreateDbContext();
        var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
        stored.Title = title;
        stored.FilePath = own;
        context.Videos.Add(new Video
        {
            Url = "https://www.youtube.com/watch?v=another0001",
            Title = "Another",
            ChannelId = channelId,
            Status = DownloadStatus.Complete,
            FilePath = other,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }

    [Fact]
    public Task SubtitlesThatDifferOnlyInCase_ShouldBothBeRenamed() => InFolderAsync(async folder =>
    {
        // Elsewhere the two names are one file
        if (!OperatingSystem.IsLinux())
            return;
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        string[] endings = [".EN.srt", ".en.srt", ".mp4"];
        foreach (var ending in endings)
            await File.WriteAllTextAsync(Path.Combine(folder, old + ending), "text");
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
            stored.Title = old;
            stored.FilePath = Path.Combine(folder, old + ".mp4");
            foreach (var ending in endings.Take(2))
                stored.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "en", Format = "srt", FilePath = Path.Combine(folder, old + ending) });
            await context.SaveChangesAsync();
        }

        await CheckAsync(Check.Background, channelId, null);

        FilesIn(folder).Should().Equal(endings.Select(e => "Video remove00001" + e));
        await using var after = _factory.CreateDbContext();
        var video = await after.Videos.Include(v => v.SubtitleFiles).OrderBy(v => v.Url).FirstAsync();
        video.SubtitleFiles.Select(s => s.FilePath).Should().BeEquivalentTo(
            endings.Take(2).Select(e => Path.Combine(folder, "Video remove00001" + e)));
    });

    [Fact]
    public Task AFileInAnotherChannelsFolder_ShouldKeepTheIdInItsName_WhenThePlaylistGivesTheVideoItsChannel() => InFolderAsync(async folder =>
    {
        const string old = "youtube video #remove00001";
        var (_, playlistId) = await SeedAsync(playlist: true);
        var channel = await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@mine", Name = "Mine", CreatedAt = DateTime.UtcNow });
        await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@other", Name = "Other channel", CreatedAt = DateTime.UtcNow });
        var path = Path.Combine(folder, "Other channel", old + ".mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "video");
        await using (var context = _factory.CreateDbContext())
        {
            (await context.Playlists.SingleAsync()).ChannelId = channel.Id;
            var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
            stored.Title = old;
            stored.FilePath = path;
            await context.SaveChangesAsync();
        }

        for (var run = 0; run < 3; run++)
        {
            (await CheckAsync(Check.Background, null, playlistId)).Should().BeEmpty();
            await using var after = _factory.CreateDbContext();
            var video = await after.Videos.OrderBy(v => v.Url).FirstAsync();
            video.IsDownloaded.Should().BeTrue();
            video.FilePath.Should().Be(path);
            video.ChannelId.Should().Be(channel.Id);
            video.Title.Should().Be("Video remove00001");
            File.Exists(path).Should().BeTrue();
        }
    });

    /// <summary>The first video with these files, named after its ID.</summary>
    private async Task<int?> SeedNamedAfterIdAsync(string folder, params (string Ending, string Text)[] files)
    {
        const string old = "youtube video #remove00001";
        var (channelId, _) = await SeedAsync();
        foreach (var (ending, text) in files)
            await File.WriteAllTextAsync(Path.Combine(folder, old + ending), text);
        await using var context = _factory.CreateDbContext();
        var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
        stored.Title = old;
        stored.FilePath = Path.Combine(folder, old + ".mp4");
        stored.ThumbnailFilePath = Path.Combine(folder, old + ".jpg");
        await context.SaveChangesAsync();
        return channelId;
    }

    private async Task<Video> FirstVideoAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.OrderBy(v => v.Url).FirstAsync();
    }

    [Fact]
    public Task TheFiles_ShouldBeRenamedAfterTheCheck_AndShown() => InFolderAsync(async folder =>
    {
        var channelId = await SeedNamedAfterIdAsync(folder, (".mp4", "video"), (".jpg", "picture"));
        var service = Service();

        await CheckOnlyAsync(service, Check.Streaming, channelId, null);

        FilesIn(folder).Should().Equal(["youtube video #remove00001.jpg", "youtube video #remove00001.mp4"], "the check does not wait for the files");
        (await FirstVideoAsync()).Title.Should().Be("Video remove00001");

        await service.RunAfterChecksAsync();

        FilesIn(folder).Should().Equal("Video remove00001.jpg", "Video remove00001.mp4");
        _shown.Should().Contain("  Renamed: youtube video #remove00001.mp4 → Video remove00001.mp4 (2 files)")
            .And.HaveElementAt(_shown.Count - 1, "Rename files: Channel | Renamed: 1. Kept their names: 0.");
        _shown.Clear();
        await CheckAsync(Check.Streaming, channelId, null);
        _shown.Should().BeEmpty("there is nothing left to rename");
    });

    [Fact]
    public Task APieceBesideTheFinishedVideo_ShouldBeDeletedAfterTheCheck_AndShown() => InFolderAsync(async folder =>
    {
        // The video gets its title as its name first, and the piece already has that name
        var channelId = await SeedNamedAfterIdAsync(folder, (".mp4", "video"));
        await File.WriteAllTextAsync(Path.Combine(folder, "Video remove00001.f251.webm"), "sound");
        var tool = new Mock<ISplitMediaTool>();
        tool.Setup(t => t.ResolveFFprobeExecutable(It.IsAny<string?>())).Returns("ffprobe");
        tool.Setup(t => t.ProbeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, string? _, CancellationToken _) =>
                new MediaStreamSummary(path.EndsWith(".mp4"), true, null, null, null, null, TimeSpan.FromMinutes(5)));
        var noise = new Random(1);
        var sound = Enumerable.Range(0, 300 * SoundMatch.Rate).Select(_ => (short)noise.Next(-9000, 9000)).ToArray();
        tool.Setup(t => t.IsFFmpegAvailable(It.IsAny<string?>())).Returns(true);
        tool.Setup(t => t.ReadSoundAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<TimeSpan>(), 1, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, TimeSpan start, TimeSpan length, int _, string? _, CancellationToken _) =>
                sound.Skip((int)Math.Round(start.TotalSeconds * SoundMatch.Rate)).Take((int)Math.Round(length.TotalSeconds * SoundMatch.Rate)).ToArray());
        var service = Service();
        service.Leftovers = new SplitDownloadRepairService(_factory, _settings, mediaTool: tool.Object) { LeftoverAge = TimeSpan.Zero };

        await CheckOnlyAsync(service, Check.Background, channelId, null);
        await service.RunAfterChecksAsync();

        FilesIn(folder).Should().Equal("Video remove00001.mp4");
        _shown.Should().Contain(line => line.StartsWith("  Deleted: Video remove00001.f251.webm ("));
        _shown[^1].Should().StartWith("Delete leftover pieces: Channel | Deleted: 1 (");
    });

    [Fact]
    public Task TheFiles_ShouldWaitForAScanThatRuns() => InFolderAsync(async folder =>
    {
        var channelId = await SeedNamedAfterIdAsync(folder, (".mp4", "video"), (".jpg", "picture"));
        var service = Service();
        await CheckOnlyAsync(service, Check.Background, channelId, null);

        Task renaming;
        Task<IDisposable>? next = null;
        var scan = await LibraryFileMoves.ScanAsync();
        try
        {
            renaming = service.RunAfterChecksAsync();
            await Task.Delay(1500);
            renaming.IsCompleted.Should().BeFalse();
            next = LibraryFileMoves.ScanAsync();
            next.IsCompleted.Should().BeFalse("scans one after another would keep the rename waiting for ever");
            FilesIn(folder).Should().Equal("youtube video #remove00001.jpg", "youtube video #remove00001.mp4");
        }
        finally
        {
            // Other tests rename too
            scan.Dispose();
            if (next != null)
                (await next).Dispose();
        }

        await renaming.WaitAsync(TimeSpan.FromSeconds(60));
        FilesIn(folder).Should().Equal("Video remove00001.jpg", "Video remove00001.mp4");
    });

    [Fact]
    public Task AFileThatAlreadyHasTheRightName_ShouldStay_AndStopNothing() => InFolderAsync(async folder =>
    {
        var channelId = await SeedNamedAfterIdAsync(folder, (".mp4", "video"), (".jpg", "same"), (".webp", "older"), (".ar.srt", "words"));
        await File.WriteAllTextAsync(Path.Combine(folder, "Video remove00001.jpg"), "same");
        await File.WriteAllTextAsync(Path.Combine(folder, "Video remove00001.webp"), "newer");
        await File.WriteAllTextAsync(Path.Combine(folder, "Video remove00001.info.json"), "{}");

        await CheckAsync(Check.Background, channelId, null);

        FilesIn(folder).Should().Equal("Video remove00001.ar.srt", "Video remove00001.info.json", "Video remove00001.jpg",
            "Video remove00001.mp4", "Video remove00001.webp", "youtube video #remove00001.jpg", "youtube video #remove00001.webp");
        (await File.ReadAllTextAsync(Path.Combine(folder, "Video remove00001.webp"))).Should().Be("newer");
        (await File.ReadAllTextAsync(Path.Combine(folder, "youtube video #remove00001.webp"))).Should().Be("older");
        var video = await FirstVideoAsync();
        video.FilePath.Should().Be(Path.Combine(folder, "Video remove00001.mp4"));
        video.ThumbnailFilePath.Should().Be(Path.Combine(folder, "youtube video #remove00001.jpg"), "that is the picture of this video");
        _shown.Should().Contain("    Kept its name, another file already has the new one: youtube video #remove00001.webp");
    });

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".webm")]
    public Task AVideoThatAlreadyHasTheName_ShouldKeepIt_AndBeToldOnce(string extension) => InFolderAsync(async folder =>
    {
        var channelId = await SeedNamedAfterIdAsync(folder, (".mp4", "video"), (".jpg", "picture"));
        await File.WriteAllTextAsync(Path.Combine(folder, "Video remove00001" + extension), "another");
        var before = FilesIn(folder);
        var service = Service();

        await CheckOnlyAsync(service, Check.Background, channelId, null);
        await service.RunAfterChecksAsync();

        FilesIn(folder).Should().Equal(before);
        (await FirstVideoAsync()).FilePath.Should().EndWith("youtube video #remove00001.mp4");
        _shown.Should().Contain(line => line.StartsWith("  Not renamed: youtube video #remove00001.mp4 → Video remove00001.mp4: "));
        _shown.Clear();
        await CheckOnlyAsync(service, Check.Background, channelId, null);
        await service.RunAfterChecksAsync();
        _shown.Should().BeEmpty("it is known already");
    });

    [Fact]
    public Task FolderListings_ShouldSeeWhatAnotherProgramAdds_ButNotReadAgainForAnotherRename() => InFolderAsync(folder =>
    {
        var listings = new FolderListings();
        void Add(string name, int minute)
        {
            File.WriteAllText(Path.Combine(folder, name), "text");
            Directory.SetLastWriteTimeUtc(folder, new DateTime(2026, 1, 1, 0, minute, 0, DateTimeKind.Utc));
        }

        Add("a.mp4", 1);
        var first = listings.Of(folder);
        first.Should().ContainSingle();
        Add("b.mp4", 2);
        listings.IsCurrent(folder).Should().BeFalse();
        var second = listings.Of(folder);
        second.Should().HaveCount(2);

        Add("renamed.mp4", 3);
        listings.Renamed(folder, wasCurrent: true);
        listings.Of(folder).Should().BeSameAs(second);
        listings.Renamed(folder, wasCurrent: false);
        listings.Of(folder).Should().HaveCount(3);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ATitleThatEndsWithDots_ShouldNameTheFileWithoutThem() => InFolderAsync(async folder =>
    {
        var channelId = await SeedNamedAfterIdAsync(folder, (".mp4", "video"), (".jpg", "picture"));
        _list[0].Title = "The story of the...";

        await CheckAsync(Check.Background, channelId, null);

        FilesIn(folder).Should().Equal("The story of the.jpg", "The story of the.mp4");
        (await FirstVideoAsync()).Title.Should().Be("The story of the...");
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheck_ShouldLeaveTheTitleOfAVideoThatIsNotChecked(bool byFolder)
    {
        var (channelId, _) = await SeedAsync();
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
            stored.Title = "youtube video #remove00001";
            if (byFolder)
                stored.Folder = new Folder { Name = "Not checked", DontCheck = true };
            else
                stored.DontCheck = true;
            await context.SaveChangesAsync();
        }

        await CheckAsync(Check.Background, channelId, null);

        await using var after = _factory.CreateDbContext();
        (await after.Videos.OrderBy(v => v.Url).FirstAsync()).Title.Should().Be("youtube video #remove00001");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheckThatStopsAtTheRunsLimit_ShouldMarkNothingAsMissing(bool playlist)
    {
        var (channel, list) = await SeedAsync(playlist);
        _list = [Entry("remove00009"), .. _list];
        var run = new LimitedRun(new BatchLimits(MaxVideos: 1), downloads: false);

        await (channel is { } id
            ? Service().CheckChannelForNewVideosStreamingAsync(id, _ => { }, run.CountFound, CancellationToken.None)
            : Service().CheckPlaylistForNewVideosStreamingAsync(list!.Value, _ => { }, run.CountFound, CancellationToken.None));

        run.Reached.Should().Be("1 videos");
        (await MissingAsync()).Should().BeEmpty("it never reached them in the list");
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task ACheck_ShouldMarkDownloadedVideosThatAreGone_AndUnmarkThemWhenTheyAreBack(Check check, bool playlist)
    {
        var (channelId, playlistId) = await SeedAsync(playlist);
        var all = _list;
        _list = [all[0], new VideoData { ID = "remove00002", Title = "[Private video]" }];

        await CheckAsync(check, channelId, playlistId);
        (await MissingAsync()).Should().Equal("2", "3");
        await using (var context = _factory.CreateDbContext())
        {
            var gone = await context.Videos.FirstAsync(v => v.IsMissing);
            gone.MissingReason.Should().Be(MissingVideoDetector.RemovedFromListReason);
            gone.Status.Should().Be(DownloadStatus.Complete, "the file is still there");
            gone.FilePath.Should().NotBeNull();
        }

        _list = all;
        await CheckAsync(check, channelId, playlistId);
        (await MissingAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyVideosUploadedWithinTheDays_ShouldBeMarked()
    {
        var (channelId, _) = await SeedAsync();
        _settings.TrackRemovedWithinDays = 14;
        _list = [_list[0]];

        await CheckAsync(Check.Background, channelId, null);

        (await MissingAsync()).Should().Equal("2");
    }

    [Theory]
    [InlineData("off")]
    [InlineData("range")]
    [InlineData("error")]
    [InlineData("incomplete")]
    [InlineData("empty")]
    public async Task NothingShouldBeMarked_WhenTheWholeListWasNotRead_OrTheSettingIsOff(string why)
    {
        var (channelId, _) = await SeedAsync();
        _list = why == "empty" ? [] : [_list[0]];
        if (why == "off")
            _settings.TrackRemovedVideos = false;
        if (why == "range")
            await Service().SetChannelPlaylistRangeAsync(channelId!.Value, PlaylistRange.Of(1, 1, null));
        if (why == "error")
            _errors = ["ERROR: [youtube:tab] unable to download"];
        if (why == "incomplete")
            _errors = ["WARNING: [youtube:tab] Incomplete data received. Giving up after 3 retries"];

        await CheckAsync(Check.Background, channelId, null);

        (await MissingAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AVideoThatWasNeverInTheList_ShouldNotBeMarked()
    {
        var (channelId, _) = await SeedAsync();
        await _videos.AddAsync(new Video
        {
            Url = "https://www.youtube.com/watch?v=pasted00009",
            Title = "Pasted",
            ChannelId = channelId,
            Status = DownloadStatus.Complete,
            FilePath = "/tmp/downloads/b.mp4",
            CreatedAt = DateTime.UtcNow
        });

        await CheckAsync(Check.Background, channelId, null);

        (await MissingAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task APlaylist_ShouldNotDecideAboutAVideoItsChannelStillLists()
    {
        var (_, _) = await SeedAsync();
        var channelList = _list;
        var playlist = await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=two", Name = "Two", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        await CheckAsync(Check.Background, null, playlist.Id);
        _list = [channelList[0]];

        await CheckAsync(Check.Background, null, playlist.Id);

        (await MissingAsync()).Should().BeEmpty("taking a video out of a playlist does not remove it from its channel");
    }
}
