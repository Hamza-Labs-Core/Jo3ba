using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

using FileMatchMethod = MakeItOffline.Avalonia.Models.FileMatchMethod;
using FileMatchRule = MakeItOffline.Avalonia.Models.FileMatchRule;

namespace MakeItOffline.Tests.Services;

public class FileScannerServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _downloadsDir;
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;

    public FileScannerServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "FileScanner", Guid.NewGuid().ToString("N"));
        _downloadsDir = Path.Combine(_tempDir, "downloads");
        Directory.CreateDirectory(_downloadsDir);

        _connection = TestDatabase.InMemory();
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();

        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, true);
            }
            catch
            {
                // Ignore best-effort temp cleanup errors
            }
        }
    }

    [Fact]
    public async Task ScanAndMatchFilesAsync_WhenDirectoryDoesNotExist_ShouldReturnFailure()
    {
        var service = new FileScannerService(_context);
        var missingDir = Path.Combine(_tempDir, "does-not-exist");

        var result = await service.ScanAndMatchFilesAsync(missingDir);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Directory not found");
    }

    [Theory]
    [InlineData(FileMatchMethod.Automatic, 10, true, false, false)]
    [InlineData(FileMatchMethod.Exact, 10, false, false, false)]
    [InlineData(FileMatchMethod.FirstCharacters, 12, false, true, false)]
    [InlineData(FileMatchMethod.IgnoreLastCharacters, 5, false, false, true)]
    public async Task ScanAndMatchFilesAsync_ShouldCompareNamesByTheRule(
        FileMatchMethod method, int characters, bool held, bool sameStart, bool sameButTheEnd)
    {
        _context.Videos.AddRange(new[] { "Same title", "Garden walk", "Steam engines explained", "Bridge building 2019", "Episode part 01", "Episode part 02" }
            .Select((title, i) => new Video { Url = $"https://www.youtube.com/watch?v=rule000000{i}", Title = title, Status = DownloadStatus.Queued, CreatedAt = DateTime.UtcNow }));
        await _context.SaveChangesAsync();
        foreach (var name in new[] { "Same title", "My Garden walk in spring", "Steam enginer notes", "Bridge building (HD)", "Episode part 03" })
            await File.WriteAllTextAsync(Path.Combine(_downloadsDir, name + ".mp4"), name);

        var result = await new FileScannerService(_context, rule: new FileMatchRule(method, characters)).ScanAndMatchFilesAsync(_downloadsDir);

        result.Success.Should().BeTrue();
        var found = await _context.Videos.Where(v => v.FilePath != null).ToDictionaryAsync(v => v.Title, v => Path.GetFileNameWithoutExtension(v.FilePath));
        found["Same title"].Should().Be("Same title", "the whole name always matches");
        found.ContainsKey("Garden walk").Should().Be(held);
        found.ContainsKey("Steam engines explained").Should().Be(sameStart);
        found.ContainsKey("Bridge building 2019").Should().Be(sameStart || sameButTheEnd);
        found.Keys.Should().NotContain(k => k.StartsWith("Episode"), "two videos fit the one file");
    }

    [Theory]
    [InlineData(FileMatchMethod.FirstCharacters, 5, "Holiday", "Holid")]
    [InlineData(FileMatchMethod.FirstCharacters, 50, "Holiday", "Holiday")]
    [InlineData(FileMatchMethod.IgnoreLastCharacters, 3, "Holiday", "Holi")]
    [InlineData(FileMatchMethod.IgnoreLastCharacters, 7, "Holiday", null)]
    [InlineData(FileMatchMethod.Exact, 3, "Holiday", "Holiday")]
    public void FileMatchRule_KeyOf(FileMatchMethod method, int characters, string name, string? key) =>
        new FileMatchRule(method, characters).KeyOf(name).Should().Be(key);

    [Fact]
    public async Task ScanAndMatchFilesAsync_ShouldMatchExactNormalizedAndFuzzyFilesWithThumbnails()
    {
        // Arrange videos in DB
        var exactVideo = new Video
        {
            Url = "https://example.com/v1",
            Title = "Exact Match Video",
            Status = DownloadStatus.Queued
        };
        var normalizedVideo = new Video
        {
            Url = "https://example.com/v2",
            Title = "What's New: C# 13?  Part 1 — Deep Dive!",
            Status = DownloadStatus.Queued
        };
        var fuzzyVideo = new Video
        {
            Url = "https://example.com/v3",
            Title = "Rust Ownership Tutorial",
            Status = DownloadStatus.Queued
        };
        var reverseFuzzyVideo = new Video
        {
            Url = "https://example.com/v4",
            Title = "Full Conference Keynote 2026 Extended Cut",
            Status = DownloadStatus.Queued
        };
        var unmatchedVideo = new Video
        {
            Url = "https://example.com/v5",
            Title = "Completely Missing Video Title That Exceeds Fifty Characters In Length",
            Status = DownloadStatus.Queued
        };
        var untitledVideo = new Video
        {
            Url = "https://example.com/v6",
            Title = "   ",
            Status = DownloadStatus.Queued
        };

        _context.Videos.AddRange(exactVideo, normalizedVideo, fuzzyVideo, reverseFuzzyVideo, unmatchedVideo, untitledVideo);
        await _context.SaveChangesAsync();

        // Arrange files on disk (including nested subfolder)
        var subDir = Path.Combine(_downloadsDir, "ChannelA");
        Directory.CreateDirectory(subDir);

        var exactFile = Path.Combine(_downloadsDir, "Exact Match Video.mp4");
        var exactThumbJpg = Path.Combine(_downloadsDir, "Exact Match Video.jpg");
        var exactThumbPng = Path.Combine(_downloadsDir, "Exact Match Video.png");
        var normalizedFile = Path.Combine(subDir, "Whats New C# 13 Part 1 - Deep Dive.mkv");
        var fuzzyFile = Path.Combine(_downloadsDir, "[2026] Rust Ownership Tutorial (1080p).webm");
        var reverseFuzzyFile = Path.Combine(_downloadsDir, "Conference Keynote 2026.mp4");

        await File.WriteAllBytesAsync(exactFile, new byte[1024]);
        await File.WriteAllBytesAsync(exactThumbJpg, new byte[128]);
        await File.WriteAllBytesAsync(exactThumbPng, new byte[128]);
        await File.WriteAllBytesAsync(normalizedFile, new byte[512]);
        await File.WriteAllBytesAsync(fuzzyFile, new byte[256]);
        await File.WriteAllBytesAsync(reverseFuzzyFile, new byte[256]);

        var progressEvents = new List<FileScanProgress>();
        var progress = new SyncProgress<FileScanProgress>(p => progressEvents.Add(p));

        var service = new FileScannerService(_context);

        // Act
        var result = await service.ScanAndMatchFilesAsync(_downloadsDir, progress);

        // Assert result metrics
        result.Success.Should().BeTrue();
        result.TotalVideosWithoutPaths.Should().Be(6);
        result.TotalFilesFound.Should().Be(4);
        result.TotalThumbnailsFound.Should().Be(2);
        result.MatchedVideos.Should().Be(4);
        result.ThumbnailsMatched.Should().Be(1);
        result.Duration.Should().BeGreaterThanOrEqualTo(TimeSpan.Zero);

        // Assert persisted entities
        exactVideo.FilePath.Should().Be(exactFile);
        exactVideo.ThumbnailFilePath.Should().Be(exactThumbJpg, "jpg should be preferred over png");
        exactVideo.Status.Should().Be(DownloadStatus.Complete);

        normalizedVideo.FilePath.Should().Be(normalizedFile);
        normalizedVideo.Status.Should().Be(DownloadStatus.Complete);

        fuzzyVideo.FilePath.Should().Be(fuzzyFile);
        reverseFuzzyVideo.FilePath.Should().Be(reverseFuzzyFile);

        unmatchedVideo.FilePath.Should().BeNull();
        untitledVideo.FilePath.Should().BeNull();

        // Assert all stages reported
        progressEvents.Select(p => p.Stage).Should().Contain(new[]
        {
            ScanStage.LoadingDatabase,
            ScanStage.ScanningDirectory,
            ScanStage.MatchingFiles,
            ScanStage.SavingChanges,
            ScanStage.Complete
        });
        progressEvents.Last().ProgressPercent.Should().Be(100);
    }

    [Fact]
    public async Task ScanAndMatchFilesAsync_Phase2_ShouldMatchMissingThumbnailsForExistingVideos()
    {
        var existingFile = Path.Combine(_downloadsDir, "Already Linked Video.mp4");
        var thumbFile = Path.Combine(_downloadsDir, "Already Linked Video.webp");
        await File.WriteAllBytesAsync(existingFile, new byte[512]);
        await File.WriteAllBytesAsync(thumbFile, new byte[128]);

        var videoWithFileNoThumb = new Video
        {
            Url = "https://example.com/existing",
            Title = "Already Linked Video With A Very Long Descriptive Title Exceeding Forty Characters",
            FilePath = existingFile,
            ThumbnailFilePath = null,
            Status = DownloadStatus.Complete
        };
        _context.Videos.Add(videoWithFileNoThumb);
        await _context.SaveChangesAsync();

        var service = new FileScannerService(_context);

        var result = await service.ScanAndMatchFilesAsync(_downloadsDir);

        result.Success.Should().BeTrue();
        result.TotalVideosWithoutPaths.Should().Be(0);
        result.VideosWithMissingThumbnails.Should().Be(1);
        result.MatchedVideos.Should().Be(0);
        result.ThumbnailsMatched.Should().Be(1);
        videoWithFileNoThumb.ThumbnailFilePath.Should().Be(thumbFile);
    }

    [Fact]
    public async Task ScanAndMatchFilesAsync_WhenCancelled_ShouldReturnCancelledResult()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var service = new FileScannerService(_context);

        var result = await service.ScanAndMatchFilesAsync(_downloadsDir, cancellationToken: cts.Token);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ScanAndMatchFilesAsync_WhenNoMatchesFound_ShouldSucceedWithoutSaving()
    {
        _context.Videos.Add(new Video
        {
            Url = "https://example.com/orphan",
            Title = "No File Here",
            Status = DownloadStatus.Queued
        });
        await _context.SaveChangesAsync();

        var service = new FileScannerService(_context);

        var result = await service.ScanAndMatchFilesAsync(_downloadsDir);

        result.Success.Should().BeTrue();
        result.MatchedVideos.Should().Be(0);
        result.ThumbnailsMatched.Should().Be(0);
    }

    private Video AddVideo(string id, string title, int? channelId = null, string? filePath = null)
    {
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = title,
            Status = filePath == null ? DownloadStatus.Queued : DownloadStatus.Complete,
            FilePath = filePath,
            ChannelId = channelId
        };
        _context.Videos.Add(video);
        return video;
    }

    private async Task<string> WriteAsync(string relativePath, string content = "x")
    {
        var path = Path.Combine(_downloadsDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
        return path;
    }

    [Fact]
    public async Task Scan_ShouldMatchByTheIdInTheInfoJson_EvenWhenTheFileNameIsAnotherTitle()
    {
        var video = AddVideo("AAAAAAAAAA1", "The title on YouTube today");
        await _context.SaveChangesAsync();
        var file = await WriteAsync(Path.Combine("Chan", "Old name of the video.webm"), new string('v', 300));
        var info = await WriteAsync(Path.Combine("Chan", "Old name of the video.info.json"), "{\"id\": \"AAAAAAAAAA1\", \"title\": \"Old name\"}");
        var thumb = await WriteAsync(Path.Combine("Chan", "Old name of the video.webp"));

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.MatchedVideos.Should().Be(1);
        result.MatchedById.Should().Be(1);
        video.FilePath.Should().Be(file);
        video.Status.Should().Be(DownloadStatus.Complete);
        video.InfoJsonPath.Should().Be(info);
        video.ThumbnailFilePath.Should().Be(thumb);
        video.FileSizeBytes.Should().Be(300);
    }

    [Fact]
    public async Task Scan_ShouldLinkTheVideoAndNeverOneOfItsDubbedAudioTracks()
    {
        var video = AddVideo("CCCCCCCCCC3", "A talk about patience");
        await _context.SaveChangesAsync();
        await WriteAsync("A talk about patience (2019).es.m4a", new string('a', 50));
        await WriteAsync("A talk about patience (2019).de.webm", new string('a', 50));
        var file = await WriteAsync("A talk about patience (2019).mp4", new string('v', 300));

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.MatchedVideos.Should().Be(1);
        video.FilePath.Should().Be(file);
    }

    [Fact]
    public async Task Scan_ShouldMatchByTheIdInSquareBracketsAtTheEndOfTheName()
    {
        var video = AddVideo("dQw4w9WgXcQ", "Something else entirely");
        await _context.SaveChangesAsync();
        var file = await WriteAsync("A song [dQw4w9WgXcQ].mp4");

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.MatchedById.Should().Be(1);
        video.FilePath.Should().Be(file);
    }

    [Fact]
    public async Task Scan_ShouldNeverTakeAnUnfinishedDownloadForAFinishedVideo()
    {
        var video = AddVideo("BBBBBBBBBB2", "A lecture about the heart");
        await _context.SaveChangesAsync();
        await WriteAsync("A lecture about the heart.f313.webm");
        await WriteAsync("A lecture about the heart.f251.webm");
        await WriteAsync("A lecture about the heart.f313.webm.part");
        await WriteAsync("A lecture about the heart.temp.mp4");

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.MatchedVideos.Should().Be(0);
        result.TotalFilesFound.Should().Be(0);
        result.UnfinishedFilesSkipped.Should().Be(4);
        video.FilePath.Should().BeNull();
        video.Status.Should().Be(DownloadStatus.Queued);
    }

    [Theory]
    [InlineData("title.f313.webm", true)]
    [InlineData("title.f137-1.mp4", true)]
    [InlineData("title.webm.part", true)]
    [InlineData("title.mp4.ytdl", true)]
    [InlineData("title.part-Frag12", true)]
    [InlineData("title.temp.mkv", true)]
    [InlineData("title.webm", false)]
    [InlineData("Lecture f1 racing.mp4", false)]
    public void IsUnfinished_ShouldKnowWhatYtDlpLeavesBehind(string name, bool unfinished) =>
        FileScannerService.IsUnfinished(Path.Combine(_downloadsDir, name)).Should().Be(unfinished);

    [Fact]
    public async Task Scan_ShouldNotTakeAShortFileNameThatIsOnlyPartOfALongerTitle()
    {
        var video = AddVideo("CCCCCCCCCC3", "Episode 1 of the very long series about medicine");
        await _context.SaveChangesAsync();
        await WriteAsync("Episode 1.mp4");

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.MatchedVideos.Should().Be(0);
        video.FilePath.Should().BeNull();
    }

    [Fact]
    public async Task Scan_ShouldNotGiveAFileOfAnotherVideoByTitle()
    {
        // Same title, but the file's .info.json says it is a different video
        var video = AddVideo("DDDDDDDDDD4", "Weekly questions and answers");
        await _context.SaveChangesAsync();
        await WriteAsync("Weekly questions and answers.mp4");
        await WriteAsync("Weekly questions and answers.info.json", "{\"id\": \"ZZZZZZZZZZ9\"}");

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.MatchedVideos.Should().Be(0);
        video.FilePath.Should().BeNull();
    }

    [Fact]
    public async Task Scan_ShouldNotGiveOneFileToTwoVideos()
    {
        var linkedFile = await WriteAsync("Live stream replay.mp4");
        AddVideo("EEEEEEEEEE5", "Live stream replay", filePath: linkedFile);
        var first = AddVideo("FFFFFFFFFF6", "Morning talk");
        var second = AddVideo("GGGGGGGGGG7", "Morning talk");
        var other = AddVideo("HHHHHHHHHH8", "Live stream replay");
        await _context.SaveChangesAsync();
        var file = await WriteAsync("Morning talk.mp4");

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.MatchedVideos.Should().Be(1);
        new[] { first.FilePath, second.FilePath }.Should().ContainSingle(p => p == file);
        other.FilePath.Should().BeNull("its only match is the file of another video");
    }

    [Fact]
    public async Task Scan_ShouldRejectTitleMatchesInAnotherChannelFolderButHonorVideoIds()
    {
        var mine = new Channel { Name = "My lectures", Url = "mine" };
        var other = new Channel { Name = "Other lectures", Url = "other", DownloadFolder = Path.Combine(_downloadsDir, "custom") };
        _context.Channels.AddRange(mine, other);
        await _context.SaveChangesAsync();
        var partial = AddVideo("AAAAAAAAAA1", "Lesson 41 - The shared phrase about history", mine.Id);
        var sameChannel = AddVideo("DDDDDDDDDD4", "Part 2 - A long title within the same channel", mine.Id);
        var exact = AddVideo("BBBBBBBBBB2", "Another lecture", mine.Id);
        var verified = AddVideo("CCCCCCCCCC3", "Different title", mine.Id);
        await _context.SaveChangesAsync();
        await WriteAsync(Path.Combine(other.Name, "The shared phrase about history.webm"));
        await WriteAsync(Path.Combine(mine.Name, "A long title within the same channel.webm"));
        await WriteAsync(Path.Combine("custom", "Another lecture.mp4"));
        var file = await WriteAsync(Path.Combine(other.Name, "Verified [CCCCCCCCCC3].mp4"));

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.Success.Should().BeTrue();
        result.MatchedByTitle.Should().Be(0);
        partial.FilePath.Should().BeNull();
        sameChannel.FilePath.Should().BeNull();
        exact.FilePath.Should().BeNull();
        verified.FilePath.Should().Be(file);
    }

    [Fact]
    public async Task Scan_ReplacesAnOldCrossChannelMatchOnlyWhenItFindsACorrectCopy()
    {
        var mine = new Channel { Name = "Mine", Url = "mine" };
        var other = new Channel { Name = "Theirs", Url = "theirs" };
        _context.Channels.AddRange(mine, other);
        await _context.SaveChangesAsync();
        var old = await WriteAsync(Path.Combine(other.Name, "A shared phrase about history.webm"));
        var video = AddVideo("AAAAAAAAAA1", "Lecture 41 - A shared phrase about history", mine.Id, old);
        video.ThumbnailFilePath = await WriteAsync(Path.ChangeExtension(old, ".jpg"));
        await _context.SaveChangesAsync();
        var scanner = new FileScannerService(_context);

        (await scanner.ScanAndMatchFilesAsync(_downloadsDir)).MatchedVideos.Should().Be(0);
        video.FilePath.Should().Be(old);
        var correct = await WriteAsync(Path.Combine(mine.Name, video.Title + ".mp4"));
        (await scanner.ScanAndMatchFilesAsync(_downloadsDir)).MatchedVideos.Should().Be(1);

        video.FilePath.Should().Be(correct);
        video.ThumbnailFilePath.Should().BeNull();
        File.Exists(old).Should().BeTrue();
    }

    [Fact]
    public async Task Scan_OfAChannel_ShouldOnlyLinkThatChannelsVideos()
    {
        var mine = new Channel { Url = "https://www.youtube.com/@mine", Name = "Mine" };
        var theirs = new Channel { Url = "https://www.youtube.com/@theirs", Name = "Theirs" };
        _context.Channels.AddRange(mine, theirs);
        await _context.SaveChangesAsync();
        var myVideo = AddVideo("IIIIIIIIII1", "Shared title of a talk", mine.Id);
        var theirVideo = AddVideo("JJJJJJJJJJ2", "Another talk about sleep", theirs.Id);
        await _context.SaveChangesAsync();
        await WriteAsync("Shared title of a talk.mp4");
        await WriteAsync("Another talk about sleep.mp4");

        var result = await new FileScannerService(_context)
            .ScanAndMatchFilesAsync([_downloadsDir], new FileScanScope(ChannelId: mine.Id));

        result.TotalVideosWithoutPaths.Should().Be(1);
        result.MatchedVideos.Should().Be(1);
        myVideo.FilePath.Should().NotBeNull();
        theirVideo.FilePath.Should().BeNull();
    }

    [Fact]
    public async Task Scan_OfSeveralFolders_ShouldReadEachOnceAndListThoseThatAreNotThere()
    {
        var video = AddVideo("KKKKKKKKKK3", "A video in a channel folder");
        await _context.SaveChangesAsync();
        var file = await WriteAsync(Path.Combine("Chan", "A video in a channel folder [KKKKKKKKKK3].webm"));
        var missing = Path.Combine(_tempDir, "unplugged drive");

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(
            [Path.Combine(_downloadsDir, "Chan"), _downloadsDir, missing], FileScanScope.All);

        result.Success.Should().BeTrue();
        result.FoldersScanned.Should().Equal(Path.GetFullPath(_downloadsDir));
        result.MissingFolders.Should().Equal(Path.GetFullPath(missing));
        result.TotalFilesFound.Should().Be(1);
        video.FilePath.Should().Be(file);
    }

    [Fact]
    public async Task Scan_WhenNoFolderIsThere_ShouldFailAndSayWhich()
    {
        var missing = Path.Combine(_tempDir, "nowhere");

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync([missing], FileScanScope.All);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("nowhere");
    }

    [Fact]
    public async Task Scan_ShouldRelinkAVideoWhoseFileWasMovedToAnotherDrive()
    {
        var video = AddVideo("LLLLLLLLLL4", "A downloaded talk", filePath: Path.Combine(_tempDir, "old drive", "A downloaded talk.webm"));
        await _context.SaveChangesAsync();
        var file = await WriteAsync(Path.Combine("Backup", "A downloaded talk.webm"));
        await WriteAsync(Path.Combine("Backup", "A downloaded talk.info.json"), "{\"id\": \"LLLLLLLLLL4\"}");

        var result = await new FileScannerService(_context).ScanAndMatchFilesAsync(_downloadsDir);

        result.MatchedById.Should().Be(1);
        video.FilePath.Should().Be(file);
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public SyncProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }
}
