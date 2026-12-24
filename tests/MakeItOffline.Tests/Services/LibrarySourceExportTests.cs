using System;
using System.IO;
using System.Linq;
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
/// Export… of one channel or playlist (SU18): it on its own, in the usual export format, imported back into another
/// library with Import Data, or written as CSV or a URL list.
/// </summary>
public sealed class LibrarySourceExportTests : IDisposable
{
    private sealed class Library : IDisposable
    {
        private readonly SqliteConnection _connection;

        public Library()
        {
            _connection = TestDatabase.InMemory();
            _connection.Open();
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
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

    private const string TalkUrl = "https://www.youtube.com/watch?v=aaaaaaaaaaa";
    private const string QaUrl = "https://www.youtube.com/watch?v=bbbbbbbbbbb";
    private const string GuestUrl = "https://www.youtube.com/watch?v=ccccccccccc";
    private const string SongUrl = "https://www.youtube.com/watch?v=ddddddddddd";

    private readonly Library _source = new();
    private readonly Library _target = new();
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"jo3ba-source-export-{Guid.NewGuid():N}.json");

    /// <summary>Two folders whose names differ only in case are one folder of the import, with what both hold.</summary>
    [Theory]
    [InlineData(".json")]
    [InlineData(".csv")]
    public async Task FoldersThatDifferOnlyInCase_ShouldBothArriveInOne(string extension)
    {
        await using (var context = _source.Open())
        {
            var (upper, lower) = (new Folder { Name = "Music" }, new Folder { Name = "music", AutoDelete = true, AutoDeleteOlderThanDays = 3 });
            context.Folders.Add(upper);
            await context.SaveChangesAsync();
            context.Folders.Add(lower);
            await context.SaveChangesAsync();
            context.Channels.Add(new Channel { Url = "https://www.youtube.com/@band", Name = "Band", IsSubscribed = true, CreatedAt = DateTime.UtcNow, LibraryFolderId = lower.Id });
            context.Videos.AddRange(
                new Video { Url = TalkUrl, Title = "Talk", CreatedAt = DateTime.UtcNow, FolderId = upper.Id },
                new Video { Url = SongUrl, Title = "Song", CreatedAt = DateTime.UtcNow, FolderId = lower.Id });
            await context.SaveChangesAsync();
        }

        var file = Path.ChangeExtension(_file, extension);
        (await DataTransferViewModel.ExportAsync(_source.Service, file)).Success.Should().BeTrue();

        var result = await _target.Service.ImportLibraryAsync(file);

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var check = _target.Open();
        var folder = await check.Folders.SingleAsync();
        folder.Name.Should().Be("Music");
        folder.AutoDelete.Should().BeFalse("the first of the two counts, and its videos are not to be deleted");
        (await check.Videos.OrderBy(v => v.Title).Select(v => new { v.Title, v.FolderId }).ToListAsync()).Should().Equal(
            new { Title = "Song", FolderId = (int?)folder.Id }, new { Title = "Talk", FolderId = (int?)folder.Id });
        (await check.Channels.SingleAsync()).LibraryFolderId.Should().Be(folder.Id);
    }

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
        File.Delete(_file);
        File.Delete(Path.ChangeExtension(_file, ".csv"));
        File.Delete(Path.ChangeExtension(_file, ".txt"));
    }

    /// <summary>The ids of what <see cref="SeedAsync"/> made.</summary>
    private sealed record Seeded(int SpeakerId, int BestOfId, int MixId);

    /// <summary>
    /// "Speaker" (in library folder "Talks", profile "Talks HD") with two videos and its playlist "Best of", which also
    /// holds a video of "Guest"; "Band" with a song; and "Mix", a playlist of its own with the song and the guest's
    /// video. Tags, a collection, a rule and a schedule around them.
    /// </summary>
    private async Task<Seeded> SeedAsync()
    {
        await using var context = _source.Open();
        var talks = new Folder { Name = "Talks" };
        var hd = new DownloadProfile { Name = "Talks HD", VideoQuality = "1080" };
        var unused = new DownloadProfile { Name = "Unused", VideoQuality = "480" };
        context.AddRange(talks, hd, unused);
        await context.SaveChangesAsync();

        var speaker = new Channel { Url = "https://www.youtube.com/@speaker", Name = "Speaker", LibraryFolderId = talks.Id, DownloadProfileId = hd.Id, DownloadFolder = "D:/Library/Speaker", IsSubscribed = true, CreatedAt = DateTime.UtcNow };
        var guest = new Channel { Url = "https://www.youtube.com/@guest", Name = "Guest", CreatedAt = DateTime.UtcNow };
        var band = new Channel { Url = "https://www.youtube.com/@band", Name = "Band", CreatedAt = DateTime.UtcNow };
        var bestOf = new Playlist { Url = "https://www.youtube.com/playlist?list=PLbest", Name = "Best of", Channel = speaker, LibraryFolderId = talks.Id, CreatedAt = DateTime.UtcNow };
        var mix = new Playlist { Url = "https://www.youtube.com/playlist?list=PLmix", Name = "Mix", IsSubscribed = true, CreatedAt = DateTime.UtcNow };
        var keynote = new Tag { Name = "Keynote" };
        var live = new Tag { Name = "Live" };
        var talk = new Video { Url = TalkUrl, Title = "Talk", Channel = speaker, FolderId = talks.Id, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        talk.Tags.Add(keynote);
        var qa = new Video { Url = QaUrl, Title = "Q&A", Channel = speaker, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        var guestTalk = new Video { Url = GuestUrl, Title = "Guest talk", Channel = guest, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        var song = new Video { Url = SongUrl, Title = "Song", Channel = band, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        song.Tags.Add(live);
        context.AddRange(speaker, guest, band, bestOf, mix, talk, qa, guestTalk, song);
        context.PlaylistVideos.AddRange(
            new PlaylistVideo { Playlist = bestOf, Video = talk, Position = 1 },
            new PlaylistVideo { Playlist = bestOf, Video = guestTalk, Position = 2 },
            new PlaylistVideo { Playlist = mix, Video = song, Position = 1 },
            new PlaylistVideo { Playlist = mix, Video = guestTalk, Position = 2 });
        context.Collections.Add(new Collection { Name = "Favourites", Videos = { talk, song } });
        context.DownloadRules.Add(new DownloadRule { Name = "Rule", ConditionsJson = "[]", ActionsJson = "{}" });
        context.ScheduledDownloads.Add(new ScheduledDownload { Name = "Nightly", Channel = speaker, ScheduleType = ScheduleType.Daily, NextRunTime = DateTime.UtcNow.AddDays(1) });
        await context.SaveChangesAsync();
        return new Seeded(speaker.Id, bestOf.Id, mix.Id);
    }

    [Fact]
    public async Task ExportChannel_ShouldHoldTheChannelItsVideosAndPlaylistsOnly()
    {
        var seeded = await SeedAsync();

        LibraryExport export;
        await using (var stream = new MemoryStream())
            export = await _source.Service.ExportChannelToStreamAsync(seeded.SpeakerId, stream);

        export.Metadata.Version.Should().Be(LibraryExportService.CurrentVersion);
        export.Metadata.Description.Should().Be("Channel: Speaker");
        export.Channels.Select(c => c.Name).Should().BeEquivalentTo("Speaker", "Guest");
        export.Channels.Should().OnlyContain(c => c.LibraryFolderPath == null, "library folders are not part of it");
        export.Channels.Single(c => c.Name == "Speaker").DownloadProfileName.Should().Be("Talks HD");
        export.Playlists.Select(p => p.Name).Should().Equal("Best of");
        export.Playlists.Single().LibraryFolderPath.Should().BeNull();
        export.Videos.Select(v => v.Title).Should().BeEquivalentTo("Talk", "Q&A", "Guest talk");
        export.Videos.Should().OnlyContain(v => v.FolderPath == null);
        export.Folders.Should().BeEmpty();
        export.Tags.Select(t => t.Name).Should().Equal("Keynote");
        export.Collections.Single().VideoUrls.Should().Equal(TalkUrl);
        export.DownloadProfiles.Select(p => p.Name).Should().Equal("Talks HD");
        export.DownloadRules.Should().BeEmpty();
        export.ScheduledDownloads.Should().BeEmpty();
        export.Settings.Should().BeNull();
        export.Metadata.VideoCount.Should().Be(3);
        export.Metadata.ChannelCount.Should().Be(2);
        export.Metadata.PlaylistCount.Should().Be(1);
    }

    [Fact]
    public async Task ExportVideosOfASystemView_ShouldHoldThemAndTheirChannelsOnly()
    {
        await SeedAsync();

        LibraryExport export;
        await using (var stream = new MemoryStream())
            export = await _source.Service.ExportVideosToStreamAsync([SongUrl, QaUrl], "Favourites", stream);

        export.Metadata.Description.Should().Be("View: Favourites");
        export.Videos.Select(v => v.Title).Should().BeEquivalentTo("Song", "Q&A");
        export.Channels.Select(c => c.Name).Should().BeEquivalentTo("Band", "Speaker");
        export.Playlists.Should().BeEmpty();
        export.Folders.Should().BeEmpty();
        export.Settings.Should().BeNull();
    }

    [Fact]
    public async Task ExportPlaylist_ShouldHoldThePlaylistItsVideosAndTheirChannelsOnly()
    {
        var seeded = await SeedAsync();

        LibraryExport export;
        await using (var stream = new MemoryStream())
            export = await _source.Service.ExportPlaylistToStreamAsync(seeded.MixId, stream);

        export.Metadata.Description.Should().Be("Playlist: Mix");
        export.Playlists.Select(p => p.Name).Should().Equal("Mix");
        export.Videos.Select(v => v.Title).Should().BeEquivalentTo("Song", "Guest talk");
        export.Channels.Select(c => c.Name).Should().BeEquivalentTo("Band", "Guest");
        export.Tags.Select(t => t.Name).Should().Equal("Live");
        export.Collections.Single().VideoUrls.Should().Equal(SongUrl);
        export.DownloadProfiles.Should().BeEmpty();
        export.Folders.Should().BeEmpty();
        export.DownloadRules.Should().BeEmpty();
        export.ScheduledDownloads.Should().BeEmpty();
        export.Settings.Should().BeNull();
    }

    [Fact]
    public async Task ExportPlaylistOfAChannel_ShouldBringItsChannelWithoutTheChannelsOtherVideos()
    {
        var seeded = await SeedAsync();

        LibraryExport export;
        await using (var stream = new MemoryStream())
            export = await _source.Service.ExportPlaylistToStreamAsync(seeded.BestOfId, stream);

        export.Videos.Select(v => v.Title).Should().BeEquivalentTo("Talk", "Guest talk");
        export.Channels.Select(c => c.Name).Should().BeEquivalentTo("Speaker", "Guest");
        export.Playlists.Single().ChannelUrl.Should().Be("https://www.youtube.com/@speaker");
        export.DownloadProfiles.Select(p => p.Name).Should().Equal("Talks HD");
    }

    [Fact]
    public async Task ExportChannel_ShouldRoundTripThroughImportDataTwiceWithoutDuplicates()
    {
        var seeded = await SeedAsync();

        var (success, message) = await DataTransferViewModel.ExportSourceAsync(_source.Service, isChannel: true, seeded.SpeakerId, "Speaker", _file);
        success.Should().BeTrue(message);
        message.Should().Contain("Speaker").And.Contain(_file);

        (await _target.Service.ValidateExportFileAsync(_file)).Should().BeTrue();
        var result = await _target.Service.ImportLibraryAsync(_file);
        result.Success.Should().BeTrue(result.ErrorMessage);
        await AssertChannelImportedAsync();

        // Again: nothing is added twice
        var again = await _target.Service.ImportLibraryAsync(_file);
        again.Success.Should().BeTrue(again.ErrorMessage);
        await AssertChannelImportedAsync();
    }

    private async Task AssertChannelImportedAsync()
    {
        await using var context = _target.Open();
        var channels = await context.Channels.ToListAsync();
        channels.Select(c => c.Name).Should().BeEquivalentTo("Speaker", "Guest");
        var speaker = channels.Single(c => c.Name == "Speaker");
        speaker.DownloadFolder.Should().Be("D:/Library/Speaker");
        speaker.IsSubscribed.Should().BeTrue();
        speaker.LibraryFolderId.Should().BeNull();
        (await context.DownloadProfiles.CountAsync(p => p.Name == "Talks HD")).Should().Be(1);
        (await context.DownloadProfiles.AnyAsync(p => p.Name == "Unused")).Should().BeFalse();
        var playlist = await context.Playlists.Include(p => p.Channel).SingleAsync();
        playlist.Name.Should().Be("Best of");
        playlist.Channel!.Name.Should().Be("Speaker");
        (await context.PlaylistVideos.CountAsync()).Should().Be(2);
        var videos = await context.Videos.Include(v => v.Channel).Include(v => v.Tags).ToListAsync();
        videos.Select(v => v.Title).Should().BeEquivalentTo("Talk", "Q&A", "Guest talk");
        videos.Single(v => v.Title == "Guest talk").Channel!.Name.Should().Be("Guest");
        videos.Single(v => v.Title == "Talk").Tags.Select(t => t.Name).Should().Equal("Keynote");
        videos.Should().OnlyContain(v => v.FolderId == null);
        (await context.Tags.CountAsync()).Should().Be(1);
        (await context.Collections.Include(c => c.Videos).SingleAsync()).Videos.Select(v => v.Title).Should().Equal("Talk");
        (await context.Folders.CountAsync()).Should().Be(0);
        (await context.DownloadRules.CountAsync()).Should().Be(0);
        (await context.ScheduledDownloads.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ExportPlaylist_ShouldRoundTripThroughImportDataTwiceWithoutDuplicates()
    {
        var seeded = await SeedAsync();

        var (success, message) = await DataTransferViewModel.ExportSourceAsync(_source.Service, isChannel: false, seeded.MixId, "Mix", _file);
        success.Should().BeTrue(message);

        for (var i = 0; i < 2; i++)
        {
            var result = await _target.Service.ImportLibraryAsync(_file);
            result.Success.Should().BeTrue(result.ErrorMessage);

            await using var context = _target.Open();
            var mix = await context.Playlists.SingleAsync();
            mix.Name.Should().Be("Mix");
            mix.IsSubscribed.Should().BeTrue();
            (await context.PlaylistVideos.CountAsync()).Should().Be(2);
            (await context.Videos.Select(v => v.Title).ToListAsync()).Should().BeEquivalentTo("Song", "Guest talk");
            (await context.Channels.Select(c => c.Name).ToListAsync()).Should().BeEquivalentTo("Band", "Guest");
            (await context.Tags.Select(t => t.Name).ToListAsync()).Should().Equal("Live");
            (await context.Collections.CountAsync()).Should().Be(1);
        }
    }

    [Fact]
    public async Task ExportChannel_AsCsv_ShouldListItsVideosOnly()
    {
        var seeded = await SeedAsync();
        var csv = Path.ChangeExtension(_file, ".csv");

        var (success, message) = await DataTransferViewModel.ExportSourceAsync(_source.Service, isChannel: true, seeded.SpeakerId, "Speaker", csv);

        success.Should().BeTrue(message);
        var text = await File.ReadAllTextAsync(csv);
        text.Should().Contain("Talk").And.Contain("Q&A").And.Contain("Guest talk").And.NotContain("Song");
    }

    [Fact]
    public async Task ExportPlaylist_AsUrlList_ShouldListItsVideos()
    {
        var seeded = await SeedAsync();
        var txt = Path.ChangeExtension(_file, ".txt");

        var (success, message) = await DataTransferViewModel.ExportSourceAsync(_source.Service, isChannel: false, seeded.MixId, "Mix", txt);

        success.Should().BeTrue(message);
        var text = await File.ReadAllTextAsync(txt);
        text.Should().Contain(SongUrl).And.Contain(GuestUrl).And.NotContain(TalkUrl);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Export_OfAChannelOrPlaylistThatIsGone_ShouldSaySoAndLeaveNoFile(bool isChannel)
    {
        var (success, message) = await DataTransferViewModel.ExportSourceAsync(_source.Service, isChannel, 999, "Gone", _file);

        success.Should().BeFalse();
        File.Exists(_file).Should().BeFalse("an unfinished file is not left behind");
        message.Should().Contain(_file);
    }

    // ===== IE4: several chosen channels, playlists and folders together =====

    [Fact]
    public async Task ExportSelection_OfAChannelAndAPlaylist_ShouldHoldBothOnceEach()
    {
        var seeded = await SeedAsync();

        LibraryExport export;
        await using (var stream = new MemoryStream())
            export = await _source.Service.ExportSelectionToStreamAsync([], [seeded.SpeakerId], [seeded.MixId], stream);

        export.Metadata.Description.Should().Be("Chosen: 1 channel(s), 1 playlist(s)");
        export.Playlists.Select(p => p.Name).Should().BeEquivalentTo("Best of", "Mix");
        export.Videos.Select(v => v.Title).Should().BeEquivalentTo("Talk", "Q&A", "Guest talk", "Song");
        export.Videos.Select(v => v.Url).Should().OnlyHaveUniqueItems("a video in both is written once");
        export.Folders.Should().BeEmpty();
    }

    [Fact]
    public async Task ExportSelection_ImportedIntoAnotherLibrary_ShouldBringBoth()
    {
        var seeded = await SeedAsync();

        var (success, message) = await DataTransferViewModel.ExportSelectionAsync(_source.Service, [], [seeded.SpeakerId], [seeded.MixId], _file);
        success.Should().BeTrue(message);
        message.Should().Contain(_file);

        var result = await _target.Service.ImportLibraryAsync(_file);
        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var context = _target.Open();
        context.Playlists.Select(p => p.Name).Should().BeEquivalentTo("Best of", "Mix");
        context.Videos.Count().Should().Be(4);
    }

    [Fact]
    public async Task ExportSelection_OfAFolder_ShouldHoldWhatTheFolderHolds()
    {
        await SeedAsync();
        int folderId;
        await using (var context = _source.Open())
            folderId = context.Folders.Single(f => f.Name == "Talks").Id;

        LibraryExport export;
        await using (var stream = new MemoryStream())
            export = await _source.Service.ExportSelectionToStreamAsync([folderId], [], [], stream);

        export.Folders.Select(f => f.Name).Should().Equal("Talks");
        export.Channels.Select(c => c.Name).Should().Contain("Speaker");
        export.Videos.Select(v => v.Title).Should().Contain("Talk").And.NotContain("Song");
    }

    [Fact]
    public async Task ExportSelection_OfNothingInTheLibrary_ShouldSaySoAndLeaveNoFile()
    {
        var (success, message) = await DataTransferViewModel.ExportSelectionAsync(_source.Service, [], [998], [999], _file);

        success.Should().BeFalse();
        File.Exists(_file).Should().BeFalse();
        message.Should().Contain(_file);
    }

    [Fact]
    public void ForSelection_OfNothingInTheExport_ShouldBeNull()
    {
        var full = new LibraryExport { Metadata = new ExportMetadata { Version = "2.0" } };

        LibraryFolderExport.ForSelection(full, ["Talks"], ["https://www.youtube.com/@nobody"], []).Should().BeNull();
    }

    [Fact]
    public void ForChannel_OfAChannelNotInTheExport_ShouldBeNull()
    {
        var full = new LibraryExport { Metadata = new ExportMetadata { Version = "2.0" } };

        LibraryFolderExport.ForChannel(full, "https://www.youtube.com/@nobody").Should().BeNull();
        LibraryFolderExport.ForPlaylist(full, "https://www.youtube.com/playlist?list=none").Should().BeNull();
    }
}
