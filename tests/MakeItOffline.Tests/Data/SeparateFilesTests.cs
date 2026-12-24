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
using MakeItOffline.Tests.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using YoutubeDLSharp.Options;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Files saved with a video under a name or in a folder of their own: no name leads to them, so the library records them
/// and everything that moves, renames, deletes or lists a video's files includes them.
/// </summary>
public sealed class SeparateFilesTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"separate-{Guid.NewGuid():N}");
    private readonly string _downloads;
    private readonly string _art;
    private readonly ILoggerService _logger = Mock.Of<ILoggerService>();

    public SeparateFilesTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _downloads = Path.Combine(_root, "Downloads");
        _art = Path.Combine(_root, "Art");
        Directory.CreateDirectory(_downloads);
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static string Write(params string[] parts)
    {
        var path = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Path.GetFileName(path));
        return path;
    }

    private async Task<Video> AddAsync(string file, string[] reported, Action<Video>? change = null)
    {
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={Guid.NewGuid():N}",
            Title = Path.GetFileNameWithoutExtension(file),
            FilePath = file,
            Status = DownloadStatus.Complete,
            DownloadedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        SeparateFiles.Record(video, file, reported);
        change?.Invoke(video);
        await using var context = _factory.CreateDbContext();
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video;
    }

    private Video Read(int id)
    {
        using var context = _factory.CreateDbContext();
        return context.Videos.Include(v => v.SubtitleFiles).Single(v => v.Id == id);
    }

    /// <summary>A video with a thumbnail in a shared folder, and an info file and subtitles in the channel's folder.</summary>
    private async Task<(Video Video, string Thumbnail, string Info, string Subtitle)> SeedAsync()
    {
        var file = Write(_downloads, "Speaker", "Talk.mp4");
        var thumbnail = Write(_art, "abc123.jpg");
        var info = Write(_downloads, "Speaker", "meta", "abc123.info.json");
        var subtitle = Write(_downloads, "Speaker", "abc123.en.vtt");
        return (await AddAsync(file, [thumbnail, info, subtitle]), thumbnail, info, subtitle);
    }

    [Fact]
    public async Task Record_KeepsOnlyExistingCompanionFilesThatNoNameLeadsTo()
    {
        var byName = Write(_downloads, "Speaker", "Talk.description");
        var part = Write(_downloads, "Speaker", "abc123.mp4.part");
        var (video, thumbnail, info, subtitle) = await SeedAsync();
        var read = Read(video.Id);

        SeparateFiles.Record(read, read.FilePath!, [byName, part, Path.Combine(_art, "gone.jpg"), Write(_art, "other.mp4")]);

        SeparateFiles.Read(read.SeparateFiles).Should().Equal(thumbnail, info, subtitle);
        read.ThumbnailFilePath.Should().Be(thumbnail);
        read.InfoJsonPath.Should().Be(info);
        read.SubtitleFiles.Should().ContainSingle().Which.LanguageCode.Should().Be("en");
        MisplacedVideoMover.CompanionFiles(read).Should().BeEquivalentTo([byName, thumbnail, info, subtitle]);
    }

    [Fact]
    public async Task Record_KeepsTheFilesOfADriveThatIsNotConnected_AndForgetsDeletedOnes()
    {
        var (video, thumbnail, info, subtitle) = await SeedAsync();
        Directory.Move(_art, _art + " away");
        File.Delete(info);
        var added = Write(_downloads, "Speaker", "abc123.description");

        SeparateFiles.Record(video, video.FilePath!, [added]);

        SeparateFiles.Read(video.SeparateFiles).Should().Equal(thumbnail, subtitle, added);
    }

    [Fact]
    public async Task AFileOfAnotherVideoThatLooksNamedAfterThisOne_IsNotTakenAlong()
    {
        var other = Write(_downloads, "Talk.b1.jpg");
        var own = Write(_downloads, "Talk.jpg");
        var second = await AddAsync(Write(_downloads, "Second.mp4"), [other]);
        var video = await AddAsync(Write(_downloads, "Talk.mp4"), []);
        await using (var context = _factory.CreateDbContext())
        {
            context.Folders.Add(new Folder { Name = "Music" });
            await context.SaveChangesAsync();
        }

        await new LibraryRename(_factory, _logger).RenameVideoAsync(video.Id, "Lecture", renameFile: true);
        File.Exists(other).Should().BeTrue("a rename leaves it");
        File.Exists(own).Should().BeFalse();
        await new LibraryRename(_factory, _logger).RenameVideoAsync(video.Id, "Talk", renameFile: true);

        (await new LibraryFolderFiles(_factory, () => _downloads, _logger).MoveAsync([video.Id], 1)).Moved.Should().Be(1);
        File.Exists(other).Should().BeTrue("a move to a library folder leaves it");
        File.Exists(Path.Combine(_downloads, "Music", "Talk.jpg")).Should().BeTrue();
        Read(second.Id).ThumbnailFilePath.Should().Be(other);
    }

    [Fact]
    public async Task MovingAMisplacedVideo_LeavesAFileOfAnotherVideo()
    {
        var other = Write(_downloads, "Talk.b1.jpg");
        await AddAsync(Write(_downloads, "Second.mp4"), [other]);
        var video = await AddAsync(Write(_downloads, "Talk.mp4"), []);
        var target = Path.Combine(_root, "Library", "Speaker");
        Directory.CreateDirectory(target);

        (await new MisplacedVideoMover(_factory, _logger).MoveAsync(
            [new MisplacedVideo(video.Id, "Talk", 0, "Speaker", video.FilePath!, target)], _downloads)).Skipped.Should().BeEmpty();

        File.Exists(Path.Combine(target, "Talk.mp4")).Should().BeTrue();
        File.Exists(other).Should().BeTrue();
    }

    [Fact]
    public async Task MovingToALibraryFolder_TakesTheFilesInTheVideosFolder_AndLeavesTheSharedPlace()
    {
        var (video, thumbnail, _, _) = await SeedAsync();
        await using (var context = _factory.CreateDbContext())
        {
            context.Folders.Add(new Folder { Name = "Music" });
            await context.SaveChangesAsync();
        }

        (await new LibraryFolderFiles(_factory, () => _downloads, _logger).MoveAsync([video.Id], 1)).Problems.Should().BeEmpty();

        var read = Read(video.Id);
        var target = Path.Combine(_downloads, "Music");
        read.InfoJsonPath.Should().Be(Path.Combine(target, "meta", "abc123.info.json"));
        read.ThumbnailFilePath.Should().Be(thumbnail);
        read.SubtitleFiles.Single().FilePath.Should().Be(Path.Combine(target, "abc123.en.vtt"));
        SeparateFiles.Read(read.SeparateFiles).Should().Equal(thumbnail, read.InfoJsonPath, read.SubtitleFiles.Single().FilePath)
            .And.OnlyContain(f => File.Exists(f));
    }

    [Fact]
    public async Task MovingAMisplacedVideo_TakesItsFiles()
    {
        var (video, thumbnail, _, _) = await SeedAsync();
        var target = Path.Combine(_root, "Library", "Speaker");
        Directory.CreateDirectory(target);

        var result = await new MisplacedVideoMover(_factory, _logger).MoveAsync(
            [new MisplacedVideo(video.Id, "Talk", 0, "Speaker", video.FilePath!, target)], _downloads);

        result.Skipped.Should().BeEmpty();
        SeparateFiles.Read(Read(video.Id).SeparateFiles).Should()
            .Equal(thumbnail, Path.Combine(target, "meta", "abc123.info.json"), Path.Combine(target, "abc123.en.vtt"))
            .And.OnlyContain(f => File.Exists(f));
    }

    [Fact]
    public async Task ASeparateFile_IsNotALeftoverOfAVideoWithThatName()
    {
        var kept = Write(_downloads, "art", "Talk.jpg");
        await AddAsync(Write(_root, "Library", "Talk.mp4"), [kept]);

        (await new MisplacedVideoMover(_factory, _logger).FindLeftoversAsync(_downloads)).Should().BeEmpty();
    }

    [Fact]
    public async Task Renaming_RenamesOnlyFilesNamedAfterTheVideo()
    {
        var file = Write(_downloads, "Talk.mp4");
        var thumbnail = Write(_art, "Talk.jpg");
        var info = Write(_art, "Talking heads.info.json");
        var video = await AddAsync(file, [thumbnail, info]);

        await new LibraryRename(_factory, _logger).RenameVideoAsync(video.Id, "Lecture", renameFile: true);

        var read = Read(video.Id);
        read.ThumbnailFilePath.Should().Be(Path.Combine(_art, "Lecture.jpg"));
        SeparateFiles.Read(read.SeparateFiles).Should().Equal(read.ThumbnailFilePath, info).And.OnlyContain(f => File.Exists(f));
    }

    [Fact]
    public async Task ChannelFolderRename_FollowsEveryRecordedPath()
    {
        var (video, thumbnail, _, _) = await SeedAsync();
        await using (var context = _factory.CreateDbContext())
        {
            var channel = new Channel { Url = "https://www.youtube.com/@speaker", Name = "Speaker", CreatedAt = DateTime.UtcNow, DownloadFolder = Path.Combine(_downloads, "Speaker") };
            context.Channels.Add(channel);
            (await context.Videos.FindAsync(video.Id))!.Channel = channel;
            await context.SaveChangesAsync();
        }

        await new LibraryRename(_factory, _logger).RenameChannelAsync(1, "Orator", new FolderRenameRequest(_downloads, RunningWork.None));

        SeparateFiles.Read(Read(video.Id).SeparateFiles).Should().Equal(thumbnail,
                Path.Combine(_downloads, "Orator", "meta", "abc123.info.json"), Path.Combine(_downloads, "Orator", "abc123.en.vtt"))
            .And.OnlyContain(f => File.Exists(f));
    }

    [Fact]
    public async Task AFileTwoVideosHave_StaysWhenOneIsMovedRenamedOrRemoved()
    {
        var cover = Write(_downloads, "Talk cover.jpg");
        var one = await AddAsync(Write(_downloads, "Talk.mp4"), [cover]);
        var two = await AddAsync(Write(_downloads, "Other.mp4"), [cover]);
        await using (var context = _factory.CreateDbContext())
        {
            context.Folders.Add(new Folder { Name = "Music" });
            await context.SaveChangesAsync();
        }

        await new LibraryRename(_factory, _logger).RenameVideoAsync(one.Id, "Lecture", renameFile: true);
        File.Exists(cover).Should().BeTrue();
        (await new LibraryFolderFiles(_factory, () => _downloads, _logger).MoveAsync([one.Id], 1)).Moved.Should().Be(1);
        File.Exists(cover).Should().BeTrue();
        await new LibraryVideoRemover(_factory, new FakeTrash(), _logger, () => _downloads).RemoveAsync([one.Id], deleteFiles: true);
        File.Exists(cover).Should().BeTrue();
        await new LibraryVideoRemover(_factory, new FakeTrash(), _logger, () => _downloads).RemoveAsync([two.Id], deleteFiles: true);
        File.Exists(cover).Should().BeFalse();
    }

    [Fact]
    public async Task RemovingWithFiles_DeletesThem_ButNeverAPathOfAnotherKind()
    {
        var (video, thumbnail, info, subtitle) = await SeedAsync();
        var document = Write(_root, "letter.docx");
        await using (var context = _factory.CreateDbContext())
        {
            var row = (await context.Videos.FindAsync(video.Id))!;
            row.SeparateFiles += "\n" + document;
            // Only the separate list leads to these
            row.ThumbnailFilePath = row.InfoJsonPath = null;
            context.SubtitleFiles.RemoveRange(context.SubtitleFiles);
            await context.SaveChangesAsync();
        }

        var remover = new LibraryVideoRemover(_factory, new FakeTrash(), _logger, () => _downloads);
        (await remover.PlanAsync([video.Id])).FileCount.Should().Be(4);
        await remover.RemoveAsync([video.Id], deleteFiles: true);

        new[] { video.FilePath!, thumbnail, info, subtitle }.Should().OnlyContain(f => !File.Exists(f));
        File.Exists(document).Should().BeTrue();
    }

    [Fact]
    public async Task AutoDelete_DeletesThemAndForgetsThem()
    {
        var (video, thumbnail, info, subtitle) = await SeedAsync();
        await using (var context = _factory.CreateDbContext())
        {
            var row = (await context.Videos.FindAsync(video.Id))!;
            row.DownloadedAt = DateTime.UtcNow.AddDays(-60);
            row.Channel = new Channel { Url = "https://www.youtube.com/@old", Name = "Old", AutoDelete = true, CreatedAt = DateTime.UtcNow };
            await context.SaveChangesAsync();
        }

        var settings = new AppSettings { AutoDeleteOlderThanDays = 30, AutoDeleteEnabled = true };
        (await new AutoDeleteService(_factory, () => settings, () => DateTime.UtcNow).DeleteAsync()).Deleted.Should().Be(1);

        new[] { thumbnail, info, subtitle }.Should().OnlyContain(f => !File.Exists(f));
        Read(video.Id).SeparateFiles.Should().BeNull();
    }

    [Fact]
    public async Task AutoDelete_KeepsAFileAnotherVideoHas()
    {
        var cover = Write(_art, "cover.jpg");
        var old = await AddAsync(Write(_downloads, "Old.mp4"), [cover], v =>
        {
            v.DownloadedAt = DateTime.UtcNow.AddDays(-60);
            v.Channel = new Channel { Url = "https://www.youtube.com/@old", Name = "Old", AutoDelete = true, CreatedAt = DateTime.UtcNow };
        });
        // Only the list of separate files leads from the other video to it
        await AddAsync(Write(_downloads, "Kept.mp4"), [cover], v => v.ThumbnailFilePath = null);

        var settings = new AppSettings { AutoDeleteOlderThanDays = 30, AutoDeleteEnabled = true };
        (await new AutoDeleteService(_factory, () => settings, () => DateTime.UtcNow).DeleteAsync()).Deleted.Should().Be(1);

        File.Exists(old.FilePath).Should().BeFalse();
        File.Exists(cover).Should().BeTrue();
    }

    [Fact]
    public async Task TidyFiles_LeavesAFileSeveralVideosHave()
    {
        var cover = Write(_downloads, "cover.jpg");
        var own = Write(_downloads, "abc123.jpg");
        await AddAsync(Write(_downloads, "One.mp4"), [cover, own], v => v.ThumbnailFilePath = null);
        await AddAsync(Write(_downloads, "Two.mp4"), [cover], v => v.ThumbnailFilePath = null);
        var tidy = new LibraryTidyService(_factory, () => _downloads, null, null, new FakeTrash(), _logger);

        var plan = await tidy.ScanAsync(new TidyOptions { Thumbnails = TidyFileAction.Delete });

        plan.Items.Where(i => i.IsChange).Select(i => i.Path).Should().Equal(own);
    }

    [Fact]
    public async Task OrphanCleanUp_LeavesThem()
    {
        var file = Write(_downloads, "Talk.mp4");
        var thumbnail = Write(_downloads, "abc123.jpg");
        var clip = Write(_downloads, "abc123.webm");
        await AddAsync(file, [thumbnail], v =>
        {
            v.ThumbnailFilePath = null;
            v.SeparateFiles = thumbnail + "\n" + clip;
        });

        await new StorageService(new VideoRepository(_factory), new AppSettings { DownloadFolder = _downloads }, _logger).CleanupOrphanedFilesAsync();

        File.Exists(thumbnail).Should().BeTrue();
        File.Exists(clip).Should().BeTrue();
    }

    [Fact]
    public async Task TidyFiles_FindsThemAndFollowsThem()
    {
        var file = Write(_downloads, "Speaker", "Talk.mp4");
        var thumbnail = Write(_downloads, "Speaker", "abc123.jpg");
        var info = Write(_downloads, "Speaker", "abc123.info.json");
        var video = await AddAsync(file, [thumbnail, info]);
        var tidy = new LibraryTidyService(_factory, () => _downloads, null, null, new FakeTrash(), _logger);

        var plan = await tidy.ScanAsync(new TidyOptions { Thumbnails = TidyFileAction.MoveToSubFolder, InfoFiles = TidyFileAction.Delete });
        plan.Items.Select(i => i.Path).Should().BeEquivalentTo([thumbnail, info]);
        (await tidy.ApplyAsync(plan.Items)).Problems.Should().BeEmpty();

        var read = Read(video.Id);
        SeparateFiles.Read(read.SeparateFiles).Should().Equal(Path.Combine(_downloads, "Speaker", ".thumbs", "abc123.jpg"));
        read.ThumbnailFilePath.Should().Be(read.SeparateFiles);
        read.InfoJsonPath.Should().BeNull();
    }

    [Fact]
    public async Task DeleteAfterDownload_AlsoHoldsInAFolderOfItsOwn_AndTheSubFolderDoesNotReplaceIt()
    {
        var (video, thumbnail, info, _) = await SeedAsync();
        var settings = new DownloadSettings { ThumbnailPlacement = CompanionPlacement.DeleteAfterDownload, InfoJsonPlacement = CompanionPlacement.SubFolder };

        CompanionFilePlacer.Arrange(video, video.FilePath!, MisplacedVideoMover.CompanionFiles(video), settings, _logger);

        File.Exists(thumbnail).Should().BeFalse();
        video.ThumbnailFilePath.Should().BeNull();
        File.Exists(info).Should().BeTrue();
        SeparateFiles.Read(video.SeparateFiles).Should().NotContain(thumbnail).And.Contain(info);
    }

    [Fact]
    public async Task PlayerAndDetails_OfferTheSubtitlesAndTheLanguageOfTheInfoFile()
    {
        var (video, _, info, subtitle) = await SeedAsync();
        File.WriteAllText(info, "{\"language\":\"ar\"}");
        var separate = SeparateFiles.Read(video.SeparateFiles);

        VideoPlayerService.FindSubtitleFiles(video.FilePath!, separate).Should().Equal(subtitle);
        PlayerTrackLabels.Read(video.FilePath!, [], separate).MainLanguage.Should().Be("Arabic");
        VideoInfoDialogViewModel.ReadAudioAndSubtitleFiles(video.FilePath, video).Should().ContainSingle().Which.Language.Should().Be("English");
    }

    [Fact]
    public async Task MetadataRefresh_ReplacesThemWhereTheyAre()
    {
        var (video, _, info, _) = await SeedAsync();
        var webp = Write(_art, "100% abc.webp");
        SeparateFiles.Record(video, video.FilePath!, [webp]);
        var options = new OptionSet();

        MetadataRefreshService.ReplaceSeparateFiles(options, video).Should().Contain([Path.Combine(_art, "100% abc.jpg"), info]);

        options.ToString().Should().Contain("thumbnail:" + Path.Combine(_art, "100%% abc.%(ext)s"))
            .And.Contain("infojson:" + info.Replace(".info.json", ".%(ext)s")).And.NotContain("abc123.jpg");
        MetadataRefreshService.ReplaceSeparateFiles(new OptionSet(), new Video { Url = "x", Title = "x" }).Should().BeEmpty();
    }

    [Fact]
    public void ReportedLines_NameTheFilesWhereTheyEndedUp()
    {
        var output = new DownloadOutput(new TerminalInstance());
        var info = Path.Combine(_root, "معلومات", "a to b.info.json");
        output.Report($"[info] Writing video metadata as JSON to: {info}");
        output.Report($"[info] Writing video thumbnail 0 to: {Path.Combine(_downloads, "Talk.webp")}");
        output.Report($"[MoveFiles] Moving file \"{Path.Combine(_downloads, "Talk.jpg")}\" to \"{Path.Combine(_art, "abc.jpg")}\"");
        output.Report("[info] Writing video description to: relative.description");
        output.Report("[download] Destination: " + Path.Combine(_downloads, "Talk.mp4"));

        output.SideFiles().Should().Equal(info, Path.Combine(_downloads, "Talk.webp"), Path.Combine(_art, "abc.jpg"));
    }

    [Fact]
    public void LegacyDataFolders_AreMappedInEveryLine()
    {
        var old = Path.Combine(AppPaths.RoamingDataFolder.Replace("Jo3ba", "Make-It-Offline"), "a.jpg");
        var other = Path.Combine(_art, "b.jpg");
        SeparateFiles.Map(old + "\n" + other, path => AppPaths.MapLegacy(path)).Should().Be(AppPaths.MapLegacy(old) + "\n" + other);
    }

    [Fact]
    public async Task LegacyDataFolders_AreMappedWhenAVideoIsRead_AndKeptAsStored()
    {
        var old = Path.Combine(AppPaths.RoamingDataFolder.Replace("Jo3ba", "Make-It-Offline"), "a.jpg");
        var other = Path.Combine(_art, "b.jpg");
        var video = await AddAsync(Write(_downloads, "Talk.mp4"), [], v => v.SeparateFiles = old + "\n" + other);

        AppPaths.MapLegacy(old).Should().NotBe(old);
        Read(video.Id).SeparateFiles.Should().Be(AppPaths.MapLegacy(old) + "\n" + other);
        await using var command = _connection.CreateCommand();
        command.CommandText = "SELECT SeparateFiles FROM Videos";
        (await command.ExecuteScalarAsync()).Should().Be(old + "\n" + other);
    }
}
