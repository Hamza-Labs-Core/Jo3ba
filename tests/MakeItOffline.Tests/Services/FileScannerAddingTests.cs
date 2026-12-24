using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FileMatchMethod = MakeItOffline.Avalonia.Models.FileMatchMethod;
using FileMatchRule = MakeItOffline.Avalonia.Models.FileMatchRule;

namespace MakeItOffline.Tests.Services;

/// <summary>A scan adds the media files that match no video (Tartube's Refresh database).</summary>
public sealed class FileScannerAddingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "FileScannerAdding", Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly MakeItOfflineDbContext _context;

    public FileScannerAddingTests()
    {
        Directory.CreateDirectory(_root);
        _connection.Open();
        _context = NewContext();
        _context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        Directory.Delete(_root, true);
    }

    private MakeItOfflineDbContext NewContext() =>
        new(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options);

    private string Write(string name, string text = "media")
    {
        var path = Path.GetFullPath(Path.Combine(_root, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<FileScanResult> ScanAsync(FileScanScope? scope = null, FileMatchRule? rule = null, string[]? folders = null,
        MakeItOffline.Avalonia.Models.FileNameRules? names = null)
    {
        await using var context = NewContext();
        var result = await new FileScannerService(context, rule: rule)
            .ScanAndMatchFilesAsync(folders ?? [_root], scope ?? FileScanScope.All, adding: new NewVideoFiles([_root], names));
        result.Success.Should().BeTrue(result.ErrorMessage);
        return result;
    }

    private async Task<List<Video>> VideosAsync()
    {
        await using var context = NewContext();
        return await context.Videos.Include(v => v.PlaylistVideos).AsNoTracking().OrderBy(v => v.FilePath).ToListAsync();
    }

    private async Task<Channel> ChannelAsync(string name, string? folder = null, bool favorite = false)
    {
        var channel = new Channel { Name = name, Url = "https://www.youtube.com/@" + name, DownloadFolder = folder, IsFavorite = favorite };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();
        return channel;
    }

    private async Task<Playlist> PlaylistAsync(string name, string? folder = null, int? channelId = null)
    {
        var playlist = new Playlist { Name = name, Url = "https://www.youtube.com/playlist?list=PL" + name, DownloadFolder = folder, ChannelId = channelId };
        _context.Playlists.Add(playlist);
        await _context.SaveChangesAsync();
        return playlist;
    }

    private async Task<Video> VideoAsync(string title, string url, string? file = null, int? channelId = null, Action<Video>? change = null)
    {
        var video = new Video { Title = title, Url = url, FilePath = file, ChannelId = channelId, Status = file == null ? DownloadStatus.Queued : DownloadStatus.Complete };
        change?.Invoke(video);
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();
        return video;
    }

    [Fact]
    public async Task WithoutAdding_AScanOnlyMatches()
    {
        Write("Talk.mp4");

        (await new FileScannerService(_context).ScanAndMatchFilesAsync(_root)).AddedVideos.Should().Be(0);

        (await VideosAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AFileWithInfoJson_IsAddedWithItsDetails()
    {
        var file = Write("Chan/Talk.mp4", "12345");
        var info = Write("Chan/.data/Talk.info.json", """
            {"id": "aaaaaaaaaa1", "title": "Talk: the whole title", "webpage_url": "https://www.youtube.com/watch?v=aaaaaaaaaa1&has_verified=1&bpctr=9999999999",
             "uploader": "The Uploader", "channel": "Other", "upload_date": "20210304", "duration": 61.5, "description": "About it",
             "chapters": [{"start_time": 0, "end_time": 30, "title": "Start"}, {"start_time": 30, "end_time": 61, "title": "End"}],
             "comments": [{"id": "c", "text": "hi"}]}
            """);
        var thumbnail = Write("Chan/Talk.jpg");

        (await ScanAsync()).AddedVideos.Should().Be(1);

        var video = (await VideosAsync()).Single();
        video.Title.Should().Be("Talk: the whole title");
        video.Url.Should().Be("https://www.youtube.com/watch?v=aaaaaaaaaa1");
        video.Uploader.Should().Be("The Uploader");
        video.UploadDate.Should().Be(new DateTime(2021, 3, 4));
        video.Duration.Should().Be(TimeSpan.FromSeconds(61.5));
        video.Description.Should().Be("About it");
        VideoTimestamps.Deserialize(video.Timestamps).Select(t => t.Title).Should().Equal("Start", "End");
        video.FilePath.Should().Be(file);
        video.InfoJsonPath.Should().Be(info);
        video.ThumbnailFilePath.Should().Be(thumbnail);
        video.FileSizeBytes.Should().Be(5);
        video.Status.Should().Be(DownloadStatus.Complete);
        video.DownloadedAt.Should().NotBeNull();
        video.IsNew.Should().BeTrue();
    }

    [Fact]
    public async Task AFileWithoutInfoJson_IsAddedFromItsName()
    {
        File.SetLastWriteTime(Write("A talk [dQw4w9WgXcQ].mp4"), new DateTime(2019, 5, 6, 12, 0, 0));
        Write("A film [Documentary].mp4");
        Write("Broken.mp4");
        Write("Broken.info.json", "{ not json");
        Write("Song.mp3");
        Write("Song.description", "Words of the song");

        (await ScanAsync()).AddedVideos.Should().Be(4);

        var videos = (await VideosAsync()).ToDictionary(v => v.Title);
        videos["A talk"].Url.Should().Be("https://www.youtube.com/watch?v=dQw4w9WgXcQ");
        (videos["A talk"].UploadDate, videos["A talk"].UploadDateFromFile).Should().Be((new DateTime(2019, 5, 6), true), "Tartube takes the file's date too");
        videos["A film [Documentary]"].Url.Should().BeEmpty("a word in brackets is not an ID");
        videos["Broken"].Url.Should().BeEmpty();
        videos["Song"].Description.Should().Be("Words of the song");
    }

    [Theory]
    [InlineData("Talk [dQw4w9WgXcQ]", "dQw4w9WgXcQ")]
    [InlineData("Talk [Documentary]", null)]
    [InlineData("Talk [Remembering]", null)]
    [InlineData("Talk [dQw4w9WgXcQ] part 2", null)]
    [InlineData("Talk [123456]", null)]
    public void AnIdInTheName_CountsOnlyWhenItIsClear(string name, string? id) =>
        FileScannerService.ClearYouTubeId(name).Should().Be(id);

    [Fact]
    public async Task ASecondScan_AddsNothing()
    {
        Write("One.mp4");
        Write("Sub/One.mp4");
        Write("Two [dQw4w9WgXcQ].webm");
        Write("Three.m4a");

        (await ScanAsync()).AddedVideos.Should().Be(4, "two files of the same name in two folders are two videos");
        var again = await ScanAsync();

        again.AddedVideos.Should().Be(0);
        again.MatchedVideos.Should().Be(0);
        (await VideosAsync()).Should().HaveCount(4);
    }

    [Fact]
    public async Task TwoFilesOfOneVideo_AreAddedOnce()
    {
        Write("a/Talk [dQw4w9WgXcQ].mp4");
        Write("b/Other name [dQw4w9WgXcQ].mp4");
        Write("Format.mp4");
        Write("Format.webm");
        Write("Format.mp3");

        (await ScanAsync()).AddedVideos.Should().Be(2);
    }

    [Fact]
    public async Task FilesThatAreNoVideoOfTheirOwn_AreNotAdded()
    {
        Write("Talk.mp4");
        foreach (var name in new[]
                 {
                     "Talk.es.m4a", "Talk.jpg", "Talk.en.vtt", "Talk (live recording).mp4", "Talk_converted.mkv", "Talk - clips/01 Start.mp4",
                     "Video clips/02 End.mp4", "Temporary Videos/Later.mp4", ".Talk.jo3ba-cut/part1.mp4", "Talk.jo3ba-original.mp4",
                     "Loading.mp4.part", "Loading.mp4", "Pieces.f137.mp4", "Pieces.f140.m4a.part", "Pieces.mp4", "Merged.temp.mp4", "Merged.mp4",
                     "Half.webm.ytdl", "Half.webm", "Chan/unfinished/Moving.mp4"
                 })
            Write(name);
        var names = new MakeItOffline.Avalonia.Models.FileNameRules { TypeFolders = new() { ["temp"] = "unfinished" } };

        (await ScanAsync(names: names)).AddedVideos.Should().Be(1);

        (await VideosAsync()).Single().Title.Should().Be("Talk");
    }

    [Theory]
    [InlineData("Talk.mp4.part", "Talk")]
    [InlineData("Talk.f137.mp4.part", "Talk")]
    [InlineData("Talk.f137-1.mp4", "Talk")]
    [InlineData("Talk.temp.mp4", "Talk")]
    [InlineData("Talk.webm.ytdl", "Talk")]
    [InlineData("Talk v1.5.mp4.part-Frag12", "Talk v1.5")]
    public void AnUnfinishedFile_NamesItsVideo(string file, string stem) =>
        FileScannerService.UnfinishedStem(Path.Combine(_root, file)).Should().Be(Path.Combine(_root, stem));

    [Fact]
    public async Task FilesTheLibraryKnows_AreNotAddedAgain()
    {
        await VideoAsync("Linked", "https://site.example/1", Write("Linked name.mp4"));
        Write("Linked name.mp3");
        await VideoAsync("Archived", "https://site.example/2", change: v => { v.IsArchived = true; v.ArchivePath = Write("Old name.mp4"); });
        await VideoAsync("With parts", "https://site.example/3", Write("With parts.mp4"), change: v => v.SeparateFiles = Write("commentary track.m4a"));
        // Its file is there, and this is a copy with another name
        await VideoAsync("First copy", "https://www.youtube.com/watch?v=dQw4w9WgXcQ", Write("First copy.mp4"));
        Write("Second copy [dQw4w9WgXcQ].mp4");
        await VideoAsync("Elsewhere", "https://site.example/4", Write("Elsewhere.mp4"));
        Write("Same address.mp4");
        Write("Same address.info.json", """{"id": "4", "title": "Same address", "webpage_url": "https://site.example/4"}""");
        // Running downloads are in the queue, not yet in the library
        _context.DownloadQueue.Add(new DownloadQueueItem { Url = "https://site.example/5", Title = "Just finished", Status = DownloadStatus.Downloading });
        await _context.SaveChangesAsync();
        Write("Just finished.mp4");
        var before = (await VideosAsync()).Count;

        (await ScanAsync()).AddedVideos.Should().Be(0);

        (await VideosAsync()).Should().HaveCount(before);
    }

    [Fact]
    public async Task AClipsAddress_DoesNotMakeItsVideoKnown()
    {
        await VideoAsync("Clip", "https://www.youtube.com/watch?v=dQw4w9WgXcQ#clip=1-2", Write("clip.mp4"), change: v => v.ClipOfVideoId = 99);
        Write("The whole talk [dQw4w9WgXcQ].mp4");

        (await ScanAsync()).AddedVideos.Should().Be(1);
    }

    [Fact]
    public async Task AFileThatFitsSeveralVideos_IsNotAdded()
    {
        await VideoAsync("Episode 11 first", "https://site.example/1");
        await VideoAsync("Episode 12 second", "https://site.example/2");
        Write("Episode 13 other.mp4");
        Write("Lecture 1 one.mp4");
        Write("Lecture 1 two.mp4");

        var result = await ScanAsync(rule: new FileMatchRule(FileMatchMethod.FirstCharacters, 9));

        result.MatchedVideos.Should().Be(0);
        result.AddedVideos.Should().Be(2, "no video waits for either lecture");
        (await VideosAsync()).Where(v => v.FilePath != null).Select(v => v.Title).Should().BeEquivalentTo("Lecture 1 one", "Lecture 1 two");
    }

    [Fact]
    public async Task AChannelsVideoWithoutItsFile_IsNotDoubledByAFileWithItsIdInBrackets()
    {
        var channel = await ChannelAsync("Chan");
        await VideoAsync("Talk", "https://site.example/abcdef", channelId: channel.Id);
        Write("Chan/Talk [abcdef].mp4");

        (await ScanAsync()).AddedVideos.Should().Be(0);
    }

    [Fact]
    public async Task ALibraryWideScan_GivesEachFileToTheSourceWhoseFolderHoldsIt()
    {
        var elsewhere = Path.Combine(_root, "Other drive", "Mine");
        var own = await ChannelAsync("Own", elsewhere, favorite: true);
        var named = await ChannelAsync("Named: here");
        var playlist = await PlaylistAsync("List", channelId: named.Id);
        await _context.PlaylistVideos.AddAsync(new PlaylistVideo
        {
            Playlist = playlist,
            Video = await VideoAsync("Before", "https://site.example/before"),
            Position = 0
        });
        await _context.SaveChangesAsync();
        Write("Other drive/Mine/2020/In own folder.mp4");
        Write("Named_ here/In named folder.mp4");
        Write("Named_ here/List/In playlist folder.mp4");
        Write("Single.mp4");
        await PlaylistAsync("Deep", Path.Combine(_root, "Named_ here", "List"));

        var result = await ScanAsync();

        result.AddedVideos.Should().Be(4);
        var videos = (await VideosAsync()).ToDictionary(v => v.Title);
        videos["In own folder"].ChannelId.Should().Be(own.Id);
        videos["In own folder"].IsFavorite.Should().BeTrue("a check marks a favourite channel's new videos too");
        videos["In named folder"].ChannelId.Should().Be(named.Id);
        videos["In playlist folder"].PlaylistVideos.Should().ContainSingle();
        videos["Single"].ChannelId.Should().BeNull();
        videos["Single"].PlaylistVideos.Should().BeEmpty();
    }

    [Fact]
    public async Task APlaylistsFiles_GoToItsEnd_AndToItsChannel()
    {
        var channel = await ChannelAsync("Chan");
        var playlist = await PlaylistAsync("List", Path.Combine(_root, "List"), channel.Id);
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = await VideoAsync("Before", "https://site.example/before"), Position = 0 });
        await _context.SaveChangesAsync();
        Write("List/A.mp4");
        Write("List/B.mp4");
        Write("Chan/Not of the list.mp4");

        (await ScanAsync(new FileScanScope(PlaylistId: playlist.Id))).AddedVideos.Should().Be(2);

        var added = (await VideosAsync()).Where(v => v.FilePath != null).ToList();
        added.Should().OnlyContain(v => v.ChannelId == channel.Id);
        added.SelectMany(v => v.PlaylistVideos).Select(p => p.Position).Should().Equal(1, 2);
    }

    [Fact]
    public async Task AChannelsScan_AddsOnlyTheFilesInItsOwnFolder()
    {
        var mine = await ChannelAsync("Mine");
        await ChannelAsync("Theirs");
        Write("Mine/A.mp4");
        Write("Theirs/B.mp4");
        Write("C.mp4");

        (await ScanAsync(new FileScanScope(ChannelId: mine.Id))).AddedVideos.Should().Be(1);

        (await VideosAsync()).Single().Title.Should().Be("A");
    }

    [Fact]
    public async Task AFolderSharedByChannels_IsOnlyMatched_UnlessItIsOnesOwn()
    {
        var shared = Path.Combine(_root, "Shared");
        var a = await ChannelAsync("A", shared);
        await ChannelAsync("B", shared);
        var waiting = await VideoAsync("Waiting", "https://site.example/1", channelId: a.Id);
        Write("Shared/Waiting.mp4");
        Write("Shared/Unexpected.mp4");
        var main = await ChannelAsync("Main");
        await ChannelAsync("Guest", Path.Combine(_root, "Main"));
        Write("Main/Of main.mp4");

        var result = await ScanAsync();

        result.MatchedVideos.Should().Be(1);
        result.AddedVideos.Should().Be(1);
        var videos = await VideosAsync();
        videos.Single(v => v.Id == waiting.Id).FilePath.Should().NotBeNull();
        videos.Single(v => v.Title == "Of main").ChannelId.Should().Be(main.Id);
        videos.Should().NotContain(v => v.Title == "Unexpected");
    }

    // Tartube's formats (tt_formats.py)
    [Theory]
    [InlineData("mp4")]
    [InlineData("flv")]
    [InlineData("ogg")]
    [InlineData("webm")]
    [InlineData("mkv")]
    [InlineData("avi")]
    [InlineData("3gp")]
    [InlineData("mp3")]
    [InlineData("wav")]
    [InlineData("aac")]
    [InlineData("m4a")]
    [InlineData("vorbis")]
    [InlineData("opus")]
    [InlineData("FLAC")]
    public async Task EveryMediaFormat_IsLinkedAndAdded(string extension)
    {
        var song = await VideoAsync("Song", "https://site.example/1");
        var file = Write("Song." + extension);

        // Linked without adding, too
        (await new FileScannerService(_context).ScanAndMatchFilesAsync(_root)).MatchedVideos.Should().Be(1);
        (await VideosAsync()).Single(v => v.Id == song.Id).FilePath.Should().Be(file);

        Write("Another." + extension);
        (await ScanAsync()).AddedVideos.Should().Be(1);
    }

    [Fact]
    public async Task TheAudioBesideAVideo_IsNeverTakenForItsFile()
    {
        var talk = await VideoAsync("Talk", "https://site.example/1");
        Write("Talk.m4a");
        var file = Write("Talk.webm");
        await VideoAsync("Lost", "https://site.example/2", change: v => v.SeparateFiles = Write("Lost.mp3"));

        (await ScanAsync()).MatchedVideos.Should().Be(1);

        (await VideosAsync()).Single(v => v.FilePath != null).Should().Match<Video>(v => v.Id == talk.Id && v.FilePath == file);
    }

    [Fact]
    public async Task ManyFiles_AreAddedInBatches()
    {
        await ChannelAsync("Chan");
        for (var i = 0; i < 1700; i++)
            Write($"Chan/{i:0000} video.mp4", "");
        var saves = 0;
        await using var context = NewContext();
        context.SavedChanges += (_, _) => saves++;

        var result = await new FileScannerService(context).ScanAndMatchFilesAsync(_root, adding: new NewVideoFiles([_root]));

        result.AddedVideos.Should().Be(1700);
        saves.Should().Be(4);
        context.ChangeTracker.Entries().Should().BeEmpty();
        (await VideosAsync()).Should().HaveCount(1700).And.OnlyContain(v => v.ChannelId != null);
    }

    [Fact]
    public void TheResult_SaysHowManyWereAdded()
    {
        SubscriptionsViewModel.DescribeScan("Chan", new FileScanResult { Success = true, AddedVideos = 12 })
            .Should().Be("Chan: 12 files added as new videos.");
        SubscriptionsViewModel.DescribeScan("Chan", new FileScanResult { Success = true, TotalVideosWithoutPaths = 3, MatchedVideos = 1, AddedVideos = 2 })
            .Should().Be("Chan: 1 found on disk and marked downloaded, 2 not found; 2 files added as new videos.");
    }
}
