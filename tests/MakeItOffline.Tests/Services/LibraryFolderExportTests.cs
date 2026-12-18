using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Export folder… (SU18): one library folder on its own, in the usual export format, imported back into another
/// library with Import Data.
/// </summary>
public sealed class LibraryFolderExportTests : IDisposable
{
    private sealed class Library : IDisposable
    {
        private readonly SqliteConnection _connection;

        public Library()
        {
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
            using (var context = new MakeItOfflineDbContext(options))
                context.Database.EnsureCreated();
            Factory = new TestDbContextFactory(options);
            Service = new LibraryExportService(new VideoRepository(Factory), new ChannelRepository(Factory), new PlaylistRepository(Factory),
                new TagRepository(Factory), new CollectionRepository(Factory), new ProfileRepository(Factory), new AppSettings(),
                Mock.Of<ILoggerService>(), Factory);
        }

        public TestDbContextFactory Factory { get; }

        public LibraryExportService Service { get; }

        public MakeItOfflineDbContext Open() => Factory.CreateDbContext();

        public void Dispose() => _connection.Dispose();
    }

    private readonly Library _source = new();
    private readonly Library _target = new();
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"jo3ba-folder-export-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
        File.Delete(_file);
    }

    /// <summary>
    /// "Talks" with a subfolder "2024", a channel and a playlist in it and a video filed in the subfolder; a video in
    /// "Talks" of a channel outside it; and "Music" with its own channel and video, which must stay out.
    /// </summary>
    private async Task<int> SeedAsync()
    {
        await using var context = _source.Open();
        var talks = new Folder { Name = "Talks" };
        var year = new Folder { Name = "2024", ParentFolder = talks };
        var music = new Folder { Name = "Music" };
        context.Folders.AddRange(talks, year, music);
        await context.SaveChangesAsync();

        var speaker = new Channel { Url = "https://www.youtube.com/@speaker", Name = "Speaker", LibraryFolderId = talks.Id, DownloadFolder = "D:/Library/Speaker", IsSubscribed = true, CreatedAt = DateTime.UtcNow };
        var guest = new Channel { Url = "https://www.youtube.com/@guest", Name = "Guest", LibraryFolderId = music.Id, CreatedAt = DateTime.UtcNow };
        var band = new Channel { Url = "https://www.youtube.com/@band", Name = "Band", LibraryFolderId = music.Id, CreatedAt = DateTime.UtcNow };
        var lectures = new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures", LibraryFolderId = year.Id, CreatedAt = DateTime.UtcNow };
        var tag = new Tag { Name = "Keynote" };
        var other = new Tag { Name = "Live" };
        var speakerTalk = new Video { Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa", Title = "Speaker talk", Channel = speaker, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        speakerTalk.Tags.Add(tag);
        var lecture = new Video { Url = "https://www.youtube.com/watch?v=bbbbbbbbbbb", Title = "Lecture", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        var filed = new Video { Url = "https://www.youtube.com/watch?v=ccccccccccc", Title = "Guest talk", Channel = guest, FolderId = year.Id, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        var song = new Video { Url = "https://www.youtube.com/watch?v=ddddddddddd", Title = "Song", Channel = band, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        song.Tags.Add(other);
        context.AddRange(speaker, guest, band, lectures, speakerTalk, lecture, filed, song);
        context.PlaylistVideos.Add(new PlaylistVideo { Playlist = lectures, Video = lecture, Position = 1 });
        context.Collections.Add(new Collection { Name = "Favourites", Videos = { speakerTalk, song } });
        context.DownloadRules.Add(new DownloadRule { Name = "Rule", ConditionsJson = "[]", ActionsJson = "{}" });
        await context.SaveChangesAsync();
        return talks.Id;
    }

    [Fact]
    public async Task ExportFolder_ShouldHoldTheFolderAndWhatItShowsOnly()
    {
        var talksId = await SeedAsync();

        LibraryExport export;
        await using (var stream = new MemoryStream())
            export = await _source.Service.ExportFolderToStreamAsync(talksId, stream);

        export.Metadata.Version.Should().Be(LibraryExportService.CurrentVersion);
        export.Metadata.Description.Should().Be("Library folder: Talks");
        export.Folders.Select(f => f.Path).Should().BeEquivalentTo("Talks", "Talks/2024");
        export.Videos.Select(v => v.Title).Should().BeEquivalentTo("Speaker talk", "Lecture", "Guest talk");
        export.Channels.Select(c => c.Name).Should().BeEquivalentTo("Speaker", "Guest");
        export.Channels.Single(c => c.Name == "Guest").LibraryFolderPath.Should().BeNull("it is only here as the channel of a video");
        export.Playlists.Select(p => p.Name).Should().Equal("Lectures");
        export.Tags.Select(t => t.Name).Should().Equal("Keynote");
        export.Collections.Single().VideoUrls.Should().Equal("https://www.youtube.com/watch?v=aaaaaaaaaaa");
        export.DownloadRules.Should().BeEmpty();
        export.ScheduledDownloads.Should().BeEmpty();
        export.Settings.Should().BeNull();
        export.Metadata.VideoCount.Should().Be(3);
        export.Metadata.ChannelCount.Should().Be(2);
        export.Metadata.FolderCount.Should().Be(2);
    }

    [Fact]
    public async Task ExportFolder_ShouldRoundTripThroughImportData()
    {
        var talksId = await SeedAsync();

        var (success, message) = await DataTransferViewModel.ExportFolderAsync(_source.Service, talksId, "Talks", _file);
        success.Should().BeTrue(message);
        message.Should().Contain("Talks").And.Contain(_file);

        (await _target.Service.ValidateExportFileAsync(_file)).Should().BeTrue();
        var result = await _target.Service.ImportLibraryAsync(_file);

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var context = _target.Open();
        (await context.Folders.Select(f => f.Name).ToListAsync()).Should().BeEquivalentTo("Talks", "2024");
        var speaker = await context.Channels.SingleAsync(c => c.Name == "Speaker");
        speaker.DownloadFolder.Should().Be("D:/Library/Speaker");
        var talks = await context.Folders.SingleAsync(f => f.Name == "Talks");
        speaker.LibraryFolderId.Should().Be(talks.Id);
        (await context.Channels.SingleAsync(c => c.Name == "Guest")).LibraryFolderId.Should().BeNull();
        (await context.Channels.AnyAsync(c => c.Name == "Band")).Should().BeFalse();
        var lectures = await context.Playlists.SingleAsync();
        lectures.LibraryFolderId.Should().Be((await context.Folders.SingleAsync(f => f.Name == "2024")).Id);
        (await context.PlaylistVideos.CountAsync()).Should().Be(1);
        var videos = await context.Videos.Include(v => v.Folder).Include(v => v.Channel).ToListAsync();
        videos.Select(v => v.Title).Should().BeEquivalentTo("Speaker talk", "Lecture", "Guest talk");
        videos.Single(v => v.Title == "Guest talk").Folder!.Name.Should().Be("2024");
        videos.Single(v => v.Title == "Guest talk").Channel!.Name.Should().Be("Guest");
        videos.Single(v => v.Title == "Speaker talk").Channel!.Name.Should().Be("Speaker");
        (await context.DownloadRules.CountAsync()).Should().Be(0);

        // Again: nothing is added twice
        var again = await _target.Service.ImportLibraryAsync(_file);
        again.Success.Should().BeTrue(again.ErrorMessage);
        await using var after = _target.Open();
        (await after.Videos.CountAsync()).Should().Be(3);
        (await after.Folders.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task ExportFolder_AsCsv_ShouldListItsVideosOnly()
    {
        var talksId = await SeedAsync();
        var csv = Path.ChangeExtension(_file, ".csv");
        try
        {
            var (success, message) = await DataTransferViewModel.ExportFolderAsync(_source.Service, talksId, "Talks", csv);

            success.Should().BeTrue(message);
            var text = await File.ReadAllTextAsync(csv);
            text.Should().Contain("Speaker talk").And.Contain("Lecture").And.Contain("Guest talk").And.NotContain("Song");
        }
        finally
        {
            File.Delete(csv);
        }
    }

    [Fact]
    public async Task ExportSubfolder_ShouldKeepItsPathUnderItsParent()
    {
        await SeedAsync();
        int yearId;
        await using (var context = _source.Open())
            yearId = (await context.Folders.SingleAsync(f => f.Name == "2024")).Id;

        LibraryExport export;
        await using (var stream = new MemoryStream())
            export = await _source.Service.ExportFolderToStreamAsync(yearId, stream);

        export.Folders.Select(f => f.Path).Should().Equal("Talks/2024");
        export.Videos.Select(v => v.Title).Should().BeEquivalentTo("Lecture", "Guest talk");
        export.Channels.Select(c => c.Name).Should().Equal("Guest");
    }

    [Fact]
    public async Task ExportFolder_ThatIsGone_ShouldSaySo()
    {
        var (success, message) = await DataTransferViewModel.ExportFolderAsync(_source.Service, 999, "Gone", _file);

        success.Should().BeFalse();
        File.Exists(_file).Should().BeFalse("an unfinished file is not left behind");
        message.Should().Contain(_file);
    }

    [Fact]
    public void ForFolder_ShouldNotTakeAFolderWhoseNameOnlyStartsTheSame()
    {
        var full = new LibraryExport
        {
            Metadata = new ExportMetadata { Version = "2.0" },
            Folders = [new ExportFolder { Path = "Talks", Name = "Talks" }, new ExportFolder { Path = "Talks 2", Name = "Talks 2" }],
            Videos =
            [
                new ExportVideo { Url = "a", Title = "In", FolderPath = "talks" },
                new ExportVideo { Url = "b", Title = "Out", FolderPath = "Talks 2" }
            ]
        };

        var export = LibraryFolderExport.ForFolder(full, "Talks");

        export.Folders.Select(f => f.Path).Should().Equal("Talks");
        export.Videos.Select(v => v.Title).Should().Equal("In");
    }
}
