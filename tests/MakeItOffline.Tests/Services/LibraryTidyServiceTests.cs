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
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Tidy files (LI24): a scan lists what it found and would change, nothing changes until applied, and nothing outside
/// the library's folders is ever touched.
/// </summary>
public sealed class LibraryTidyServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tidy-{Guid.NewGuid():N}");
    private readonly string _library;
    private readonly string _channelFolder;
    private readonly string _elsewhere;
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly FakeProbe _probe = new();
    private readonly PermanentDelete _trash = new();

    public LibraryTidyServiceTests()
    {
        _library = Path.Combine(_root, "Downloads");
        _channelFolder = Path.Combine(_root, "Channels", "Lectures");
        _elsewhere = Path.Combine(_root, "Elsewhere");
        foreach (var folder in new[] { _library, _channelFolder, _elsewhere })
            Directory.CreateDirectory(folder);

        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private sealed class FakeProbe : IMediaDetailProbe
    {
        public HashSet<string> Broken { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Probed { get; } = [];
        public bool ReadsNothing { get; set; }

        public Task<MediaProbeDetail?> ProbeAsync(string filePath, double tailFromSeconds, CancellationToken cancellationToken)
        {
            Probed.Add(filePath);
            return Task.FromResult(ReadsNothing || Broken.Contains(filePath)
                ? null
                : new MediaProbeDetail([new ProbedStream("video", false, 10), new ProbedStream("audio", false, 10)], 10, []));
        }
    }

    private LibraryTidyService Service(bool probeAvailable = true) =>
        new(_factory, () => _library, _probe, () => probeAvailable, _trash, null);

    private LibraryTidyService Service(Func<bool> probeAvailable, ILoggerService? logger = null) =>
        new(_factory, () => _library, _probe, probeAvailable, _trash, logger);

    private static string Write(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<int> AddVideoAsync(string title, string? file, string? thumbnail = null, string? info = null)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={Guid.NewGuid():N}",
            Title = title,
            FilePath = file,
            ThumbnailFilePath = thumbnail,
            InfoJsonPath = info,
            Status = file == null ? DownloadStatus.Queued : DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    private async Task AddChannelFolderAsync()
    {
        await using var context = _factory.CreateDbContext();
        context.Channels.Add(new Channel { Name = "Lectures", Url = "https://www.youtube.com/@lectures", DownloadFolder = _channelFolder, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
    }

    private async Task<(string Good, int GoodId, string Bad, int BadId)> AddGoodAndBadAsync()
    {
        var good = Write(Path.Combine(_library, "Good.mp4"));
        var bad = Write(Path.Combine(_library, "Bad.mp4"));
        Write(Path.Combine(_library, "Bad.jpg"));
        _probe.Broken.Add(bad);
        return (good, await AddVideoAsync("Good", good), bad, await AddVideoAsync("Bad", bad));
    }

    private static readonly TidyOptions Unplayable = new() { CheckPlayable = true, DeleteUnplayable = true, CheckThumbnails = false, CheckMetadata = false };

    [Fact]
    public async Task DeleteUnplayable_ShouldDeleteOnlyThatVideoFile_AndKeepTheVideoAsNotDownloaded()
    {
        var (good, goodId, bad, badId) = await AddGoodAndBadAsync();
        var dialog = new TidyViewModel(Service()) { CheckThumbnails = false, CheckMetadata = false, DeleteUnplayable = true };
        dialog.CanDeleteUnplayable.Should().BeFalse();
        dialog.Options.DeleteUnplayable.Should().BeFalse("the files are not checked");
        dialog.CheckPlayable = true;
        dialog.CanDeleteUnplayable.Should().BeTrue();

        await dialog.ScanCommand.ExecuteAsync(null);
        dialog.Rows.Should().ContainSingle().Which.Item.Should().Match<TidyItem>(i => i.Kind == TidyItemKind.DeleteUnplayable && i.VideoId == badId);
        File.Exists(bad).Should().BeTrue("a scan changes nothing");
        dialog.ApplyCommand.Execute(null);
        dialog.ConfirmText.Should().Be(Loc.F("Tidy.ConfirmUnplayable", 1));
        await dialog.ConfirmApplyCommand.ExecuteAsync(null);

        File.Exists(bad).Should().BeFalse();
        File.Exists(good).Should().BeTrue();
        File.Exists(Path.Combine(_library, "Bad.jpg")).Should().BeTrue();
        dialog.StatusText.Should().Be(Loc.F("Tidy.Applied", 1, 0));
        await using var context = _factory.CreateDbContext();
        (await context.Videos.SingleAsync(v => v.Id == badId)).Should().Match<Video>(v => v.FilePath == null && v.IsFileRemoved && v.ThumbnailFilePath == null);
        (await context.Videos.SingleAsync(v => v.Id == goodId)).FilePath.Should().Be(good);
    }

    [Theory]
    [InlineData("playable now")]
    [InlineData("ffprobe broken")]
    [InlineData("ffprobe gone")]
    [InlineData("in use")]
    [InlineData("other file")]
    public async Task DeleteUnplayable_ShouldLeaveTheFile_WhenTheSecondCheckDoesNotConfirmIt(string change)
    {
        if (change == "in use" && !OperatingSystem.IsWindows())
            return;
        var (_, _, bad, badId) = await AddGoodAndBadAsync();
        var available = true;
        var service = Service(() => available);
        var plan = await service.ScanAsync(Unplayable);
        FileStream? held = null;
        switch (change)
        {
            case "playable now":
                _probe.Broken.Clear();
                break;
            case "ffprobe broken":
                _probe.ReadsNothing = true;
                break;
            case "ffprobe gone":
                available = false;
                break;
            case "in use":
                held = new FileStream(bad, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                break;
            default:
                await using (var context = _factory.CreateDbContext())
                    await context.Videos.Where(v => v.Id == badId).ExecuteUpdateAsync(s => s.SetProperty(v => v.FilePath, Path.Combine(_library, "Good.mp4")));
                break;
        }

        TidyResult result;
        using (held)
            result = await service.ApplyAsync(plan.Items);

        result.Deleted.Should().Be(0);
        result.Problems.Should().Equal(Loc.F("Tidy.ProblemUnplayable", bad));
        File.Exists(bad).Should().BeTrue();
        await using var after = _factory.CreateDbContext();
        (await after.Videos.SingleAsync(v => v.Id == badId)).FilePath.Should().NotBeNull();
    }

    [Fact]
    public async Task Scan_ShouldFindMissingFilesThumbnailsAndInfoFiles_AndChangeNothing()
    {
        var complete = Write(Path.Combine(_library, "Complete.mp4"));
        Write(Path.Combine(_library, "Complete.jpg"));
        Write(Path.Combine(_library, "Complete.info.json"), "{}");
        var bare = Write(Path.Combine(_library, "Bare.mp4"));
        await AddVideoAsync("Complete", complete);
        var bareId = await AddVideoAsync("Bare", bare);
        var goneId = await AddVideoAsync("Gone", Path.Combine(_library, "Gone.mp4"));
        await AddVideoAsync("Not downloaded", null);

        var plan = await Service().ScanAsync(new TidyOptions());

        plan.Videos.Should().Be(3);
        plan.Items.Select(i => (i.Kind, i.VideoId)).Should().BeEquivalentTo(new[]
        {
            (TidyItemKind.NoThumbnail, bareId), (TidyItemKind.NoMetadata, bareId), (TidyItemKind.FileMissing, goneId)
        });
        plan.Items.Should().OnlyContain(i => !i.IsChange);
        Directory.GetFiles(_library).Should().HaveCount(4, "a scan changes nothing");
    }

    [Fact]
    public async Task Scan_ShouldPlanDeletingAndMoving_TheChosenKinds()
    {
        var video = Write(Path.Combine(_library, "Talk.mp4"));
        var thumbnail = Write(Path.Combine(_library, "Talk.webp"));
        var description = Write(Path.Combine(_library, "Talk.description"));
        var info = Write(Path.Combine(_library, CompanionFilePlacer.DataFolder, "Talk.info.json"), "{}");
        var annotations = Write(Path.Combine(_library, "Talk.annotations.xml"));
        var otherVideo = Write(Path.Combine(_library, "Talk.Part2.mp4"));
        var otherThumbnail = Write(Path.Combine(_library, "Talk.Part2.webp"));
        await AddVideoAsync("Talk", video, thumbnail, info);

        var plan = await Service().ScanAsync(new TidyOptions
        {
            Thumbnails = TidyFileAction.MoveToSubFolder,
            Descriptions = TidyFileAction.Delete,
            InfoFiles = TidyFileAction.MoveNextToVideo,
            DeleteAnnotations = true
        });

        plan.Items.Where(i => i.IsChange).Select(i => (i.Kind, i.Path, i.Destination)).Should().BeEquivalentTo(new (TidyItemKind, string, string?)[]
        {
            (TidyItemKind.MoveFile, thumbnail, Path.Combine(_library, CompanionFilePlacer.ThumbnailFolder, "Talk.webp")),
            (TidyItemKind.DeleteFile, description, null),
            (TidyItemKind.MoveFile, info, Path.Combine(_library, "Talk.info.json")),
            (TidyItemKind.DeleteFile, annotations, null)
        });
        plan.Items.Should().NotContain(i => i.Path == otherThumbnail || i.Path == otherVideo, "Talk.Part2 is another video's");
    }

    [Fact]
    public async Task Apply_ShouldMakeTheChanges_AndTheRecordsShouldFollowTheFiles()
    {
        var video = Write(Path.Combine(_library, "Talk.mp4"));
        var thumbnail = Write(Path.Combine(_library, "Talk.jpg"));
        var info = Write(Path.Combine(_library, "Talk.info.json"), "{}");
        var id = await AddVideoAsync("Talk", video, thumbnail, info);
        var service = Service();
        var plan = await service.ScanAsync(new TidyOptions { Thumbnails = TidyFileAction.MoveToSubFolder, InfoFiles = TidyFileAction.Delete });

        var result = await service.ApplyAsync(plan.Items);

        result.Deleted.Should().Be(1);
        result.Moved.Should().Be(1);
        result.Problems.Should().BeEmpty();
        var moved = Path.Combine(_library, CompanionFilePlacer.ThumbnailFolder, "Talk.jpg");
        File.Exists(moved).Should().BeTrue();
        File.Exists(thumbnail).Should().BeFalse();
        File.Exists(info).Should().BeFalse();
        File.Exists(video).Should().BeTrue("the video itself is never changed");
        await using var context = _factory.CreateDbContext();
        var row = await context.Videos.SingleAsync(v => v.Id == id);
        row.ThumbnailFilePath.Should().Be(moved);
        row.InfoJsonPath.Should().BeNull();
    }

    [Fact]
    public async Task FilesOutsideTheLibrarysFolders_ShouldNeverBeTouched()
    {
        var outside = Write(Path.Combine(_elsewhere, "Stray.mp4"));
        var outsideThumbnail = Write(Path.Combine(_elsewhere, "Stray.jpg"));
        await AddVideoAsync("Stray", outside);
        var service = Service();

        var plan = await service.ScanAsync(new TidyOptions { Thumbnails = TidyFileAction.Delete });
        var forged = new TidyItem(TidyItemKind.DeleteFile, 1, "Stray", outsideThumbnail);
        var result = await service.ApplyAsync([forged]);

        plan.Videos.Should().Be(0);
        plan.Outside.Should().Be(1);
        plan.Items.Should().BeEmpty();
        result.Deleted.Should().Be(0);
        result.Problems.Should().ContainSingle();
        File.Exists(outsideThumbnail).Should().BeTrue();
    }

    [Fact]
    public async Task ChannelFolders_ShouldBeLibraryFolders()
    {
        await AddChannelFolderAsync();
        var video = Write(Path.Combine(_channelFolder, "Lesson.mp4"));
        var description = Write(Path.Combine(_channelFolder, "Lesson.description"));
        await AddVideoAsync("Lesson", video);
        var service = Service();

        var folders = await service.GetFoldersAsync();
        var plan = await service.ScanAsync(new TidyOptions { Descriptions = TidyFileAction.Delete, CheckThumbnails = false, CheckMetadata = false });

        folders.Should().HaveCount(2);
        plan.Items.Should().ContainSingle(i => i.Path == description && i.Kind == TidyItemKind.DeleteFile);
    }

    [Fact]
    public async Task Playable_ShouldBeCheckedWithFfprobe_OnlyWhenChosen()
    {
        var good = Write(Path.Combine(_library, "Good.mp4"));
        var broken = Write(Path.Combine(_library, "Broken.mp4"));
        await AddVideoAsync("Good", good);
        var brokenId = await AddVideoAsync("Broken", broken);
        _probe.Broken.Add(broken);
        var quiet = new TidyOptions { CheckThumbnails = false, CheckMetadata = false };

        (await Service().ScanAsync(quiet)).Items.Should().BeEmpty();
        _probe.Probed.Should().BeEmpty();

        var plan = await Service().ScanAsync(quiet with { CheckPlayable = true });
        plan.Items.Should().ContainSingle().Which.Should().Be(new TidyItem(TidyItemKind.Unplayable, brokenId, "Broken", broken));

        _probe.Probed.Clear();
        (await Service(probeAvailable: false).ScanAsync(quiet with { CheckPlayable = true })).Items.Should().BeEmpty();
        _probe.Probed.Should().BeEmpty("without ffprobe nothing is said about the files");
    }

    [Fact]
    public void Playable_ShouldNeedAPictureOrSound_NotOnlyCoverArt()
    {
        LibraryTidyService.IsPlayable(null).Should().BeFalse();
        LibraryTidyService.IsPlayable(new MediaProbeDetail([new ProbedStream("video", true, null)], null, [])).Should().BeFalse();
        LibraryTidyService.IsPlayable(new MediaProbeDetail([new ProbedStream("audio", false, 3)], 3, [])).Should().BeTrue();
    }

    [Fact]
    public async Task Apply_ShouldNotOverwrite_AndShouldListWhatItCouldNotDo()
    {
        var video = Write(Path.Combine(_library, "Talk.mp4"));
        var thumbnail = Write(Path.Combine(_library, "Talk.jpg"));
        await AddVideoAsync("Talk", video, thumbnail);
        var service = Service();
        var plan = await service.ScanAsync(new TidyOptions { Thumbnails = TidyFileAction.MoveToSubFolder });
        Write(Path.Combine(_library, CompanionFilePlacer.ThumbnailFolder, "Talk.jpg"), "already there");

        var result = await service.ApplyAsync(plan.Items);

        result.Moved.Should().Be(0);
        result.Problems.Should().ContainSingle();
        File.Exists(thumbnail).Should().BeTrue();
    }

    private static void WriteWebp(string path)
    {
        using var bitmap = new SkiaSharp.SKBitmap(8, 6);
        bitmap.Erase(SkiaSharp.SKColors.Red);
        using var data = SkiaSharp.SKImage.FromBitmap(bitmap).Encode(SkiaSharp.SKEncodedImageFormat.Webp, 90);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data.ToArray());
    }

    [Theory]
    [InlineData(TidyFileAction.Keep, "Talk.jpg")]
    [InlineData(TidyFileAction.MoveToSubFolder, ".thumbs/Talk.jpg")]
    public async Task ConvertWebp_ShouldSaveJpg_FollowIt_AndPutTheWebpInTheTrash(TidyFileAction thumbnails, string expected)
    {
        var video = Write(Path.Combine(_library, "Talk.mp4"));
        var webp = Path.Combine(_library, "Talk.webp");
        WriteWebp(webp);
        var id = await AddVideoAsync("Talk", video, thumbnail: webp);

        var plan = await Service().ScanAsync(new TidyOptions { ConvertWebp = true, Thumbnails = thumbnails });
        var jpg = Path.Combine(_library, expected.Replace('/', Path.DirectorySeparatorChar));
        plan.Items.Single(i => i.IsChange).Should().Be(new TidyItem(TidyItemKind.ConvertFile, id, "Talk", webp, jpg));
        var result = await Service().ApplyAsync(plan.Items);

        result.Should().BeEquivalentTo(new { Converted = 1, Deleted = 0, Moved = 0 });
        result.Problems.Should().BeEmpty();
        File.Exists(webp).Should().BeFalse();
        using (var picture = SkiaSharp.SKBitmap.Decode(jpg))
            (picture.Width, picture.Height).Should().Be((8, 6));
        File.ReadAllBytes(jpg).Take(2).Should().Equal(0xFF, 0xD8);
        await using var context = _factory.CreateDbContext();
        (await context.Videos.FindAsync(id))!.ThumbnailFilePath.Should().Be(jpg);
    }

    [Fact]
    public async Task ConvertWebp_ShouldLeaveAFileThatIsNoPicture_AndOneWhoseJpgIsThere()
    {
        var broken = Write(Path.Combine(_library, "Broken.webp"), "not a picture");
        await AddVideoAsync("Broken", Write(Path.Combine(_library, "Broken.mp4")), thumbnail: broken);
        var both = Path.Combine(_library, "Both.webp");
        WriteWebp(both);
        Write(Path.Combine(_library, "Both.jpg"), "jpg");
        await AddVideoAsync("Both", Write(Path.Combine(_library, "Both.mp4")));

        var plan = await Service().ScanAsync(new TidyOptions { ConvertWebp = true });
        plan.Items.Where(i => i.IsChange).Select(i => i.Path).Should().Equal(broken);
        var result = await Service().ApplyAsync(plan.Items);

        result.Converted.Should().Be(0);
        result.Problems.Should().ContainSingle().Which.Should().Contain(broken);
        Directory.GetFiles(_library).Select(Path.GetFileName).Should()
            .BeEquivalentTo("Broken.webp", "Broken.mp4", "Both.webp", "Both.jpg", "Both.mp4");
        File.ReadAllText(Path.Combine(_library, "Both.jpg")).Should().Be("jpg");
    }

    [Fact]
    public async Task DeleteDownloadArchive_ShouldDeleteOnlyAnArchive()
    {
        var archive = Write(Path.Combine(_elsewhere, "archive.txt"), "youtube dQw4w9WgXcQ\nvimeo 12345\n");
        LibraryTidyService Tidy(string? path) => new(_factory, () => _library, _probe, () => true, _trash, null, () => path);
        var asked = new TidyOptions { DeleteDownloadArchive = true };

        (await Tidy(archive).ScanAsync(new TidyOptions())).Items.Should().BeEmpty("it was not asked for");
        (await Tidy(Path.Combine(_elsewhere, "none.txt")).ScanAsync(asked)).Items.Should().BeEmpty();
        var letter = Write(Path.Combine(_elsewhere, "letter.txt"), "Dear reader, this is no archive.");
        (await Tidy(letter).ScanAsync(asked)).Items.Should().BeEmpty("another file named by mistake is never deleted");

        var plan = await Tidy(archive).ScanAsync(asked);
        plan.Items.Should().ContainSingle().Which.Kind.Should().Be(TidyItemKind.DeleteArchive);
        (await Tidy(letter).ApplyAsync(plan.Items)).Deleted.Should().Be(0, "the settings name another file now");
        File.Exists(archive).Should().BeTrue();

        (await Tidy(archive).ApplyAsync(plan.Items)).Should().BeEquivalentTo(new { Deleted = 1, Moved = 0 });
        File.Exists(archive).Should().BeFalse();
        File.Exists(letter).Should().BeTrue();
    }

    [Fact]
    public async Task DeleteDownloadArchive_BesideTheVideos_ShouldDeleteThoseInTheLibrarysFolders()
    {
        var top = Write(Path.Combine(_library, "ytdl-archive.txt"), "youtube dQw4w9WgXcQ\n");
        var sub = Write(Path.Combine(_library, "Channel", "ytdl-archive.txt"), "vimeo 12345\n");
        var notes = Write(Path.Combine(_library, "Notes", "ytdl-archive.txt"), "these are my own notes\n");
        var outside = Write(Path.Combine(_elsewhere, "ytdl-archive.txt"), "youtube dQw4w9WgXcQ\n");
        var one = Write(Path.Combine(_elsewhere, "archive.txt"), "youtube dQw4w9WgXcQ\n");
        var service = new LibraryTidyService(_factory, () => _library, _probe, () => true, _trash, null, () => one, () => true);

        var plan = await service.ScanAsync(new TidyOptions { DeleteDownloadArchive = true });
        plan.Items.Select(i => i.Path).Should().BeEquivalentTo(top, sub);
        (await service.ApplyAsync(plan.Items)).Deleted.Should().Be(2);

        new[] { top, sub, notes, outside, one }.Select(File.Exists).Should().Equal(false, false, true, true, true);
    }

    [Fact]
    public void Folders_ShouldBeEachOnce_AndLeaveOutOnesInsideOthers()
    {
        Directory.CreateDirectory(Path.Combine(_library, "Sub"));

        var folders = LibraryTidyService.Folders([_library, _library + Path.DirectorySeparatorChar, Path.Combine(_library, "Sub"), _channelFolder,
            Path.Combine(_root, "Not there"), null, ""]);

        folders.Should().Equal(_library, _channelFolder);
    }

    [Fact]
    public async Task ViewModel_ShouldPreviewThenApplyOnlyTheChosenChanges_AfterAsking()
    {
        var video = Write(Path.Combine(_library, "Talk.mp4"));
        var description = Write(Path.Combine(_library, "Talk.description"));
        var annotations = Write(Path.Combine(_library, "Talk.annotations.xml"));
        await AddVideoAsync("Talk", video);
        var dialog = new TidyViewModel(Service()) { DescriptionAction = (int)TidyFileAction.Delete, DeleteAnnotations = true };
        var changed = 0;
        dialog.LibraryChanged += () => changed++;

        await dialog.ScanCommand.ExecuteAsync(null);
        dialog.Rows.Where(r => r.IsChange).Should().HaveCount(2);
        dialog.Rows.Single(r => r.Item.Path == annotations).IsSelected = false;
        dialog.ApplyCommand.Execute(null);

        dialog.IsConfirmingApply.Should().BeTrue();
        File.Exists(description).Should().BeTrue("nothing changes before the change is confirmed");
        await dialog.ConfirmApplyCommand.ExecuteAsync(null);

        File.Exists(description).Should().BeFalse();
        File.Exists(annotations).Should().BeTrue("it was left out");
        changed.Should().Be(1);
        dialog.Rows.Should().NotContain(r => r.Item.Path == description);
    }

    [Fact]
    public async Task Scan_ShouldSayThePlayableCheckWasSkipped_AndLogIt_WhenFfprobeIsNotFound()
    {
        var video = Write(Path.Combine(_library, "Talk.mp4"));
        await AddVideoAsync("Talk", video);
        var quiet = new TidyOptions { CheckThumbnails = false, CheckMetadata = false, CheckPlayable = true };
        var logger = new Mock<ILoggerService>();

        var plan = await Service(() => false, logger.Object).ScanAsync(quiet);

        plan.PlayableSkipped.Should().BeTrue();
        _probe.Probed.Should().BeEmpty();
        logger.Verify(l => l.LogWarning(It.Is<string>(m => m.Contains("ffprobe") && m.Contains("skipped")), It.IsAny<object[]>()),
            Times.Once());
        (await Service().ScanAsync(quiet)).PlayableSkipped.Should().BeFalse("ffprobe is there");
        (await Service(probeAvailable: false).ScanAsync(quiet with { CheckPlayable = false })).PlayableSkipped
            .Should().BeFalse("the check was not asked for");
    }

    [Fact]
    public void ViewModel_WithoutFfprobe_ShouldTurnThePlayableCheckOff_AndPointToSettings()
    {
        var available = false;
        var dialog = new TidyViewModel(Service(() => available));
        var opened = 0;
        dialog.OpenFFmpegSettingsRequested += () => opened++;

        dialog.CanCheckPlayable.Should().BeFalse();
        dialog.PlayableCheckUnavailable.Should().BeTrue("the window says why the check is off before any scan");
        dialog.OpenFFmpegSettingsCommand.Execute(null);
        opened.Should().Be(1);

        available = true;
        dialog.RefreshPlayableCheck();
        dialog.CanCheckPlayable.Should().BeTrue("FFmpeg installed in Settings turns the check on");
        dialog.PlayableCheckUnavailable.Should().BeFalse();
    }

    [Fact]
    public async Task ViewModel_ShouldSayThePlayableCheckWasSkipped_WhenFfprobeIsGoneAtTheScan()
    {
        var video = Write(Path.Combine(_library, "Talk.mp4"));
        await AddVideoAsync("Talk", video);
        var available = true;
        var dialog = new TidyViewModel(Service(() => available))
        {
            CheckPlayable = true,
            CheckThumbnails = false,
            CheckMetadata = false
        };
        dialog.CanCheckPlayable.Should().BeTrue();

        available = false;
        await dialog.ScanCommand.ExecuteAsync(null);

        dialog.StatusText.Should().Contain(Loc.T("Tidy.PlayableSkipped"));
        dialog.CanCheckPlayable.Should().BeFalse();
        dialog.PlayableCheckUnavailable.Should().BeTrue();
        _probe.Probed.Should().BeEmpty();

        available = true;
        await dialog.ScanCommand.ExecuteAsync(null);
        dialog.StatusText.Should().NotContain(Loc.T("Tidy.PlayableSkipped"));
        dialog.CanCheckPlayable.Should().BeTrue();
    }
}
