using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>What a scan does with files of videos the library may know: their age, their names, their addresses and their entries.</summary>
public sealed class FileScannerKnownVideosTests : IDisposable
{
    private const string TalkUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "FileScannerKnown", Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly MakeItOfflineDbContext _context;

    public FileScannerKnownVideosTests()
    {
        Directory.CreateDirectory(_root);
        _connection.Open();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options);
        _context = _factory.CreateDbContext();
        _context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        Directory.Delete(_root, true);
    }

    private string Write(string name, string text = "media")
    {
        var path = Path.GetFullPath(Path.Combine(_root, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<FileScanResult> ScanAsync(int? channelId = null, string? folder = null, FileNameRules? names = null)
    {
        await using var context = _factory.CreateDbContext();
        var result = await new FileScannerService(context).ScanAndMatchFilesAsync(
            [folder ?? _root], new FileScanScope(ChannelId: channelId), adding: new NewVideoFiles([_root], names));
        result.Success.Should().BeTrue(result.ErrorMessage);
        return result;
    }

    private async Task<List<Video>> VideosAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Include(v => v.PlaylistVideos).Include(v => v.Tags).AsNoTracking().OrderBy(v => v.Id).ToListAsync();
    }

    private async Task<Channel> ChannelAsync(string name, Action<Channel>? change = null)
    {
        var channel = new Channel { Name = name, Url = "https://www.youtube.com/@" + name };
        change?.Invoke(channel);
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();
        return channel;
    }

    private async Task<Video> VideoAsync(string title, string url, string? file = null, int? channelId = null, Action<Video>? change = null)
    {
        var video = new Video
        {
            Title = title,
            Url = url,
            FilePath = file,
            ChannelId = channelId,
            Status = file == null ? DownloadStatus.Queued : DownloadStatus.Complete
        };
        change?.Invoke(video);
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();
        return video;
    }

    // 1. The age for auto-delete

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldFilesTheScanAddsOrMatches_StayAfterAutoDelete(bool countFromUploadDate)
    {
        var channel = await ChannelAsync("Chan", c => c.AutoDelete = true);
        await VideoAsync("Matched", TalkUrl, channelId: channel.Id);
        await VideoAsync("Came back", "https://www.youtube.com/watch?v=aaaaaaaaaa1", channelId: channel.Id, change: v =>
            (v.Status, v.DownloadedAt, v.FileRemovedAt) = (DownloadStatus.Complete, DateTime.UtcNow.AddYears(-2), DateTime.UtcNow.AddYears(-1)));
        var files = new[] { Write("Chan/Matched.mp4"), Write("Chan/Added.mp4"), Write("Chan/Came back.mp4") };
        foreach (var file in files)
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddYears(-3));

        var result = await ScanAsync();
        (result.MatchedVideos, result.AddedVideos).Should().Be((2, 1));
        var settings = new AppSettings { AutoDeleteEnabled = true, AutoDeleteOlderThanDays = 30, AutoDeleteCountFromUploadDate = countFromUploadDate };
        await new AutoDeleteService(_factory, () => settings).DeleteAsync();

        files.Should().OnlyContain(f => File.Exists(f));
        (await VideosAsync()).Should().OnlyContain(v => v.DownloadedAt > DateTime.UtcNow.AddMinutes(-5) && v.KnownUploadDate == null);
    }

    [Theory]
    [InlineData("20210304 - Talk", "2021-03-04")]
    [InlineData("2021-03-04 Talk", "2021-03-04")]
    [InlineData("Talk (20210304)", "2021-03-04")]
    [InlineData("Talk 20210304 [dQw4w9WgXcQ]", "2021-03-04")]
    [InlineData("202103041 - Talk", null)]
    [InlineData("20211399 - Talk", null)]
    [InlineData("19690720 landing", null)]
    [InlineData("Talk", null)]
    public void TheUploadDate_IsOnlyAClearDateInTheName(string name, string? date) =>
        FileScannerService.DateOf(name)?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).Should().Be(date);

    // 2. Names that are more than the title

    [Theory]
    [InlineData("Talk about things", "20210304 - Talk about things")]
    [InlineData("Talk", "Chan - Talk")]
    [InlineData("Talk", "Chan - Talk [dQw4w9WgXcQ]")]
    [InlineData("He said \"hi\" to me", "He said \uFF02hi\uFF02 to me")]
    [InlineData("What * is <this>", "What \uFF0A is \uFF1Cthis\uFF1E")]
    [InlineData("A: B/C \\ D | E?", "A\uFF1A B\u29F8C \u29F9 D \uFF5C E\uFF1F")]
    [InlineData("Caf\u00e9 & \"co\"", "20210304_-_Cafe_co")]
    public async Task AWaitingVideosFile_NamedByAFormatThatFitsOnlyIt_IsLinked(string title, string file)
    {
        var channel = await ChannelAsync("Chan", c => c.FileNames = new FileNameRules { Template = "%(upload_date)s_-_%(title)s.%(ext)s", RestrictToAscii = true }.ToJson());
        var video = await VideoAsync(title, TalkUrl, channelId: channel.Id, change: v => v.UploadDate = new DateTime(2021, 3, 4));
        var path = Write($"Chan/{file}.mp4");

        var result = await ScanAsync();

        (result.MatchedVideos, result.AddedVideos).Should().Be((1, 0));
        (await VideosAsync()).Should().ContainSingle().Which.Should().Match<Video>(v => v.Id == video.Id && v.FilePath == path);
    }

    [Theory]
    [InlineData("Talk", "20210304 - Talk")]
    [InlineData("Talk", "003 - Talk")]
    [InlineData("Talk", "Old channel name - Talk")]
    [InlineData("Talk", "Talk (1920x1080)")]
    [InlineData("C++ talk", "C talk")]
    [InlineData("A long talk about many things", "Part of A long talk about many things and more")]
    public async Task AFileThatMayBeAWaitingVideos_IsNotAdded_ButNamed(string title, string file)
    {
        var channel = await ChannelAsync("Chan");
        await VideoAsync(title, TalkUrl, channelId: channel.Id);
        var path = Write($"Chan/{file}.mp4");

        var result = await ScanAsync();

        (result.MatchedVideos, result.AddedVideos).Should().Be((0, 0));
        result.UncertainFiles.Should().Equal(path);
        SubscriptionsViewModel.DescribeScan("Chan", result).Should().Contain($"1 files not added, each may be a video the library already has: {file}.mp4");
    }

    [Theory]
    [InlineData("Talk 1", "Talk 10")]
    [InlineData("Talk", "Small talks")]
    [InlineData("Talk", "A talk at night")]
    [InlineData("Talk", "20210304 - Talk [aaaaaaaaaa4]")]
    public async Task AFileOfAnotherVideo_IsAdded(string title, string file)
    {
        var channel = await ChannelAsync("Chan");
        await VideoAsync(title, TalkUrl, channelId: channel.Id);
        Write($"Chan/{file}.mp4");

        (await ScanAsync()).Should().Match<FileScanResult>(r => r.AddedVideos == 1 && r.UncertainFiles.Count == 0);
    }

    [Fact]
    public async Task ANameThatFitsTwoWaitingVideos_LinksNeither()
    {
        var channel = await ChannelAsync("Chan");
        await VideoAsync("Talk", TalkUrl, channelId: channel.Id);
        await VideoAsync("Talk", "https://www.youtube.com/watch?v=aaaaaaaaaa1", channelId: channel.Id);
        Write("Chan/Chan - Talk.mp4");

        var result = await ScanAsync();

        (result.MatchedVideos, result.AddedVideos, result.UncertainFiles.Count).Should().Be((0, 0, 1));
    }

    [Theory]
    [InlineData("Someone_ A very long titl", "Someone", 1, 0)]
    [InlineData("Someone_ A very long titl", null, 0, 1)]
    public async Task AFormatThatCutsNames_IsKnownToo(string file, string? uploader, int matched, int uncertain)
    {
        await VideoAsync("A very long title that goes on and on", TalkUrl, change: v => v.Uploader = uploader);
        Write(file + ".mp4");

        var result = await ScanAsync(names: new FileNameRules { Template = "%(uploader)s_ %(title)s.%(ext)s", MaxLength = 25 });

        (result.MatchedVideos, result.UncertainFiles.Count, result.AddedVideos).Should().Be((matched, uncertain, 0));
    }

    [Fact]
    public async Task AFormatWithoutATitle_FindsItsVideo()
    {
        var video = await VideoAsync("Another", TalkUrl, change: v => v.Uploader = "Else");
        Write("dQw4w9WgXcQ by Else.mp4");

        (await ScanAsync(names: new FileNameRules { Template = "%(id)s by %(uploader)s.%(ext)s" })).MatchedVideos.Should().Be(1);
        (await VideosAsync()).Single().Id.Should().Be(video.Id);
    }

    // 3. The entry of a file whose video is found later

    [Fact]
    public async Task AVideoFoundLater_TakesOverTheEntryWithItsFile()
    {
        var channel = await ChannelAsync("Chan");
        var file = Write("Chan/Talk.mp4");
        await ScanAsync();
        var entry = (await VideosAsync()).Single();
        entry.Url.Should().BeEmpty();
        var playlist = new Playlist { Name = "Mine", Url = "https://www.youtube.com/playlist?list=PLmine" };
        var collection = new Collection { Name = "Good" };
        await _context.Videos.Where(v => v.Id == entry.Id).ExecuteUpdateAsync(set => set
            .SetProperty(v => v.IsFavorite, true).SetProperty(v => v.IsBookmarked, true).SetProperty(v => v.IsWatchLater, true)
            .SetProperty(v => v.IsNew, false).SetProperty(v => v.Title, "My name").SetProperty(v => v.OriginalTitle, "Talk")
            .SetProperty(v => v.Timestamps, "[]").SetProperty(v => v.DownloadedAt, new DateTime(2024, 1, 2)));
        var tracked = await _context.Videos.SingleAsync();
        tracked.Tags.Add(new Tag { Name = "tag" });
        tracked.Collections.Add(collection);
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = tracked, Position = 3 });
        _context.WatchHistories.Add(new WatchHistory { VideoId = entry.Id, IsWatched = true, PercentComplete = 100 });
        _context.VideoCommentTexts.Add(new VideoCommentText { VideoId = entry.Id, Text = "hello", CommentCount = 1 });
        await _context.SaveChangesAsync();
        await VideoAsync("A clip", TalkUrl + "#clip=1-2", Write("clip.mp4"), change: v => v.ClipOfVideoId = entry.Id);

        var video = await VideoAsync("Talk", TalkUrl, channelId: channel.Id, change: v => v.Description = "From the site");
        _context.WatchHistories.Add(new WatchHistory { VideoId = video.Id, PercentComplete = 5 });
        await _context.SaveChangesAsync();

        var result = await ScanAsync(channel.Id);

        (result.MatchedVideos, result.AddedVideos, result.EntriesTakenOver, result.NotFound).Should().Be((1, 0, 1, 0));
        var videos = await VideosAsync();
        videos.Should().NotContain(v => v.Id == entry.Id);
        var now = videos.Single(v => v.Id == video.Id);
        now.Should().Match<Video>(v => v.Url == TalkUrl && v.FilePath == file && v.Status == DownloadStatus.Complete &&
            v.IsFavorite && v.IsBookmarked && v.IsWatchLater && !v.IsNew && v.Title == "My name" && v.OriginalTitle == "Talk" &&
            v.Timestamps == "[]" && v.Description == "From the site" && v.DownloadedAt == new DateTime(2024, 1, 2));
        now.Tags.Should().ContainSingle(t => t.Name == "tag");
        now.PlaylistVideos.Should().ContainSingle(p => p.PlaylistId == playlist.Id && p.Position == 3);
        videos.Single(v => v.IsClip).ClipOfVideoId.Should().Be(video.Id);
        await using var context = _factory.CreateDbContext();
        (await context.WatchHistories.SingleAsync()).Should().Match<WatchHistory>(h => h.VideoId == video.Id && h.IsWatched);
        (await context.VideoCommentTexts.SingleAsync()).VideoId.Should().Be(video.Id);
        (await context.Videos.CountAsync(v => v.Collections.Any(c => c.Id == collection.Id) && v.Id == video.Id)).Should().Be(1);
        (await ScanAsync()).Should().Match<FileScanResult>(r => r.AddedVideos == 0 && r.MatchedVideos == 0 && r.EntriesTakenOver == 0);
    }

    [Fact]
    public async Task AVideoThatDownloadedOntoTheEntrysFile_TakesItOver()
    {
        var file = Write("Talk.mp4");
        await ScanAsync();
        await _context.Videos.ExecuteUpdateAsync(set => set.SetProperty(v => v.IsFavorite, true));
        var video = await VideoAsync("Another title now", TalkUrl, file);

        (await ScanAsync()).EntriesTakenOver.Should().Be(1);

        (await VideosAsync()).Should().ContainSingle().Which.Should().Match<Video>(v => v.Id == video.Id && v.IsFavorite && v.FilePath == file);
    }

    [Fact]
    public async Task AnEntryThatFitsTwoVideos_OrIsAnotherChannels_StaysAsItIs()
    {
        var other = await ChannelAsync("Other");
        await ChannelAsync("Chan");
        Write("Chan/Talk.mp4");
        Write("Twice.mp4");
        await ScanAsync();
        await VideoAsync("Talk", TalkUrl, channelId: other.Id);
        await VideoAsync("Twice", "https://www.youtube.com/watch?v=aaaaaaaaaa1");
        await VideoAsync("Twice", "https://www.youtube.com/watch?v=aaaaaaaaaa2");

        (await ScanAsync()).EntriesTakenOver.Should().Be(0);

        (await VideosAsync()).Count(v => v.Url.Length == 0).Should().Be(2);
    }

    // 4. Chapters

    [Fact]
    public async Task TheFilesOfAVideoSplitByChapters_AreNoVideos()
    {
        await ChannelAsync("Chan", c => c.FileNames = new FileNameRules
        {
            ExactTypeNames = true,
            TypeTemplates = new() { ["chapter"] = "%(section_number)03d %(section_title)s.%(ext)s" },
            TypeFolders = new() { ["chapter"] = "Parts" }
        }.ToJson());
        var elsewhere = Path.Combine(_root, "Elsewhere");
        var names = new FileNameRules
        {
            ExactTypeNames = true,
            TypeTemplates = new() { ["chapter"] = "%(section_title)s.%(ext)s" },
            TypeFolders = new() { ["chapter"] = elsewhere }
        };
        Write("Talk.mp4");
        Write("Talk - chapters/001 Intro.mp4");
        Write("Deleted - chapters/001 Intro.mp4");
        Write("Chan/Parts/001 Intro.mp4");
        Write("Elsewhere/End.mp4");

        (await ScanAsync(names: names)).AddedVideos.Should().Be(1);
        (await VideosAsync()).Single().Title.Should().Be("Talk");
    }

    // 5. Lists

    [Fact]
    public async Task AVideoWithoutAnAddress_IsNeverNoLongerListed()
    {
        var playlist = new Playlist { Name = "List", Url = "https://www.youtube.com/playlist?list=PLx" };
        _context.Playlists.Add(playlist);
        await _context.SaveChangesAsync();
        Write("List/Home video.mp4");
        await ScanAsync();
        (await VideosAsync()).Single().PlaylistVideos.Should().ContainSingle();

        var (removed, _) = await new VideoRepository(_factory).CompareWithListAsync(null, playlist.Id, new HashSet<string> { "dQw4w9WgXcQ" }, true, null);

        removed.Should().Be(0);
        (await VideosAsync()).Single().IsMissing.Should().BeFalse();
    }

    [Fact]
    public async Task AVideoWithoutAnAddress_WaitsForNoDownload()
    {
        var channel = await ChannelAsync("Chan");
        Write("Chan/Home video.mp4");
        await ScanAsync();
        // Its file is gone again
        await _context.Videos.ExecuteUpdateAsync(set => set.SetProperty(v => v.FilePath, (string?)null).SetProperty(v => v.Status, DownloadStatus.Queued));

        (await new VideoRepository(_factory).GetPendingDownloadsAsync(channel.Id, null)).Should().BeEmpty();
    }

    // 6 and 7. Addresses and IDs

    [Fact]
    public async Task TheSameAddressWrittenAnotherWay_LinksTheWaitingVideo()
    {
        await VideoAsync("Listed title", "https://site.example/v/abc");
        await VideoAsync("With its file", "http://www.site.example/v/two/", Write("Two.mp4"));
        Write("Short name.mp4");
        Write("Short name.info.json", """{"id":"abc","title":"Full title","webpage_url":"https://www.site.example/v/abc/"}""");
        Write("Copy.mp4");
        Write("Copy.info.json", """{"id":"two","title":"Two again","webpage_url":"https://site.example/v/two"}""");

        var result = await ScanAsync();

        (result.MatchedVideos, result.AddedVideos).Should().Be((1, 0));
        (await VideosAsync()).Should().HaveCount(2).And.OnlyContain(v => v.FilePath != null);
    }

    [Fact]
    public async Task WhatYtDlpAddsToAnAddress_IsNotStored()
    {
        Write("One.mp4");
        Write("One.info.json", """{"id":"1","title":"One","webpage_url":"https://site.example/1#__youtubedl_smuggle=%7B%22a%22%3A1%7D"}""");

        await ScanAsync();

        (await VideosAsync()).Single().Url.Should().Be("https://site.example/1");
    }

    [Fact]
    public async Task TheSameIdOnSeveralSites_IsSeveralVideos()
    {
        foreach (var name in new[] { "One", "Two", "Three" })
        {
            Write(name + ".mp4");
            Write(name + ".info.json", $$"""{"id":"playlist","title":"{{name}}","webpage_url":"https://{{name}}.example/playlist.m3u8"}""");
        }

        foreach (var site in new[] { "SiteA", "SiteB" })
        {
            Write(site + ".mp4");
            Write(site + ".info.json", $$"""{"id":"77","title":"{{site}}","extractor_key":"{{site}}"}""");
        }

        // The number is also that of a video on Vimeo which waits for its file
        await VideoAsync("On Vimeo", "https://vimeo.com/123456789");
        Write("Elsewhere.mp4");
        Write("Elsewhere.info.json", """{"id":"123456789","title":"Elsewhere","webpage_url":"https://other.example/watch/123456789"}""");

        var result = await ScanAsync();

        (result.MatchedVideos, result.AddedVideos).Should().Be((0, 6));
    }

    // 8. A download about to finish

    [Theory]
    [InlineData("Talk.mp4.part")]
    [InlineData("unfinished/Talk.f137.mp4.part")]
    public async Task TheFileOfADownloadThatIsFinishing_IsKnownByItsUnfinishedName(string unfinished)
    {
        await VideoAsync("Unknown Title", TalkUrl, change: v => (v.Status, v.PartialFilePath) = (DownloadStatus.Downloading, Path.Combine(_root, unfinished)));
        Write("Talk.mp4");

        (await ScanAsync()).Should().Match<FileScanResult>(r => r.AddedVideos == 0 && r.UncertainFiles.Count == 0);
    }

    // 10 and 11. Stored paths

    [Fact]
    public async Task APathFromTheDownloadFolderOn_IsKnownInAChannelsScan()
    {
        var channel = await ChannelAsync("Chan");
        Write("Chan/file name.mp4");
        await VideoAsync("Quite another title", "https://site.example/1", "Chan/file name.mp4", channel.Id);

        (await ScanAsync(channel.Id, Path.Combine(_root, "Chan"))).Should().Match<FileScanResult>(r => r.AddedVideos == 0 && r.TotalVideosWithoutPaths == 0);
    }

    [Fact]
    public async Task SeparateFiles_AreKnownWithEitherSlash()
    {
        await VideoAsync("Second", "https://site.example/2", Write("Chan/second.mp4"),
            change: v => v.SeparateFiles = Write("Chan/extra track.m4a").Replace('\\', '/'));

        (await ScanAsync()).AddedVideos.Should().Be(0);
    }

    // 12. A channel that saves into the download folder itself

    [Fact]
    public async Task AChannelInTheDownloadFolder_GetsOnlyTheFilesDirectlyInIt()
    {
        var main = await ChannelAsync("Main", c => c.DownloadFolder = _root);
        Write("Of main.mp4");
        Write("Unrelated/Single.mp4");

        (await ScanAsync(main.Id)).AddedVideos.Should().Be(1);
        (await ScanAsync()).AddedVideos.Should().Be(1);

        var videos = (await VideosAsync()).ToDictionary(v => v.Title, v => v.ChannelId);
        videos.Should().BeEquivalentTo(new Dictionary<string, int?> { ["Of main"] = main.Id, ["Single"] = null });
    }

    [Fact]
    public async Task TheFileOfAMarkedVideo_ShouldNotGoToAnotherVideo()
    {
        var file = Write("Talk.mp4");
        _context.Videos.AddRange(
            new Video { Title = "Talk", Url = "https://example.com/other", Status = DownloadStatus.Queued },
            new Video { Title = "Marked", Url = TalkUrl, Status = DownloadStatus.Queued, UnlinkedFilePath = file });
        await _context.SaveChangesAsync();

        await ScanAsync();

        await using var check = _factory.CreateDbContext();
        (await check.Videos.SingleAsync(v => v.Title == "Talk")).FilePath.Should().BeNull();
        (await check.Videos.CountAsync()).Should().Be(2, "and it is no new video either");
    }
}
