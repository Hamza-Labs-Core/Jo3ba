using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Videos the app downloaded into its own folder instead of their channel's folder can be moved where they belong.
/// </summary>
public sealed class MisplacedVideoMoverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MisplacedVideos-" + Guid.NewGuid().ToString("N"));
    private readonly string _appFolder;
    private readonly string _library;
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _factory;

    public MisplacedVideoMoverTests()
    {
        _appFolder = Path.Combine(_root, "Videos", "Make-It-Offline");
        _library = Path.Combine(_root, "Library");
        Directory.CreateDirectory(_appFolder);
        Directory.CreateDirectory(_library);
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    [Fact]
    public async Task Find_ShouldListChannelVideosInsideTheAppFolder_WithTheirChannelsFolder()
    {
        var speakerFolder = Path.Combine(_library, "Speaker");
        var speaker = AddChannel("Speaker", speakerFolder);
        var misplaced = AddVideo(speaker, File(_appFolder, "Speaker", "a.webm"));
        AddVideo(speaker, File(speakerFolder, "b.mp4"));
        AddVideo(null, File(_appFolder, "single.webm"));
        await _context.SaveChangesAsync();

        var found = await Mover().FindAsync(_appFolder, null);

        found.Should().ContainSingle();
        found[0].VideoId.Should().Be(misplaced.Id);
        found[0].ChannelName.Should().Be("Speaker");
        found[0].TargetFolder.Should().Be(speakerFolder);
    }

    [Fact]
    public async Task Find_ShouldNeverListAnArchivedVideo()
    {
        var speaker = AddChannel("Archived speaker", Path.Combine(_library, "Archived speaker"));
        var archived = AddVideo(speaker, File(_appFolder, "Archived speaker", "kept.webm"));
        archived.IsArchived = true;
        archived.ArchivedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        (await Mover().FindAsync(_appFolder, null)).Should().BeEmpty("archived videos stay where they are");
    }

    [Fact]
    public async Task Find_ForOneChannel_ShouldListOnlyItsVideos()
    {
        var first = AddChannel("First", Path.Combine(_library, "First"));
        var second = AddChannel("Second", Path.Combine(_library, "Second"));
        AddVideo(first, File(_appFolder, "First", "a.webm"));
        AddVideo(second, File(_appFolder, "Second", "b.webm"));
        await _context.SaveChangesAsync();

        var found = await Mover().FindAsync(_appFolder, null, second.Id);

        found.Should().ContainSingle().Which.ChannelId.Should().Be(second.Id);
    }

    [Fact]
    public async Task Find_WhenTheChannelsFolderIsInsideTheAppFolder_ShouldUseItsLibraryFolder()
    {
        var tartube = Path.Combine(_root, "Tartube");
        Directory.CreateDirectory(Path.Combine(tartube, "أصحاب الحديث"));
        var channel = AddChannel("أصحاب الحديث", Path.Combine(_appFolder, "أصحاب الحديث"));
        var lost = AddChannel("No clue");
        AddVideo(channel, File(_appFolder, "أصحاب الحديث", "a.webm"));
        AddVideo(lost, File(_appFolder, "No clue", "b.webm"));
        await _context.SaveChangesAsync();

        (await Mover().FindAsync(_appFolder, tartube))
            .Select(v => v.TargetFolder)
            .Should().BeEquivalentTo(Path.Combine(tartube, "أصحاب الحديث"), Path.Combine(tartube, "No clue"));
        (await Mover().FindAsync(_appFolder, null)).Should().BeEmpty("without a library folder there is nowhere to move them");
    }

    [Fact]
    public async Task Move_ShouldMoveTheVideoWithItsFiles_UpdateTheLibrary_AndRemoveTheEmptyFolder()
    {
        var tartube = Path.Combine(_root, "Tartube");
        Directory.CreateDirectory(tartube);
        var channel = AddChannel("Speaker");
        var source = Path.Combine(_appFolder, "Speaker");
        var video = AddVideo(channel, File(source, "Talk.webm"));
        video.ThumbnailFilePath = File(source, ".thumbs", "Talk.webp");
        video.InfoJsonPath = File(source, "Talk.info.json");
        video.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "ar", Format = "vtt", FilePath = File(source, "Talk.ar.vtt") });
        await _context.SaveChangesAsync();
        var mover = Mover();

        var found = await mover.FindAsync(_appFolder, tartube);
        var result = await mover.MoveAsync(found, _appFolder);

        result.Moved.Should().Be(1);
        result.Skipped.Should().BeEmpty();
        var target = Path.Combine(tartube, "Speaker");
        await using var context = _factory.CreateDbContext();
        var saved = await context.Videos.Include(v => v.SubtitleFiles).Include(v => v.Channel).SingleAsync(v => v.Id == video.Id);
        saved.FilePath.Should().Be(Path.Combine(target, "Talk.webm"));
        saved.ThumbnailFilePath.Should().Be(Path.Combine(target, ".thumbs", "Talk.webp"));
        saved.InfoJsonPath.Should().Be(Path.Combine(target, "Talk.info.json"));
        saved.SubtitleFiles.Single().FilePath.Should().Be(Path.Combine(target, "Talk.ar.vtt"));
        saved.Channel!.DownloadFolder.Should().Be(target, "its next downloads go there too");
        System.IO.File.Exists(saved.FilePath).Should().BeTrue();
        System.IO.File.Exists(saved.ThumbnailFilePath).Should().BeTrue();
        Directory.Exists(source).Should().BeFalse("the emptied folder is removed");
        Directory.Exists(_appFolder).Should().BeTrue("the app's own folder stays");
    }

    [Fact]
    public async Task Move_WhenAFileWithTheSameNameIsAlreadyThere_ShouldSkipTheVideoAndOverwriteNothing()
    {
        var target = Path.Combine(_library, "Speaker");
        var channel = AddChannel("Speaker", target);
        var video = AddVideo(channel, File(_appFolder, "Speaker", "Talk.webm"));
        var existing = File(target, "Talk.webm");
        System.IO.File.WriteAllText(existing, "already here");
        await _context.SaveChangesAsync();
        var mover = Mover();

        var result = await mover.MoveAsync(await mover.FindAsync(_appFolder, null), _appFolder);

        result.Moved.Should().Be(0);
        result.Skipped.Should().ContainSingle().Which.Should().Contain("same name");
        System.IO.File.ReadAllText(existing).Should().Be("already here");
        System.IO.File.Exists(video.FilePath).Should().BeTrue();
        await using var context = _factory.CreateDbContext();
        (await context.Videos.SingleAsync(v => v.Id == video.Id)).FilePath.Should().Be(video.FilePath);
    }

    [Fact]
    public async Task Move_WhenTheChannelsDriveIsNotAvailable_ShouldMoveNothingAndCreateNothing()
    {
        var unplugged = Path.Combine(_root, "Unplugged drive", "Library", "Speaker");
        var channel = AddChannel("Speaker", unplugged);
        var video = AddVideo(channel, File(_appFolder, "Speaker", "Talk.webm"));
        await _context.SaveChangesAsync();
        var mover = Mover();

        var result = await mover.MoveAsync(await mover.FindAsync(_appFolder, null), _appFolder);

        result.Moved.Should().Be(0);
        result.Skipped.Should().ContainSingle().Which.Should().Contain("not available");
        Directory.Exists(Path.Combine(_root, "Unplugged drive")).Should().BeFalse();
        System.IO.File.Exists(video.FilePath).Should().BeTrue();
    }

    [Theory]
    [InlineData("Talk.webm", "Talk.webm")]
    [InlineData(".thumbs/Talk.webp", ".thumbs/Talk.webp")]
    [InlineData("../elsewhere/Talk.info.json", "Talk.info.json")]
    public void Destination_ShouldKeepTheFilesPlaceRelativeToTheVideo(string relative, string expected)
    {
        var videoFolder = Path.Combine(_appFolder, "Speaker");
        var file = Path.GetFullPath(Path.Combine(videoFolder, relative));

        MisplacedVideoMover.Destination(file, videoFolder, Path.Combine(_library, "Speaker"))
            .Should().Be(Path.GetFullPath(Path.Combine(_library, "Speaker", expected)));
    }

    [Fact]
    public async Task Move_ShouldTakeAlongAndRecordTheFilesNamedAfterTheVideoThatTheLibraryDidNotKnow()
    {
        var target = Path.Combine(_library, "Speaker");
        Directory.CreateDirectory(target);
        var channel = AddChannel("Speaker", target);
        var source = Path.Combine(_appFolder, "Speaker");
        var video = AddVideo(channel, File(source, "Talk.webm"));
        File(source, "Talk.webp");
        File(source, "Talk.en.vtt");
        File(source, "Talk.info.json");
        // Another video whose name starts the same: its files are its own
        File(source, "Talk.Part2.mp4");
        File(source, "Talk.Part2.webp");
        await _context.SaveChangesAsync();
        var mover = Mover();

        var result = await mover.MoveAsync(await mover.FindAsync(_appFolder, null), _appFolder);

        result.Moved.Should().Be(1);
        await using var context = _factory.CreateDbContext();
        var saved = await context.Videos.Include(v => v.SubtitleFiles).SingleAsync(v => v.Id == video.Id);
        saved.ThumbnailFilePath.Should().Be(Path.Combine(target, "Talk.webp"));
        saved.InfoJsonPath.Should().Be(Path.Combine(target, "Talk.info.json"));
        saved.SubtitleFiles.Should().ContainSingle().Which.Should().Match<SubtitleFile>(s =>
            s.FilePath == Path.Combine(target, "Talk.en.vtt") && s.LanguageCode == "en" && s.Format == "vtt");
        System.IO.File.Exists(Path.Combine(target, "Talk.webp")).Should().BeTrue();
        System.IO.File.Exists(Path.Combine(source, "Talk.Part2.webp")).Should().BeTrue("it belongs to Talk.Part2.mp4");
        System.IO.File.Exists(Path.Combine(target, "Talk.Part2.webp")).Should().BeFalse();
    }

    [Fact]
    public async Task Move_ShouldTakeAlongTheDubbedAudioAndSubtitlesInEveryLanguage()
    {
        var target = Path.Combine(_library, "Speaker");
        Directory.CreateDirectory(target);
        var channel = AddChannel("Speaker", target);
        var source = Path.Combine(_appFolder, "Speaker");
        AddVideo(channel, File(source, "Talk.webm"));
        var names = new[] { "Talk.es.m4a", "Talk.pt-BR.webm", "Talk.ja.vtt", Path.Combine(".subs", "Talk.fr.srt") };
        foreach (var name in names)
            File(source, name);
        await _context.SaveChangesAsync();
        var mover = Mover();

        var result = await mover.MoveAsync(await mover.FindAsync(_appFolder, null), _appFolder);

        result.Moved.Should().Be(1);
        foreach (var name in names)
        {
            System.IO.File.Exists(Path.Combine(target, name)).Should().BeTrue(name);
            System.IO.File.Exists(Path.Combine(source, name)).Should().BeFalse(name);
        }
    }

    [Fact]
    public async Task Leftovers_OfVideosAlreadyInTheirFolder_ShouldMoveOnTheirOwnAndBeRecorded()
    {
        var target = Path.Combine(_library, "Speaker");
        var channel = AddChannel("Speaker", target);
        var video = AddVideo(channel, File(target, "Talk.mp4"));
        var source = Path.Combine(_appFolder, "Speaker");
        File(source, "Talk.webp");
        File(source, ".thumbs", "Talk.jpg");
        File(source, "Talk.ar.vtt");
        File(source, "Unknown.webp");
        // A video the library tracks in the app's folder takes its own files along, they are not leftovers
        var stays = AddVideo(channel, File(_appFolder, "Other", "Lecture.webm"));
        File(_appFolder, "Other", "Lecture.webp");
        await _context.SaveChangesAsync();
        var mover = Mover();

        var leftovers = await mover.FindLeftoversAsync(_appFolder);

        leftovers.Select(l => Path.GetFileName(l.FilePath)).Should().BeEquivalentTo("Talk.webp", "Talk.jpg", "Talk.ar.vtt");
        leftovers.Single(l => l.FilePath.EndsWith("Talk.jpg")).TargetPath.Should().Be(Path.Combine(target, ".thumbs", "Talk.jpg"));
        (await mover.FindLeftoversAsync(_appFolder, channel.Id + 100)).Should().BeEmpty();

        var result = await mover.MoveAsync([], _appFolder, leftovers: leftovers);

        result.FilesMoved.Should().Be(3);
        System.IO.File.Exists(Path.Combine(target, "Talk.webp")).Should().BeTrue();
        System.IO.File.Exists(Path.Combine(target, ".thumbs", "Talk.jpg")).Should().BeTrue();
        System.IO.File.Exists(Path.Combine(source, "Unknown.webp")).Should().BeTrue("no video of that name is known");
        await using var context = _factory.CreateDbContext();
        var saved = await context.Videos.Include(v => v.SubtitleFiles).SingleAsync(v => v.Id == video.Id);
        saved.ThumbnailFilePath.Should().NotBeNull().And.StartWith(target);
        saved.SubtitleFiles.Should().ContainSingle().Which.LanguageCode.Should().Be("ar");
        stays.Id.Should().BePositive();
    }

    [Fact]
    public async Task Leftover_WhoseNameIsTakenNextToItsVideo_ShouldStay()
    {
        var target = Path.Combine(_library, "Speaker");
        var channel = AddChannel("Speaker", target);
        AddVideo(channel, File(target, "Talk.mp4"));
        File(target, "Talk.webp");
        var leftover = File(_appFolder, "Speaker", "Talk.webp");
        await _context.SaveChangesAsync();
        var mover = Mover();

        var result = await mover.MoveAsync([], _appFolder, leftovers: await mover.FindLeftoversAsync(_appFolder));

        result.FilesMoved.Should().Be(0);
        result.Skipped.Should().ContainSingle().Which.Should().Contain("same name");
        System.IO.File.Exists(leftover).Should().BeTrue();
    }

    [Theory]
    [InlineData("Talk.en.vtt", "Talk")]
    [InlineData("Talk.info.json", "Talk")]
    [InlineData("Talk.Part2.webp", "Talk.Part2")]
    [InlineData("Talk.Part2.en.vtt", "Talk.Part2")]
    [InlineData("Other.webp", null)]
    public void OwnerName_ShouldBeTheLongestKnownVideoName(string file, string? owner)
    {
        var names = new[] { "Talk", "Talk.Part2" };
        MisplacedVideoMover.OwnerName(file, n => names.Contains(n)).Should().Be(owner);
    }

    [Fact]
    public void Summary_ShouldNameEachChannelItsFolderAndHowManyVideosGoThere()
    {
        var videos = new[]
        {
            new MisplacedVideo(1, "a", 1, "أصحاب الحديث", "x", @"Y:\أصحاب الحديث"),
            new MisplacedVideo(2, "b", 1, "أصحاب الحديث", "y", @"Y:\أصحاب الحديث"),
            new MisplacedVideo(3, "c", 2, "Speaker", "z", @"Y:\Speaker"),
        };

        var summary = MakeItOffline.Avalonia.ViewModels.SubscriptionsViewModel.DescribeMisplaced(videos, _appFolder);

        summary.Should().Contain("3 video(s) of 2 channel(s)");
        summary.Should().Contain(@"• أصحاب الحديث → Y:\أصحاب الحديث (2)");
        summary.Should().Contain(@"• Speaker → Y:\Speaker (1)");
    }

    [Fact]
    public void LibraryFolder_ShouldBeWhereTheChannelFoldersAre_ElseTartubes_ElseTheAppsFolder()
    {
        string? none = null;
        MakeItOffline.Avalonia.ViewModels.SubscriptionsViewModel
            .LibraryFolder([Path.Combine(_library, "A"), Path.Combine(_library, "B"), Path.Combine(_appFolder, "C"), none], _appFolder, "T")
            .Should().Be(_library);
        MakeItOffline.Avalonia.ViewModels.SubscriptionsViewModel
            .LibraryFolder([Path.Combine(_appFolder, "C")], _appFolder, "T").Should().Be("T");
        MakeItOffline.Avalonia.ViewModels.SubscriptionsViewModel
            .LibraryFolder([], _appFolder, null).Should().Be(_appFolder);
    }

    [Fact]
    public void ExistingFolder_ShouldBeTheNearestFolderThatExists()
    {
        MakeItOffline.Avalonia.ViewModels.SubscriptionsViewModel.ExistingFolder(_library).Should().Be(_library);
        MakeItOffline.Avalonia.ViewModels.SubscriptionsViewModel.ExistingFolder(Path.Combine(_library, "Not yet", "Deeper"))
            .Should().Be(_library);
    }

    private MisplacedVideoMover Mover() => new(_factory, new Mock<ILoggerService>().Object);

    /// <summary>Creates a file at the combined path, with its folders.</summary>
    private static string File(params string[] parts)
    {
        var path = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, "video");
        return path;
    }

    private Channel AddChannel(string name, string? folder = null)
    {
        var channel = new Channel { Url = $"https://youtube.com/@{Guid.NewGuid():N}", Name = name, DownloadFolder = folder, CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(channel);
        return channel;
    }

    private Video AddVideo(Channel? channel, string path)
    {
        var video = new Video { Url = $"https://youtu.be/{Guid.NewGuid():N}", Title = Path.GetFileName(path), FilePath = path, Channel = channel, CreatedAt = DateTime.UtcNow };
        _context.Videos.Add(video);
        return video;
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }
}
