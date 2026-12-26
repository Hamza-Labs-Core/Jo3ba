using System;
using System.Collections.Generic;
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
/// Renaming channels, playlists and videos: the name on the site is kept, search follows the new title, and a video's
/// files are renamed all together or not at all.
/// </summary>
public sealed class LibraryRenameTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _factory;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"jo3ba-rename-{Guid.NewGuid():N}");

    public LibraryRenameTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_folder);
    }

    // ===== Channels and playlists =====

    [Fact]
    public async Task RenameChannel_ShouldKeepTheNameOnTheSite()
    {
        var channel = AddChannel("Site name");
        await _context.SaveChangesAsync();

        var shown = await Rename().RenameChannelAsync(channel.Id, "  My name  ");

        shown.Should().Be("My name");
        await using var check = _factory.CreateDbContext();
        var saved = await check.Channels.SingleAsync();
        saved.Name.Should().Be("Site name");
        saved.CustomName.Should().Be("My name");
        saved.DisplayName.Should().Be("My name");
        saved.NameOnSiteText.Should().Be("Name on the site: Site name");
    }

    [Fact]
    public async Task RenamedChannel_ShouldKeepItsNameWhenACheckChangesTheSiteName()
    {
        var channel = AddChannel("Site name");
        await _context.SaveChangesAsync();
        await Rename().RenameChannelAsync(channel.Id, "My name");

        // A check writes what the site reports into Name
        await using (var check = _factory.CreateDbContext())
        {
            var stored = await check.Channels.SingleAsync();
            stored.Name = "Site name 2024";
            await check.SaveChangesAsync();
        }

        await using var after = _factory.CreateDbContext();
        var saved = await after.Channels.SingleAsync();
        saved.DisplayName.Should().Be("My name");
        saved.NameOnSiteText.Should().Be("Name on the site: Site name 2024");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("Site name")]
    public async Task RenameChannel_BlankOrTheSiteName_ShouldTakeTheRenameAway(string? name)
    {
        var channel = AddChannel("Site name");
        channel.CustomName = "Old custom name";
        await _context.SaveChangesAsync();

        var shown = await Rename().RenameChannelAsync(channel.Id, name);

        shown.Should().Be("Site name");
        await using var check = _factory.CreateDbContext();
        (await check.Channels.SingleAsync()).CustomName.Should().BeNull();
    }

    [Fact]
    public async Task RenamePlaylist_ShouldKeepTheNameOnTheSite()
    {
        var playlist = new Playlist { Url = "https://youtube.com/playlist?list=PL1", Name = "Uploads", CreatedAt = DateTime.UtcNow };
        _context.Playlists.Add(playlist);
        await _context.SaveChangesAsync();

        var shown = await Rename().RenamePlaylistAsync(playlist.Id, "Lectures");

        shown.Should().Be("Lectures");
        await using var check = _factory.CreateDbContext();
        var saved = await check.Playlists.SingleAsync();
        saved.Name.Should().Be("Uploads");
        saved.DisplayName.Should().Be("Lectures");
        saved.IsRenamed.Should().BeTrue();
    }

    [Fact]
    public async Task Rename_TooLongOrGone_ShouldBeRefused()
    {
        var channel = AddChannel("Site name");
        await _context.SaveChangesAsync();

        var tooLong = () => Rename().RenameChannelAsync(channel.Id, new string('a', LibraryRename.MaxNameLength + 1));
        var gone = () => Rename().RenamePlaylistAsync(999, "Name");

        await tooLong.Should().ThrowAsync<RenameRefusedException>().WithMessage("*too long*");
        await gone.Should().ThrowAsync<RenameRefusedException>();
    }

    // ===== Video titles =====

    [Fact]
    public async Task RenameVideo_ShouldKeepTheTitleOnTheSite_AndSearchShouldFindTheNewTitle()
    {
        await new LibraryIndexSetup(_context).RunAsync();
        var video = AddVideo("Original upload title", null);
        await _context.SaveChangesAsync();

        var result = await Rename().RenameVideoAsync(video.Id, "Zebra lecture", renameFile: false);

        result.Title.Should().Be("Zebra lecture");
        result.FilesRenamed.Should().Be(0);
        await using var check = _factory.CreateDbContext();
        var saved = await check.Videos.SingleAsync();
        saved.Title.Should().Be("Zebra lecture");
        saved.OriginalTitle.Should().Be("Original upload title");
        saved.TitleOnSiteText.Should().Be("Title on the site: Original upload title");
        (await MatchAsync("zebra")).Should().Equal(video.Id);
        (await MatchAsync("upload")).Should().BeEmpty("the search index follows the title shown");
    }

    [Fact]
    public async Task RenamedVideo_ShouldKeepItsTitleWhenTheSiteTitleIsStoredAgain()
    {
        var video = AddVideo("Site title", null);
        await _context.SaveChangesAsync();
        await Rename().RenameVideoAsync(video.Id, "My title", renameFile: false);

        await using var check = _factory.CreateDbContext();
        var saved = await check.Videos.SingleAsync();
        saved.SetTitleFromSite("Site title, edited");

        saved.Title.Should().Be("My title");
        saved.OriginalTitle.Should().Be("Site title, edited");
    }

    [Fact]
    public void SetTitleFromSite_ShouldChangeTheTitleOfAVideoThatWasNotRenamed()
    {
        var video = new Video { Url = "https://youtu.be/a", Title = "Old" };

        video.SetTitleFromSite("New");
        video.SetTitleFromSite("  ");

        video.Title.Should().Be("New");
        video.OriginalTitle.Should().BeNull();
    }

    [Fact]
    public async Task RenameVideo_BlankTitle_ShouldGiveBackTheTitleOnTheSite()
    {
        var video = AddVideo("Site title", null);
        await _context.SaveChangesAsync();
        await Rename().RenameVideoAsync(video.Id, "My title", renameFile: false);

        var result = await Rename().RenameVideoAsync(video.Id, " ", renameFile: false);

        result.Title.Should().Be("Site title");
        await using var check = _factory.CreateDbContext();
        var saved = await check.Videos.SingleAsync();
        saved.OriginalTitle.Should().BeNull();
        saved.IsRenamed.Should().BeFalse();
    }

    [Fact]
    public async Task RenameVideo_BlankTitleOfAVideoNeverRenamed_ShouldBeRefused()
    {
        var video = AddVideo("Site title", null);
        await _context.SaveChangesAsync();

        var act = () => Rename().RenameVideoAsync(video.Id, "", renameFile: false);

        await act.Should().ThrowAsync<RenameRefusedException>().WithMessage("Type a title.");
    }

    // ===== Video files =====

    [Fact]
    public async Task RenameVideoFile_ShouldRenameTheFileAndTheFilesThatGoWithIt()
    {
        var media = Write("Old talk.mp4");
        var thumbnail = Write(Path.Combine(".thumbs", "Old talk.jpg"));
        var info = Write("Old talk.info.json");
        var subtitle = Write("Old talk.en.vtt");
        var unrecordedSubtitle = Write("Old talk.ar.srt");
        var other = Write("Old talk 2.mp4");
        var video = AddVideo("Old talk", media);
        video.ThumbnailFilePath = thumbnail;
        video.ThumbnailUrl = thumbnail;
        video.InfoJsonPath = info;
        video.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "en", Format = "vtt", FilePath = subtitle });
        await _context.SaveChangesAsync();

        var result = await Rename().RenameVideoAsync(video.Id, "New talk", renameFile: true);

        result.FilesRenamed.Should().Be(5);
        result.FilePath.Should().Be(Path.Combine(_folder, "New talk.mp4"));
        File.Exists(Path.Combine(_folder, "New talk.mp4")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, ".thumbs", "New talk.jpg")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "New talk.info.json")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "New talk.en.vtt")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "New talk.ar.srt")).Should().BeTrue();
        File.Exists(unrecordedSubtitle).Should().BeFalse();
        File.Exists(other).Should().BeTrue("a file of another video is never touched");

        await using var check = _factory.CreateDbContext();
        var saved = await check.Videos.Include(v => v.SubtitleFiles).SingleAsync();
        saved.Title.Should().Be("New talk");
        saved.FilePath.Should().Be(Path.Combine(_folder, "New talk.mp4"));
        saved.ThumbnailFilePath.Should().Be(Path.Combine(_folder, ".thumbs", "New talk.jpg"));
        saved.ThumbnailUrl.Should().Be(saved.ThumbnailFilePath);
        saved.InfoJsonPath.Should().Be(Path.Combine(_folder, "New talk.info.json"));
        saved.SubtitleFiles.Single().FilePath.Should().Be(Path.Combine(_folder, "New talk.en.vtt"));
    }

    [Fact]
    public async Task RenameVideoFile_ShouldNotMoveAPictureKeptElsewhere_ThatOnlyItsAddressNames()
    {
        var media = Write("Old talk.mp4");
        var picture = Write(Path.Combine("shared pictures", "Old talk.jpg"));
        var video = AddVideo("Old talk", media);
        video.ThumbnailUrl = picture;
        await _context.SaveChangesAsync();

        await Rename().RenameVideoAsync(video.Id, "New talk", renameFile: true);

        File.Exists(picture).Should().BeTrue("another video can use it");
        await using var check = _factory.CreateDbContext();
        (await check.Videos.SingleAsync()).ThumbnailUrl.Should().Be(picture);
    }

    [Fact]
    public async Task RenameVideoFile_ShouldRenameItsDubbedAudioAndSubtitlesInEveryLanguage()
    {
        var media = Write("Old talk.mp4");
        var files = new[] { "Old talk.es.m4a", "Old talk.en-US.webm", "Old talk.ar.vtt", "Old talk.zh-Hans.srt", Path.Combine(".subs", "Old talk.fr.vtt") }
            .Select(Write).ToList();
        var video = AddVideo("Old talk", media);
        await _context.SaveChangesAsync();

        var result = await Rename().RenameVideoAsync(video.Id, "New talk", renameFile: true);

        result.FilesRenamed.Should().Be(6);
        files.Should().OnlyContain(f => !File.Exists(f));
        foreach (var name in new[] { "New talk.es.m4a", "New talk.en-US.webm", "New talk.ar.vtt", "New talk.zh-Hans.srt", Path.Combine(".subs", "New talk.fr.vtt") })
            File.Exists(Path.Combine(_folder, name)).Should().BeTrue(name);
    }

    [Fact]
    public async Task RenameVideoFile_WhenAFileOfTheNewNameIsThere_ShouldChangeNothing()
    {
        var media = Write("Old.mp4");
        var subtitle = Write("Old.en.vtt");
        var taken = Write("New.en.vtt");
        var video = AddVideo("Old", media);
        await _context.SaveChangesAsync();

        var act = () => Rename().RenameVideoAsync(video.Id, "New", renameFile: true);

        await act.Should().ThrowAsync<RenameRefusedException>().WithMessage("*New.en.vtt*already there*");
        File.Exists(media).Should().BeTrue();
        File.Exists(subtitle).Should().BeTrue();
        File.ReadAllText(taken).Should().Be("New.en.vtt", "an existing file is never replaced");
        File.Exists(Path.Combine(_folder, "New.mp4")).Should().BeFalse();
        await using var check = _factory.CreateDbContext();
        var saved = await check.Videos.SingleAsync();
        saved.Title.Should().Be("Old");
        saved.FilePath.Should().Be(media);
    }

    [Theory]
    [InlineData("What? Why")]
    [InlineData("A/B")]
    [InlineData("A\\B")]
    [InlineData("Say \"hi\"")]
    [InlineData("Ends with a dot.")]
    [InlineData("CON")]
    public async Task RenameVideoFile_WithANameNoFileCanHave_ShouldChangeNothing(string title)
    {
        var media = Write("Old.mp4");
        var video = AddVideo("Old", media);
        await _context.SaveChangesAsync();

        var act = () => Rename().RenameVideoAsync(video.Id, title, renameFile: true);

        await act.Should().ThrowAsync<RenameRefusedException>();
        File.Exists(media).Should().BeTrue();
        await using var check = _factory.CreateDbContext();
        (await check.Videos.SingleAsync()).Title.Should().Be("Old");
    }

    [Fact]
    public async Task RenameVideo_WithANameNoFileCanHave_ShouldStillRenameTheTitleOnly()
    {
        var media = Write("Old.mp4");
        var video = AddVideo("Old", media);
        await _context.SaveChangesAsync();

        var result = await Rename().RenameVideoAsync(video.Id, "What? Why", renameFile: false);

        result.Title.Should().Be("What? Why");
        result.FilePath.Should().Be(media);
        File.Exists(media).Should().BeTrue();
    }

    [Fact]
    public async Task RenameVideoFile_WithoutAFileOnDisk_ShouldBeRefused()
    {
        var video = AddVideo("Old", Path.Combine(_folder, "gone.mp4"));
        await _context.SaveChangesAsync();

        var act = () => Rename().RenameVideoAsync(video.Id, "New", renameFile: true);

        await act.Should().ThrowAsync<RenameRefusedException>().WithMessage("*no file on disk*");
        await using var check = _factory.CreateDbContext();
        (await check.Videos.SingleAsync()).Title.Should().Be("Old");
    }

    [Fact]
    public async Task RenameVideoFile_ToTheSameName_ShouldOnlyChangeTheTitle()
    {
        var media = Write("Talk [abc123].mp4");
        var video = AddVideo("Talk", media);
        await _context.SaveChangesAsync();

        var result = await Rename().RenameVideoAsync(video.Id, "Talk [abc123]", renameFile: true);

        result.FilesRenamed.Should().Be(0);
        File.Exists(media).Should().BeTrue();
    }

    [Theory]
    [InlineData("Good name", true)]
    [InlineData("Ünïcode – ok (2024) [id]", true)]
    [InlineData("", false)]
    [InlineData(" starts with a space", false)]
    [InlineData("a:b", false)]
    [InlineData("a*b", false)]
    [InlineData("a<b>", false)]
    [InlineData("a|b", false)]
    [InlineData("tab\there", false)]
    [InlineData("nul.txt", false)]
    [InlineData("LPT1", false)]
    [InlineData("..", false)]
    public void FileNameProblem_ShouldOnlyAcceptNamesEverySystemAllows(string name, bool ok)
    {
        (LibraryRename.FileNameProblem(name) == null).Should().Be(ok);
    }

    // ===== Helpers =====

    private LibraryRename Rename() => new(_factory, new Mock<ILoggerService>().Object);

    private Channel AddChannel(string name)
    {
        var channel = new Channel { Url = $"https://youtube.com/@{Guid.NewGuid():N}", Name = name, CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(channel);
        return channel;
    }

    private Video AddVideo(string title, string? path)
    {
        var video = new Video { Url = $"https://youtu.be/{Guid.NewGuid():N}", Title = title, FilePath = path, CreatedAt = DateTime.UtcNow };
        _context.Videos.Add(video);
        return video;
    }

    /// <summary>Writes a small file in the test folder, holding its own name, and returns its path.</summary>
    private string Write(string relativePath)
    {
        var path = Path.Combine(_folder, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Path.GetFileName(path));
        return path;
    }

    private async Task<List<int>> MatchAsync(string match)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "SELECT rowid FROM videos_fts WHERE videos_fts MATCH $match ORDER BY rowid";
        command.Parameters.AddWithValue("$match", match);
        await using var reader = await command.ExecuteReaderAsync();
        var ids = new List<int>();
        while (await reader.ReadAsync())
            ids.Add(reader.GetInt32(0));
        return ids;
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
