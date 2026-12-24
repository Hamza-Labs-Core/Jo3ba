using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>What a scan does like Tartube's refresh operation: files that are gone, and lengths and dates from files.</summary>
public sealed class FileScannerRefreshTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "FileScannerRefresh", Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly MakeItOfflineDbContext _context;
    private int _ids;

    public FileScannerRefreshTests()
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

    private string At(string name) => Path.GetFullPath(Path.Combine(_root, name));

    private string Write(string name, string text = "media")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
        return At(name);
    }

    private async Task<FileScanResult> ScanAsync(
        FileScanScope? scope = null, string[]? folders = null, Func<string, CancellationToken, Task<TimeSpan?>>? readLength = null,
        CancellationToken cancellationToken = default)
    {
        await using var context = _factory.CreateDbContext();
        return await new FileScannerService(context, readLength: readLength).ScanAndMatchFilesAsync(
            folders ?? [_root], scope ?? FileScanScope.All, null, cancellationToken, new NewVideoFiles([_root]));
    }

    private async Task<Video> StoredAsync(int id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Include(v => v.Tags).Include(v => v.Collections).Include(v => v.PlaylistVideos).AsNoTracking().SingleAsync(v => v.Id == id);
    }

    private async Task<Channel> ChannelAsync(string name, string? folder = null)
    {
        var channel = new Channel { Name = name, Url = "https://www.youtube.com/@" + name, DownloadFolder = folder };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();
        return channel;
    }

    private async Task<Video> VideoAsync(string title, string? file, int? channelId = null, Action<Video>? change = null)
    {
        var video = new Video
        {
            Title = title,
            Url = $"https://site.example/{++_ids}",
            FilePath = file,
            ChannelId = channelId,
            Status = file == null ? DownloadStatus.Queued : DownloadStatus.Complete,
            DownloadedAt = file == null ? null : DateTime.UtcNow.AddDays(-3)
        };
        change?.Invoke(video);
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();
        return video;
    }

    // Files that are gone

    [Theory]
    [InlineData("channel")]
    [InlineData("playlist")]
    [InlineData("all")]
    [InlineData("all, only matching")]
    public async Task AVideoWhoseFileIsGone_IsMarkedAsNotDownloaded_AndKeepsTheRest(string scan)
    {
        var channel = await ChannelAsync("Chan");
        Write("Chan/Other.mp4");
        var video = await VideoAsync("Talk", At("Chan/Talk.mp4"), channel.Id, v =>
        {
            v.IsFavorite = v.IsBookmarked = v.IsWatchLater = v.IsNew = v.IsArchived = true;
            v.Tags.Add(new Tag { Name = "tag" });
            v.Collections.Add(new Collection { Name = "Good" });
        });
        var playlist = new Playlist { Name = "List", Url = "https://www.youtube.com/playlist?list=PL1", ChannelId = channel.Id };
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, Position = 1 });
        _context.WatchHistories.Add(new WatchHistory { VideoId = video.Id, IsWatched = true, PercentComplete = 100 });
        await _context.SaveChangesAsync();

        FileScanResult result;
        if (scan == "all, only matching")
        {
            await using var context = _factory.CreateDbContext();
            result = await new FileScannerService(context).ScanAndMatchFilesAsync(_root);
        }
        else
        {
            result = await ScanAsync(scan switch
            {
                "channel" => new FileScanScope(ChannelId: channel.Id),
                "playlist" => new FileScanScope(PlaylistId: playlist.Id),
                _ => FileScanScope.All
            });
        }

        (result.Success, result.MarkedNotDownloaded, result.VideosUnreached).Should().Be((true, 1, 0));
        var now = await StoredAsync(video.Id);
        now.Should().Match<Video>(v => v.IsFileRemoved && v.Status == DownloadStatus.Complete && v.FilePath == null &&
            v.UnlinkedFilePath == At("Chan/Talk.mp4") && v.MarkedNotDownloadedAt == null, "as after Delete video file only");
        now.Should().Match<Video>(v => v.IsFavorite && v.IsBookmarked && v.IsWatchLater && !v.IsNew && !v.IsArchived, "as Tartube marks it");
        now.Tags.Should().ContainSingle();
        now.Collections.Should().ContainSingle();
        now.PlaylistVideos.Should().ContainSingle();
        (await _context.WatchHistories.AsNoTracking().SingleAsync()).IsWatched.Should().BeTrue();
        SubscriptionsViewModel.DescribeScan("Chan", result).Should().Contain("1 marked as not downloaded, because their file is gone");
        (await ScanAsync()).MarkedNotDownloaded.Should().Be(0, "it is marked already");
    }

    [Fact]
    public async Task AFileThatComesBack_IsLinkedAgain_WhateverItsName()
    {
        await ChannelAsync("Chan");
        Write("Chan/Other.mp4");
        var video = await VideoAsync("A title", At("Chan/named otherwise.mp4"));
        (await ScanAsync()).MarkedNotDownloaded.Should().Be(1);

        var file = Write("Chan/named otherwise.mp4");
        var result = await ScanAsync();

        (result.MatchedVideos, result.AddedVideos).Should().Be((1, 0));
        (await StoredAsync(video.Id)).Should().Match<Video>(v => v.FilePath == file && v.Status == DownloadStatus.Complete && v.UnlinkedFilePath == null && !v.IsFileRemoved);
    }

    [Fact]
    public async Task AFileNowInAnotherFormat_IsTheVideosFile()
    {
        await ChannelAsync("Chan");
        var video = await VideoAsync("A title", At("Chan/named otherwise.mp4"));
        var file = Write("Chan/named otherwise.mkv");

        var result = await ScanAsync();

        (result.MatchedVideos, result.MarkedNotDownloaded, result.AddedVideos).Should().Be((1, 0, 0));
        (await StoredAsync(video.Id)).FilePath.Should().Be(file);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFolderThatIsNotThere_LeavesItsVideosAsTheyAre_AndTheResultSaysSo(bool all)
    {
        var channel = await ChannelAsync("Chan");
        Write("Single/Other.mp4");
        var video = await VideoAsync("Talk", At("Chan/2020/Talk.mp4"), channel.Id);

        var result = await ScanAsync(all ? FileScanScope.All : new FileScanScope(ChannelId: channel.Id));

        (result.MarkedNotDownloaded, result.VideosUnreached).Should().Be((0, 1));
        result.UnreachedFolders.Should().Equal(At("Chan"));
        (await StoredAsync(video.Id)).Should().Match<Video>(v => v.Status == DownloadStatus.Complete && v.FilePath == At("Chan/2020/Talk.mp4"));
        SubscriptionsViewModel.DescribeScan("Chan", result).Should().Contain($"Not reachable, so not scanned (1 videos stay as they are): {At("Chan")}");
    }

    [Fact]
    public async Task ADriveThatIsNotThere_LeavesItsVideosAsTheyAre_WhileTheOthersAreMarked()
    {
        var elsewhere = At("unplugged");
        var channel = await ChannelAsync("Away", elsewhere);
        await ChannelAsync("Chan");
        Write("library/Chan/Other.mp4");
        var away = await VideoAsync("Away talk", Path.Combine(elsewhere, "Away talk.mp4"), channel.Id);
        var gone = await VideoAsync("Gone talk", At("library/Chan/Gone talk.mp4"));

        var result = await ScanAsync(folders: [At("library"), elsewhere]);

        (result.MarkedNotDownloaded, result.VideosUnreached).Should().Be((1, 1));
        result.UnreachedFolders.Should().Equal(elsewhere);
        (await StoredAsync(away.Id)).IsFileRemoved.Should().BeFalse();
        (await StoredAsync(gone.Id)).IsFileRemoved.Should().BeTrue();
        var text = SubscriptionsViewModel.DescribeScan(null, result);
        text.Should().Contain("Not reachable").And.NotContain("Not there:", "the folder is named once");
    }

    [Fact]
    public async Task ADeletedSubFolder_MeansItsFilesAreGone()
    {
        var channel = await ChannelAsync("Chan");
        Write("Chan/2021/Other.mp4");
        await VideoAsync("Talk", At("Chan/2020/Talk.mp4"), channel.Id);

        (await ScanAsync()).MarkedNotDownloaded.Should().Be(1);
    }

    [Fact]
    public async Task VideosOutsideTheScan_AreNotJudged()
    {
        Directory.CreateDirectory(At("elsewhere"));
        Write("scanned/Other.mp4");
        await VideoAsync("Talk", At("elsewhere/Talk.mp4"));

        var result = await ScanAsync(folders: [At("scanned")]);

        (result.MarkedNotDownloaded, result.VideosUnreached).Should().Be((0, 0));
    }

    [Fact]
    public async Task OtherStatesWithoutAFile_StayAsTheyAre()
    {
        Write("Chan/Other.mp4");
        var removed = await VideoAsync("Auto-deleted", null, change: v => (v.Status, v.FileRemovedAt) = (DownloadStatus.Complete, DateTime.UtcNow));
        var running = await VideoAsync("Running", At("Chan/Running.mp4"), change: v => v.Status = DownloadStatus.Downloading);
        var temporary = await VideoAsync("Temporary", At("Chan/Temporary.mp4"), change: v => v.IsTemporary = true);
        var again = await VideoAsync("Downloaded again", At("Chan/Again.mp4"));
        _context.RedownloadCopies.Add(new RedownloadCopy { VideoId = again.Id, FilePath = again.FilePath, Files = "[]" });
        await _context.SaveChangesAsync();

        (await ScanAsync()).MarkedNotDownloaded.Should().Be(0);

        (await StoredAsync(removed.Id)).Should().Match<Video>(v => v.Status == DownloadStatus.Complete && v.FileRemovedAt != null);
        (await StoredAsync(running.Id)).Status.Should().Be(DownloadStatus.Downloading);
        (await StoredAsync(temporary.Id)).IsFileRemoved.Should().BeFalse();
        (await StoredAsync(again.Id)).IsFileRemoved.Should().BeFalse();
    }

    [Fact]
    public async Task ACancelledScan_MarksNothing()
    {
        Write("Chan/Other.mp4");
        var video = await VideoAsync("Talk", At("Chan/Talk.mp4"));

        (await ScanAsync(cancellationToken: new CancellationToken(true))).Success.Should().BeFalse();

        (await StoredAsync(video.Id)).IsFileRemoved.Should().BeFalse();
    }

    [Theory]
    [InlineData("the library folder")]
    [InlineData("a folder of its own")]
    [InlineData("the only folder of the library")]
    public async Task AnEmptyFolder_IsNoProof_AndIsNamed(string which)
    {
        var folder = which switch { "the library folder" => _root, "a folder of its own" => At("own"), _ => At("Chan") };
        var channel = await ChannelAsync("Chan", which == "a folder of its own" ? folder : null);
        Directory.CreateDirectory(folder);
        var video = await VideoAsync("Talk", Path.Combine(which == "the library folder" ? At("Chan") : folder, "Talk.mp4"), channel.Id);
        await using var context = _factory.CreateDbContext();
        var library = which == "a folder of its own" ? At("library") : _root;

        var result = await new FileScannerService(context).ScanAndMatchFilesAsync([library, folder], FileScanScope.All, null, default, new NewVideoFiles([library]));

        (result.MarkedNotDownloaded, result.VideosUnreached).Should().Be((0, 1));
        result.UnreachedFolders.Should().Equal(folder);
        (await StoredAsync(video.Id)).Should().Match<Video>(v => !v.IsFileRemoved && v.FilePath != null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEmptyChannelFolder_InALibraryWithOtherContent_MeansItsFilesAreGone(bool all)
    {
        var channel = await ChannelAsync("Chan");
        Directory.CreateDirectory(At("Chan"));
        Write("Other channel/Other.mp4");
        await VideoAsync("Talk", At("Chan/Talk.mp4"), channel.Id);

        var result = await ScanAsync(all ? FileScanScope.All : new FileScanScope(ChannelId: channel.Id), all ? null : [At("Chan")]);

        (result.MarkedNotDownloaded, result.VideosUnreached).Should().Be((1, 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClipWhoseFileIsGone_IsMissing_AndNoDownload(bool linked)
    {
        Write("Chan/Talk.mp4");
        var file = At("Chan/Talk - clips/Start.mp4");
        var clip = await VideoAsync("Start", file, change: v => (v.Url, v.ClipOfVideoId) = ("https://www.youtube.com/watch?v=clipped0001#clip=0-5", linked ? 99 : null));

        var result = await ScanAsync();

        (result.MarkedNotDownloaded, result.ClipsMarkedMissing, result.HasChanges).Should().Be((0, 1, true));
        SubscriptionsViewModel.DescribeScan(null, result).Should().Contain("1 clips marked as missing, because their file is gone");
        (await StoredAsync(clip.Id)).Should().Match<Video>(v => v.IsMissing && v.MissingReason == MissingVideoDetector.MissingOnDiskReason &&
            v.Status == DownloadStatus.Complete && v.FilePath == file && !v.IsFileRemoved);
        (await ScanAsync()).ClipsMarkedMissing.Should().Be(0);

        Write("Chan/Talk - clips/Start.mp4");
        (await ScanAsync()).ClipsFound.Should().Be(1);
        (await StoredAsync(clip.Id)).Should().Match<Video>(v => !v.IsMissing && v.MissingReason == null && v.FilePath == file);
    }

    [Fact]
    public async Task ARelativePath_IsLookedForInEveryFolder_AndLinked()
    {
        Write("downloads/Other.mp4");
        Write("first/Other one.mp4");
        var file = Write("second/Chan/saved as.mp4");
        var video = await VideoAsync("A title", Path.Combine("Chan", "saved as.mp4"));
        await using var context = _factory.CreateDbContext();

        var result = await new FileScannerService(context).ScanAndMatchFilesAsync(
            [At("first"), At("second")], FileScanScope.All, null, default, new NewVideoFiles([At("downloads")]));

        (result.MarkedNotDownloaded, result.AddedVideos).Should().Be((0, 1), "only the file of no video is added");
        (await StoredAsync(video.Id)).Should().Match<Video>(v => v.FilePath == file && !v.IsFileRemoved);
        (await context.Videos.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task ARelativePath_IsNotJudged_WhileOneOfTheFoldersCannotBeSearched()
    {
        Write("downloads/Chan/Other.mp4");
        var video = await VideoAsync("A title", Path.Combine("Chan", "Talk.mp4"));
        async Task<FileScanResult> Scan()
        {
            await using var context = _factory.CreateDbContext();
            return await new FileScannerService(context).ScanAndMatchFilesAsync(
                [At("downloads")], FileScanScope.All, null, default, new NewVideoFiles([At("downloads"), At("library")]));
        }

        var result = await Scan();
        (result.MarkedNotDownloaded, result.VideosUnreached).Should().Be((0, 1));
        result.UnreachedFolders.Should().Equal(At("library"));

        Write("library/Other two.mp4");
        (await Scan()).MarkedNotDownloaded.Should().Be(1);
        (await StoredAsync(video.Id)).IsFileRemoved.Should().BeTrue();
    }

    [Fact]
    public void FilesOfAFolderThatIsNotThere_AreNotAskedFor()
    {
        var asked = new List<string>();
        var there = new FileScannerService.FilesThere(
            folder => { asked.Add(folder); return folder != At("away"); },
            file => { asked.Add(file); return true; });

        for (var i = 0; i < 50; i++)
            there.Has(At($"away/{i}.mp4")).Should().BeFalse();
        there.Has(At("here/1.mp4")).Should().BeTrue();

        asked.Should().Equal(Path.GetPathRoot(_root)!, At("away"), At("here"), At("here/1.mp4"));
    }

    [Fact]
    public void IsGone_NeedsAFolderThatCanBeReadAndDoesNotListTheFile()
    {
        var file = At("Chan/2020/Talk.mp4");
        var source = At("Chan");
        var folders = new Dictionary<string, FileScannerService.FolderNames>();
        bool Gone(bool mayBeUnplugged = false) => FileScannerService.IsGone(file, source,
            folder => folders.GetValueOrDefault(folder, new FileScannerService.FolderNames(false, null)), _ => mayBeUnplugged);
        void Holds(string folder, params string[] names) => folders[At(folder)] = new(true, names.ToHashSet());

        Holds("", "something");
        Gone().Should().BeFalse("the folder of the source is not there");
        Holds("Chan", "2021");
        Gone().Should().BeTrue();
        Holds("Chan", "2020");
        Gone().Should().BeFalse("the sub-folder is listed but cannot be opened: a link to another drive");
        folders[At("Chan/2020")] = new(true, null);
        Gone().Should().BeFalse("the folder cannot be read");
        Holds("Chan/2020");
        Gone(mayBeUnplugged: true).Should().BeTrue("only the folder of the source can be where a drive was");
        folders.Remove(At("Chan/2020"));
        Holds("Chan");
        Gone(mayBeUnplugged: true).Should().BeFalse("an empty folder where drives are put");
        Gone().Should().BeTrue();
    }

    // Lengths

    [Fact]
    public async Task UnknownLengths_AreReadFromTheFile_AFewAtATime()
    {
        var asked = new ConcurrentBag<string>();
        int now = 0, most = 0;
        async Task<TimeSpan?> Length(string file, CancellationToken token)
        {
            asked.Add(Path.GetFileName(file));
            var running = Interlocked.Increment(ref now);
            lock (asked)
                most = Math.Max(most, running);
            await Task.Delay(20, token);
            Interlocked.Decrement(ref now);
            return file.Contains("Broken", StringComparison.Ordinal) ? throw new IOException("broken") : TimeSpan.FromSeconds(90);
        }

        var known = await VideoAsync("Known", Write("Known.mp4"), change: v => v.Duration = TimeSpan.FromSeconds(5));
        var linked = await VideoAsync("Linked", Write("Linked.mp4"));
        var matched = await VideoAsync("Matched", null);
        Write("Matched.mp4");
        Write("With info.mp4");
        Write("With info.info.json", """{"id":"1","title":"With info","webpage_url":"https://site.example/info","duration":33}""");
        Write("Broken.mp4");
        for (var i = 0; i < 12; i++)
            Write($"New {i}.mp4");

        var result = await ScanAsync(readLength: Length);

        result.Success.Should().BeTrue();
        most.Should().BeInRange(1, 4);
        asked.Should().HaveCount(15).And.NotContain("Known.mp4").And.NotContain("With info.mp4");
        await using var context = _factory.CreateDbContext();
        var lengths = await context.Videos.ToDictionaryAsync(v => v.Title, v => v.DurationSeconds);
        (lengths["Known"], lengths["Linked"], lengths["Matched"], lengths["With info"], lengths["Broken"], lengths["New 3"])
            .Should().Be((5, 90, 90, 33, null, 90));
    }

    [Fact]
    public async Task WithoutFfprobe_TheScanSucceeds()
    {
        Write("New.mp4");

        var result = await ScanAsync(readLength: null);

        (result.Success, result.AddedVideos).Should().Be((true, 1));
    }

    [Fact]
    public async Task StoppingWhileLengthsAreRead_KeepsWhatWasDone()
    {
        for (var i = 0; i < 20; i++)
            Write($"New {i:00}.mp4");
        using var stop = new CancellationTokenSource();
        var read = 0;

        var result = await ScanAsync(cancellationToken: stop.Token, readLength: async (_, token) =>
        {
            var number = Interlocked.Increment(ref read);
            if (number == 6)
                stop.Cancel();
            else if (number > 6)
                await Task.Delay(Timeout.Infinite, token); // As ffprobe, which only ends early when it is stopped
            return TimeSpan.FromSeconds(10);
        });

        (result.Success, result.AddedVideos, result.HasChanges).Should().Be((false, 20, true));
        read.Should().BeLessThan(10);
        await using var context = _factory.CreateDbContext();
        (await context.Videos.CountAsync(v => v.DurationSeconds == 10)).Should().Be(6);
    }

    [Fact]
    public async Task FFprobe_ReadsTheLengthOfARealFile()
    {
        if (FileScannerService.LengthReader(null) is not { } reader)
            return; // No FFmpeg on this computer

        // Three seconds of silence, 8000 one-byte samples a second
        await using (var writer = new BinaryWriter(File.Create(At("Silence.wav"))))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + 24000);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(8000);
            writer.Write(8000);
            writer.Write((short)1);
            writer.Write((short)8);
            writer.Write("data"u8);
            writer.Write(24000);
            writer.Write(Enumerable.Repeat((byte)128, 24000).ToArray());
        }
        Write("Broken.wav", "not media");

        (await ScanAsync(readLength: reader)).Should().Match<FileScanResult>(r => r.Success && r.AddedVideos == 2);

        await using var context = _factory.CreateDbContext();
        (await context.Videos.SingleAsync(v => v.Title == "Silence")).DurationSeconds.Should().Be(3);
        (await context.Videos.SingleAsync(v => v.Title == "Broken")).Duration.Should().BeNull();
    }

    // The date of the file

    [Fact]
    public async Task AnUnknownUploadDate_IsTheFilesDate_UntilABetterOneIsKnown()
    {
        var linked = await VideoAsync("Linked", Write("Linked.mp4"));
        var listed = await VideoAsync("Listed", Write("Listed.mp4"), change: v => v.ListedDate = new DateTime(2022, 1, 1));
        var known = await VideoAsync("Known", Write("Known.mp4"), change: v => v.UploadDate = new DateTime(2020, 1, 1));
        foreach (var name in new[] { "Linked.mp4", "Listed.mp4", "Known.mp4" })
            File.SetLastWriteTime(At(name), new DateTime(2019, 5, 6, 12, 0, 0));

        await ScanAsync();

        (await StoredAsync(linked.Id)).Should().Match<Video>(v => v.UploadDate == new DateTime(2019, 5, 6) && v.UploadDateFromFile && v.KnownUploadDate == null);
        (await StoredAsync(listed.Id)).UploadDate.Should().BeNull("its place in the list says more");
        (await StoredAsync(known.Id)).Should().Match<Video>(v => v.UploadDate == new DateTime(2020, 1, 1) && !v.UploadDateFromFile);

        var videos = new VideoRepository(_factory);
        (await videos.SetUploadDateIfMissingAsync(linked.Id, new DateTime(2018, 2, 3))).Should().BeTrue();
        (await videos.SetUploadDateIfMissingAsync(linked.Id, new DateTime(2017, 2, 3))).Should().BeFalse();
        (await StoredAsync(linked.Id)).Should().Match<Video>(v => v.UploadDate == new DateTime(2018, 2, 3) && !v.UploadDateFromFile);
    }

    [Fact]
    public async Task ARealDateThatIsTheSame_IsARealDate()
    {
        var day = new DateTime(2019, 5, 6);
        void Guess(Video v) => (v.UploadDate, v.UploadDateFromFile) = (day, true);
        var refreshed = await VideoAsync("Refreshed", Write("Refreshed.mp4"), change: Guess);
        var untouched = await VideoAsync("Untouched", Write("Untouched.mp4"), change: Guess);
        var videos = new VideoRepository(_factory);

        await videos.UpdateMetadataAsync(refreshed.Id, new VideoMetadataUpdate { UploadDate = day });
        await videos.UpdateMetadataAsync(untouched.Id, new VideoMetadataUpdate { Uploader = "Someone" });

        (await StoredAsync(refreshed.Id)).KnownUploadDate.Should().Be(day);
        (await StoredAsync(untouched.Id)).Should().Match<Video>(v => v.UploadDate == day && v.UploadDateFromFile);
        var downloaded = new Video { Url = "u", Title = "t" };
        Guess(downloaded);
        downloaded.UploadDate = day;
        downloaded.KnownUploadDate.Should().Be(day);
    }

    [Fact]
    public async Task ACopyLoadedBefore_NeitherBringsTheFilesDateBack_NorTakesARealOneAway()
    {
        var guessed = await VideoAsync("Guessed", Write("Guessed.mp4"), change: v => (v.UploadDate, v.UploadDateFromFile) = (new DateTime(2019, 5, 6), true));
        var none = await VideoAsync("None", Write("None.mp4"));
        var videos = new VideoRepository(_factory);
        var copies = new[] { await StoredAsync(guessed.Id), await StoredAsync(none.Id) };
        foreach (var copy in copies)
        {
            await videos.SetUploadDateIfMissingAsync(copy.Id, new DateTime(2018, 2, 3));
            await videos.UpdateAsync(new Video { Id = copy.Id, Url = copy.Url, Title = "Changed", UploadDate = copy.UploadDate, UploadDateFromFile = copy.UploadDateFromFile });
            (await StoredAsync(copy.Id)).Should().Match<Video>(v => v.Title == "Changed" && v.KnownUploadDate == new DateTime(2018, 2, 3));
        }

        await videos.UpdateAsync(new Video { Id = none.Id, Url = none.Url, Title = "Changed", UploadDate = new DateTime(2017, 1, 1) });
        (await StoredAsync(none.Id)).KnownUploadDate.Should().Be(new DateTime(2017, 1, 1), "a real date is saved as before");
    }

    [Fact]
    public async Task TheFilesDate_MarksNoVideoAsRemovedFromAList()
    {
        var playlist = new Playlist { Name = "List", Url = "https://www.youtube.com/playlist?list=PL1" };
        foreach (var guess in new[] { true, false })
        {
            var video = await VideoAsync(guess ? "Guess" : "Real", Write($"{guess}.mp4"), change: v => (v.UploadDate, v.UploadDateFromFile) = (DateTime.UtcNow.Date, guess));
            _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video });
        }

        await _context.SaveChangesAsync();

        (await new VideoRepository(_factory).CompareWithListAsync(null, playlist.Id, new HashSet<string>(), true, DateTime.UtcNow.AddDays(-14))).Removed.Should().Be(1);

        (await _context.Videos.AsNoTracking().SingleAsync(v => v.IsMissing)).Title.Should().Be("Real");
    }

    [Fact]
    public async Task AChannelsList_ReplacesTheFilesDate()
    {
        var one = await VideoAsync("One", Write("One.mp4"));
        var two = await VideoAsync("Two", Write("Two.mp4"));
        await ScanAsync();
        var videos = new VideoRepository(_factory);

        await videos.SetListedDatesIfMissingAsync([new ListedVideo(one.Id, new DateTime(2021, 1, 1))]);
        await videos.SaveListOrderAsync([[new ListedVideo(two.Id, new DateTime(2022, 1, 1))]]);

        (await StoredAsync(one.Id)).Should().Match<Video>(v => v.UploadDate == null && !v.UploadDateFromFile && v.ListedDate == new DateTime(2021, 1, 1));
        (await StoredAsync(two.Id)).Should().Match<Video>(v => v.UploadDate == null && !v.UploadDateFromFile && v.ListedDate == new DateTime(2022, 1, 1));
    }
}
