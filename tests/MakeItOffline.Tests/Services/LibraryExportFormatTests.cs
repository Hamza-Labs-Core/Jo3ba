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
/// One export format (2.0) with channel folders, extra addresses, library folders, rules and schedules, and
/// importing it back (also 1.0 files and old Export Data files) into a real database.
/// </summary>
public sealed class LibraryExportFormatTests : IDisposable
{
    private sealed class Library : IDisposable
    {
        private readonly SqliteConnection _connection;

        public Library(AppSettings? settings = null)
        {
            _connection = TestDatabase.InMemory();
            _connection.Open();
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
            using (var context = new MakeItOfflineDbContext(options))
                context.Database.EnsureCreated();
            Factory = new TestDbContextFactory(options);
            Service = new LibraryExportService(new VideoRepository(Factory), new ChannelRepository(Factory), new PlaylistRepository(Factory),
                new TagRepository(Factory), new CollectionRepository(Factory), new ProfileRepository(Factory), settings ?? new AppSettings(),
                Mock.Of<ILoggerService>(), Factory);
        }

        public TestDbContextFactory Factory { get; }

        public LibraryExportService Service { get; }

        public MakeItOfflineDbContext Open() => Factory.CreateDbContext();

        public async Task<ImportResult> ImportAsync(string json, ImportMergeStrategy strategy = ImportMergeStrategy.Skip)
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            return await Service.ImportLibraryFromStreamAsync(stream, strategy);
        }

        public void Dispose() => _connection.Dispose();
    }

    private readonly Library _source = new();
    private readonly Library _target = new();
    private readonly AppSettings _masterOnSettings = new() { AutoDeleteEnabled = true };

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
    }

    private async Task SeedSourceAsync()
    {
        await using var context = _source.Open();
        var channel = new Channel
        {
            Url = "https://www.youtube.com/@speaker",
            Name = "Speaker",
            DownloadFolder = "D:/Library/Speaker",
            ExtraUrls = "https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        };
        var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures", DownloadFolder = "D:/Library/Lectures", CreatedAt = DateTime.UtcNow };
        var talks = new Folder { Name = "Talks" };
        var year = new Folder { Name = "2024", ParentFolder = talks };
        var video = new Video { Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa", Title = "Talk", Channel = channel, Folder = year, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        context.AddRange(channel, playlist, talks, year, video);
        context.Set<PlaylistVideo>().Add(new PlaylistVideo { Playlist = playlist, Video = video, Position = 1 });
        context.DownloadRules.Add(new DownloadRule { Name = "Long talks", ConditionsJson = "[]", ActionsJson = "{}", IsEnabled = true });
        context.ScheduledDownloads.Add(new ScheduledDownload { Name = "Nightly", Channel = channel, ScheduleType = ScheduleType.Daily, NextRunTime = DateTime.UtcNow.AddDays(1) });
        context.SiteCredentials.Add(new SiteCredential { SiteDomain = "secret-site.example", Username = "login-user-name", EncryptedPassword = "aesgcm:never-exported" });
        await context.SaveChangesAsync();
    }

    private async Task<string> ExportSourceAsync()
    {
        await using var stream = new MemoryStream();
        await _source.Service.ExportLibraryToStreamAsync(stream, includeSettings: false);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    [Fact]
    public async Task RoundTrip_ShouldFindTheCustomDownloadOfASchedule_ByIdThenByName_AndWarnWhenThereIsNone()
    {
        var set = new CustomDownload { Name = "Slow محمد" };
        var settings = new AppSettings();
        settings.CustomDownloads.Add(set);
        using var source = new Library(settings);
        await using (var context = source.Open())
        {
            context.ScheduledDownloads.Add(new ScheduledDownload
            {
                Name = "Custom",
                TargetKind = ScheduleTargetKind.All,
                Mode = ScheduleMode.CustomDownload,
                CustomDownloadId = set.Id,
                NextRunTime = DateTime.UtcNow.AddDays(1)
            });
            await context.SaveChangesAsync();
        }

        await using var stream = new MemoryStream();
        await source.Service.ExportLibraryToStreamAsync(stream, includeSettings: false);
        var json = Encoding.UTF8.GetString(stream.ToArray());

        async Task<(string? Id, ImportResult Result)> ImportWithAsync(params CustomDownload[] sets)
        {
            var own = new AppSettings();
            own.CustomDownloads.AddRange(sets);
            using var target = new Library(own);
            var result = await target.ImportAsync(json);
            await using var context = target.Open();
            var schedule = await context.ScheduledDownloads.SingleAsync();
            schedule.Mode.Should().Be(ScheduleMode.CustomDownload);
            return (schedule.CustomDownloadId, result);
        }

        var renamed = await ImportWithAsync(new CustomDownload { Name = "slow محمد" }, new CustomDownload { Id = set.Id, Name = "Renamed" });
        renamed.Id.Should().Be(set.Id, "the id wins over the name");
        renamed.Result.Warnings.Should().BeEmpty();

        var sameName = new CustomDownload { Name = "slow مُحَمَّد" };
        var byName = await ImportWithAsync(new CustomDownload { Name = "Other" }, sameName);
        byName.Id.Should().Be(sameName.Id);
        byName.Result.Warnings.Should().BeEmpty();

        var twice = await ImportWithAsync(new CustomDownload { Name = "Slow محمد" }, new CustomDownload { Name = "Slow محمد" });
        twice.Id.Should().Be(set.Id, "a name used twice does not say which one is meant");
        twice.Result.Warnings.Should().ContainSingle().Which.Should().Contain("Custom").And.Contain("Slow");

        var none = await ImportWithAsync();
        none.Id.Should().Be(set.Id);
        none.Result.Warnings.Should().ContainSingle().Which.Should().Contain("checks and downloads as usual");
    }

    [Fact]
    public async Task RoundTrip_ShouldKeepTheSeparateFilesOfAVideo()
    {
        await SeedSourceAsync();
        await using (var context = _source.Open())
        {
            (await context.Videos.SingleAsync()).SeparateFiles = "D:/Art/a.jpg\nD:/Meta/a.info.json";
            await context.SaveChangesAsync();
        }

        await _target.ImportAsync(await ExportSourceAsync());

        await using var read = _target.Open();
        (await read.Videos.SingleAsync()).SeparateFiles.Should().Be("D:/Art/a.jpg\nD:/Meta/a.info.json");
    }

    [Fact]
    public async Task RoundTrip_ShouldKeepFoldersAddressesRulesAndSchedules_AndNeverSiteLogins()
    {
        await SeedSourceAsync();

        var json = await ExportSourceAsync();

        json.Should().Contain("\"Version\": \"2.0\"");
        json.Should().NotContain("secret-site.example").And.NotContain("login-user-name").And.NotContain("never-exported");

        var result = await _target.ImportAsync(json);

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var context = _target.Open();
        var channel = await context.Channels.SingleAsync();
        channel.DownloadFolder.Should().Be("D:/Library/Speaker");
        channel.ExtraUrls.Should().Be("https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv");
        (await context.Playlists.SingleAsync()).DownloadFolder.Should().Be("D:/Library/Lectures");
        var video = await context.Videos.Include(v => v.Folder).ThenInclude(f => f!.ParentFolder).SingleAsync();
        video.Folder!.Name.Should().Be("2024");
        video.Folder.ParentFolder!.Name.Should().Be("Talks");
        video.ChannelId.Should().Be(channel.Id);
        (await context.Set<PlaylistVideo>().CountAsync()).Should().Be(1, "the playlist gets its video back");
        (await context.DownloadRules.SingleAsync()).Name.Should().Be("Long talks");
        (await context.ScheduledDownloads.SingleAsync()).ChannelId.Should().Be(channel.Id);
        (await context.SiteCredentials.CountAsync()).Should().Be(0);
        result.Statistics.FoldersImported.Should().Be(2);

        // Again: nothing is added twice
        var again = await _target.ImportAsync(json);
        again.Statistics.TotalImported.Should().Be(0);
        (await context.Folders.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task RoundTrip_ShouldKeepScheduleTargetsModeRepeatAndLimits()
    {
        await SeedSourceAsync();
        await using (var context = _source.Open())
        {
            var channel = await context.Channels.SingleAsync();
            var playlist = await context.Playlists.SingleAsync();
            var nested = await context.Folders.SingleAsync(f => f.ParentFolderId != null);
            context.ScheduledDownloads.Add(new ScheduledDownload
            {
                Name = "Weekdays",
                ScheduleType = ScheduleType.Weekly,
                Weekdays = ScheduleWeekdays.Monday | ScheduleWeekdays.Friday,
                Mode = ScheduleMode.CheckOnly,
                IntervalMinutes = 90,
                Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }, new ScheduledDownloadTarget { PlaylistId = playlist.Id }],
                LimitVideos = 2,
                LimitMinutes = 30,
                NextRunTime = DateTime.UtcNow.AddDays(1)
            });
            context.ScheduledDownloads.Add(new ScheduledDownload
            {
                Name = "A folder",
                ScheduleType = ScheduleType.Daily,
                Targets = [new ScheduledDownloadTarget { FolderId = nested.Id }],
                Priority = SchedulePriority.High,
                SpeedLimitKbps = 750,
                MaxDownloadsAtOnce = 2,
                SkipWhenBusy = true,
                Exclusive = true,
                ReadWholeList = true,
                NextRunTime = DateTime.UtcNow.AddDays(1)
            });
            context.ScheduledDownloads.Add(new ScheduledDownload
            {
                Name = "Everything",
                ScheduleType = ScheduleType.Interval,
                TargetKind = ScheduleTargetKind.All,
                IntervalMinutes = 360,
                LimitMegabytes = 500,
                NextRunTime = DateTime.UtcNow.AddDays(1)
            });
            await context.SaveChangesAsync();
        }

        var result = await _target.ImportAsync(await ExportSourceAsync());

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var target = _target.Open();
        var weekdays = await target.ScheduledDownloads.Include(s => s.Targets).SingleAsync(s => s.Name == "Weekdays");
        weekdays.Should().BeEquivalentTo(new
        {
            ScheduleType = ScheduleType.Weekly,
            Weekdays = ScheduleWeekdays.Monday | ScheduleWeekdays.Friday,
            Mode = ScheduleMode.CheckOnly,
            TargetKind = ScheduleTargetKind.Chosen,
            IntervalMinutes = 90,
            LimitVideos = (int?)2,
            LimitMegabytes = (int?)null,
            LimitMinutes = (int?)30
        }, o => o.ExcludingMissingMembers());
        var channelId = (await target.Channels.SingleAsync()).Id;
        var playlistId = (await target.Playlists.SingleAsync()).Id;
        weekdays.Targets.Select(t => (t.ChannelId, t.PlaylistId)).Should().BeEquivalentTo(
            new (int?, int?)[] { (channelId, null), (null, playlistId) }, "the targets are found again by their addresses");

        var ofFolder = await target.ScheduledDownloads.Include(s => s.Targets).SingleAsync(s => s.Name == "A folder");
        ofFolder.Should().BeEquivalentTo(new
        {
            Priority = SchedulePriority.High,
            SpeedLimitKbps = (int?)750,
            MaxDownloadsAtOnce = (int?)2,
            SkipWhenBusy = true,
            Exclusive = true,
            ReadWholeList = true
        }, o => o.ExcludingMissingMembers());
        ofFolder.ChosenFolders.Should().Equal((await target.Folders.SingleAsync(f => f.ParentFolderId != null)).Id);

        var everything = await target.ScheduledDownloads.SingleAsync(s => s.Name == "Everything");
        everything.TargetKind.Should().Be(ScheduleTargetKind.All);
        everything.ScheduleType.Should().Be(ScheduleType.Interval);
        everything.IntervalMinutes.Should().Be(360);
        everything.LimitMegabytes.Should().Be(500);
    }

    private async Task TurnOnAutoDeleteInSourceAsync()
    {
        await SeedSourceAsync();
        await using var context = _source.Open();
        var channel = await context.Channels.SingleAsync();
        channel.AutoDelete = true;
        var playlist = await context.Playlists.SingleAsync();
        playlist.AutoDeleteOlderThanDays = 45;
        var year = await context.Folders.SingleAsync(f => f.Name == "2024");
        year.AutoDelete = true;
        year.AutoDeleteOlderThanDays = 90;
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task RoundTrip_ShouldKeepAutoDeleteOfChannelsPlaylistsAndFolders_WhileAutoDeleteIsOffInSettings()
    {
        await TurnOnAutoDeleteInSourceAsync();

        var json = await ExportSourceAsync();
        var result = await _target.ImportAsync(json);

        json.Should().Contain("\"AutoDelete\": true").And.Contain("\"AutoDeleteOlderThanDays\": 90");
        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Warnings.Should().NotContain(w => w.Contains("Auto-delete"));
        await using var target = _target.Open();
        (await target.Channels.SingleAsync()).Should().BeEquivalentTo(new { AutoDelete = true, AutoDeleteOlderThanDays = (int?)null }, o => o.ExcludingMissingMembers());
        (await target.Playlists.SingleAsync()).Should().BeEquivalentTo(new { AutoDelete = false, AutoDeleteOlderThanDays = (int?)45 }, o => o.ExcludingMissingMembers());
        (await target.Folders.SingleAsync(f => f.Name == "2024")).Should().BeEquivalentTo(new { AutoDelete = true, AutoDeleteOlderThanDays = (int?)90 }, o => o.ExcludingMissingMembers());
        (await target.Folders.SingleAsync(f => f.Name == "Talks")).AutoDelete.Should().BeFalse();
    }

    [Fact]
    public async Task Import_WhileAutoDeleteIsOnInSettings_ShouldNotTurnItOnForItems_AndShouldSaySo()
    {
        await TurnOnAutoDeleteInSourceAsync();
        using var target = new Library(_masterOnSettings);

        var result = await target.ImportAsync(await ExportSourceAsync());

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Warnings.Should().ContainSingle(w => w.Contains("Auto-delete was not turned on for 2 item(s)"))
            .Which.Should().Contain("channel Speaker").And.Contain("library folder Talks/2024");
        await using var context = target.Open();
        (await context.Channels.SingleAsync()).AutoDelete.Should().BeFalse("it would start deleting without asking");
        var year = await context.Folders.SingleAsync(f => f.Name == "2024");
        year.AutoDelete.Should().BeFalse();
        year.AutoDeleteOlderThanDays.Should().Be(90, "its own days are kept for when it is turned on");
        _masterOnSettings.AutoDeleteEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task Import_ShouldNeverTurnOnAutoDeleteInSettings()
    {
        await TurnOnAutoDeleteInSourceAsync();
        var settings = new AppSettings();
        using var target = new Library(settings);
        await using var stream = new MemoryStream();
        await new LibraryExportService(new VideoRepository(_source.Factory), new ChannelRepository(_source.Factory), new PlaylistRepository(_source.Factory),
            new TagRepository(_source.Factory), new CollectionRepository(_source.Factory), new ProfileRepository(_source.Factory), _masterOnSettings,
            Mock.Of<ILoggerService>(), _source.Factory).ExportLibraryToStreamAsync(stream, includeSettings: true);

        await using var input = new MemoryStream(stream.ToArray());
        var result = await target.Service.ImportLibraryFromStreamAsync(input, ImportMergeStrategy.Skip, importSettings: true);

        result.Success.Should().BeTrue(result.ErrorMessage);
        settings.AutoDeleteEnabled.Should().BeFalse("the master switch is only turned on in Settings, after asking");
    }

    [Fact]
    public async Task RoundTrip_ShouldKeepDontAddVideos()
    {
        await using (var context = _source.Open())
        {
            context.Add(new Folder { Name = "Music", DontAddVideos = true });
            context.Add(new Channel { Url = "https://www.youtube.com/@band", Name = "Band", DontAddVideos = true, CreatedAt = DateTime.UtcNow });
            context.Add(new Playlist { Url = "https://www.youtube.com/playlist?list=PLlive", Name = "Live", DontAddVideos = true, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        (await _target.ImportAsync(await ExportSourceAsync())).Success.Should().BeTrue();

        await using var target = _target.Open();
        (await target.Folders.SingleAsync()).DontAddVideos.Should().BeTrue();
        (await target.Channels.SingleAsync()).DontAddVideos.Should().BeTrue();
        (await target.Playlists.SingleAsync()).DontAddVideos.Should().BeTrue();
    }

    [Fact]
    public async Task RoundTrip_ShouldKeepVideoMarksTagsCollectionsAndTheLibraryFoldersOfChannelsAndPlaylists()
    {
        var since = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        await using (var context = _source.Open())
        {
            var music = new Folder { Name = "Music", DontCheck = true, AlwaysSimulate = true };
            context.Folders.Add(music);
            await context.SaveChangesAsync();
            var channel = new Channel { Url = "https://www.youtube.com/@band", Name = "Band", LibraryFolderId = music.Id, AlwaysSimulate = true, CreatedAt = DateTime.UtcNow };
            var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PLlive", Name = "Live", LibraryFolderId = music.Id, AlwaysSimulate = true, CreatedAt = DateTime.UtcNow };
            var tag = new Tag { Name = "concert", CreatedAt = DateTime.UtcNow };
            var collection = new Collection { Name = "Best of", CreatedAt = DateTime.UtcNow };
            var video = new Video
            {
                Url = "https://www.youtube.com/watch?v=bbbbbbbbbbb",
                Title = "Song",
                DontDownload = true,
                AlwaysSimulate = true,
                Channel = channel,
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow,
                IsNew = true,
                NewSince = since,
                IsWatchLater = true,
                WatchLaterSince = since,
                IsBookmarked = true,
                BookmarkedAt = since,
                IsArchived = true,
                ArchivedAt = since
            };
            video.Tags.Add(tag);
            collection.Videos.Add(video);
            context.AddRange(channel, playlist, tag, collection, video);
            await context.SaveChangesAsync();
        }

        var result = await _target.ImportAsync(await ExportSourceAsync());

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var target = _target.Open();
        var folder = await target.Folders.SingleAsync(f => f.Name == "Music");
        (await target.Channels.SingleAsync()).LibraryFolderId.Should().Be(folder.Id);
        (await target.Playlists.SingleAsync()).LibraryFolderId.Should().Be(folder.Id);
        var imported = await target.Videos.Include(v => v.Tags).Include(v => v.Collections).SingleAsync();
        folder.DontCheck.Should().BeTrue();
        folder.DontDownload.Should().BeFalse();
        folder.AlwaysSimulate.Should().BeTrue();
        (await target.Channels.SingleAsync()).AlwaysSimulate.Should().BeTrue();
        (await target.Playlists.SingleAsync()).AlwaysSimulate.Should().BeTrue();
        imported.AlwaysSimulate.Should().BeTrue();
        imported.DontDownload.Should().BeTrue();
        imported.DontCheck.Should().BeFalse();
        imported.IsNew.Should().BeTrue();
        imported.NewSince.Should().Be(since);
        imported.IsWatchLater.Should().BeTrue();
        imported.WatchLaterSince.Should().Be(since);
        imported.IsBookmarked.Should().BeTrue();
        imported.BookmarkedAt.Should().Be(since);
        imported.IsArchived.Should().BeTrue();
        imported.Tags.Select(t => t.Name).Should().Equal("concert");
        imported.Collections.Select(c => c.Name).Should().Equal("Best of");
    }

    [Fact]
    public async Task Merge_ShouldOnlyEverTurnMarksOn()
    {
        const string url = "https://www.youtube.com/watch?v=ccccccccccc";
        await using (var context = _source.Open())
        {
            context.Videos.Add(new Video { Url = url, Title = "Marked", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow, IsBookmarked = true, BookmarkedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        await using (var context = _target.Open())
        {
            context.Videos.Add(new Video { Url = url, Title = "Marked", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow, IsWatchLater = true, WatchLaterSince = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        (await _target.ImportAsync(await ExportSourceAsync(), ImportMergeStrategy.Merge)).Success.Should().BeTrue();

        await using var target = _target.Open();
        var video = await target.Videos.SingleAsync();
        video.IsBookmarked.Should().BeTrue("the file's mark is added");
        video.IsWatchLater.Should().BeTrue("a mark the file does not have is kept");
    }

    [Fact]
    public async Task AVersion1File_ShouldStillImport()
    {
        const string json = """
            {
              "Metadata": { "Version": "1.0", "ExportedAt": "2025-01-01T00:00:00Z", "VideoCount": 1, "ChannelCount": 1 },
              "Channels": [ { "Url": "https://www.youtube.com/@old", "Name": "Old channel", "IsSubscribed": true } ],
              "Videos": [ { "Url": "https://www.youtube.com/watch?v=bbbbbbbbbbb", "Title": "Old talk", "ChannelUrl": "https://www.youtube.com/@old" } ]
            }
            """;

        var result = await _target.ImportAsync(json);

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var context = _target.Open();
        (await context.Videos.Include(v => v.Channel).SingleAsync()).Channel!.Name.Should().Be("Old channel");
    }

    [Fact]
    public async Task AnOldExportDataFile_ShouldImport()
    {
        const string json = """
            {
              "exportedAt": "2025-06-01T00:00:00Z",
              "version": "1.0",
              "appVersion": "0.2.0.0",
              "videos": [ { "id": 7, "url": "https://www.youtube.com/watch?v=ccccccccccc", "title": "Legacy talk", "status": "Complete", "channelId": 3, "tags": [] } ],
              "channels": [ { "id": 3, "url": "https://www.youtube.com/@legacy", "name": "Legacy channel", "isSubscribed": true } ],
              "playlists": [],
              "tags": [ { "id": 1, "name": "keep" } ],
              "folders": [ { "id": 1, "name": "A collection" } ],
              "downloadRules": [ { "id": 1, "name": "Rule", "isEnabled": true, "conditionsJson": "[]", "actionsJson": "{}", "logicOperator": "All" } ],
              "scheduledDownloads": [ { "id": 1, "name": "Weekly", "scheduleType": "Weekly", "isEnabled": true, "channelId": 3 } ]
            }
            """;
        var path = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"legacy-{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, json);
        try
        {
            var metadata = await _target.Service.GetExportMetadataAsync(path);
            metadata!.VideoCount.Should().Be(1);
            metadata.Version.Should().StartWith("Export Data");

            var result = await _target.Service.ImportLibraryAsync(path);

            result.Success.Should().BeTrue(result.ErrorMessage);
            await using var context = _target.Open();
            var video = await context.Videos.Include(v => v.Channel).SingleAsync();
            video.Channel!.Name.Should().Be("Legacy channel");
            video.Status.Should().Be(DownloadStatus.Complete);
            (await context.Collections.SingleAsync()).Name.Should().Be("A collection");
            (await context.ScheduledDownloads.SingleAsync()).ScheduleType.Should().Be(ScheduleType.Weekly);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RoundTrip_ShouldLinkChannelsAndPlaylistsBackToTheirDownloadProfiles()
    {
        await using (var context = _source.Open())
        {
            var audio = ProfileAdvancedOptionsTests.Everything();
            (audio.Name, audio.AudioOnly) = ("Audio talks", true);
            context.DownloadProfiles.Add(audio);
            context.Channels.Add(new Channel { Url = "https://www.youtube.com/@speaker", Name = "Speaker", DownloadProfile = audio, CreatedAt = DateTime.UtcNow });
            context.Playlists.Add(new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures", DownloadProfile = audio, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var json = await ExportSourceAsync();
        json.Should().Contain("\"DownloadProfileName\": \"Audio talks\"");

        var result = await _target.ImportAsync(json);

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var check = _target.Open();
        var profile = await check.DownloadProfiles.SingleAsync(p => p.Name == "Audio talks");
        ProfileAdvancedOptionsTests.NewFields(profile).Should().BeEquivalentTo(ProfileAdvancedOptionsTests.NewFields(ProfileAdvancedOptionsTests.Everything()));
        (await check.Channels.SingleAsync()).DownloadProfileId.Should().Be(profile.Id);
        (await check.Playlists.SingleAsync()).DownloadProfileId.Should().Be(profile.Id);
    }

    [Theory]
    [InlineData(ImportMergeStrategy.Merge, "Mine")]
    [InlineData(ImportMergeStrategy.Overwrite, "Audio talks")]
    public async Task Import_ShouldKeepAChannelsOwnProfile_UnlessTheFileOverwrites(ImportMergeStrategy strategy, string expected)
    {
        await using (var context = _source.Open())
        {
            var audio = new DownloadProfile { Name = "Audio talks", AudioOnly = true };
            context.DownloadProfiles.Add(audio);
            context.Channels.Add(new Channel { Url = "https://www.youtube.com/@speaker", Name = "Speaker", DownloadProfile = audio, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        await using (var context = _target.Open())
        {
            var mine = new DownloadProfile { Name = "Mine" };
            context.DownloadProfiles.Add(mine);
            context.Channels.Add(new Channel { Url = "https://www.youtube.com/@speaker", Name = "Speaker", DownloadProfile = mine, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        await _target.ImportAsync(await ExportSourceAsync(), strategy);

        await using var check = _target.Open();
        var channel = await check.Channels.Include(c => c.DownloadProfile).SingleAsync();
        channel.DownloadProfile!.Name.Should().Be(expected);
    }

    [Fact]
    public async Task AChannelKnownByAnExtraAddress_ShouldNotBeAddedTwice()
    {
        await using (var context = _target.Open())
        {
            context.Channels.Add(new Channel
            {
                Url = "https://www.youtube.com/@speaker",
                Name = "Speaker",
                ExtraUrls = "https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv",
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        var result = await _target.ImportAsync(Export(channelUrl: "https://youtube.com/channel/UCabcdefghijklmnopqrstuv/", folder: "E:/Speaker"),
            ImportMergeStrategy.Merge);

        result.Statistics.ChannelsImported.Should().Be(0);
        result.Statistics.ChannelsUpdated.Should().Be(1);
        await using var check = _target.Open();
        (await check.Channels.SingleAsync()).DownloadFolder.Should().Be("E:/Speaker", "Update fills in a folder that was not set");
    }

    [Theory]
    [InlineData(ImportMergeStrategy.Skip, "Mine", "C:/Mine")]
    [InlineData(ImportMergeStrategy.Merge, "Mine", "C:/Mine")]
    [InlineData(ImportMergeStrategy.Overwrite, "From file", "C:/Mine")]
    public async Task EachStrategy_ShouldTreatAnExistingChannelItsWay_AndNeverBlankItsFolder(ImportMergeStrategy strategy, string name, string folder)
    {
        await using (var context = _target.Open())
        {
            context.Channels.Add(new Channel { Url = "https://www.youtube.com/@speaker", Name = "Mine", DownloadFolder = "C:/Mine", CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        await _target.ImportAsync(Export(channelUrl: "https://www.youtube.com/@speaker", folder: null, name: "From file"), strategy);

        await using var check = _target.Open();
        var channel = await check.Channels.SingleAsync();
        channel.Name.Should().Be(name);
        channel.DownloadFolder.Should().Be(folder);
    }

    [Fact]
    public async Task Import_ShouldBackUpFirst_AndStopWhenTheBackupFails()
    {
        var backups = new Mock<IBackupService>();
        backups.Setup(b => b.BackUpNowAsync(default)).ReturnsAsync(BackupResult.Failed("disk full"));
        var export = new Mock<ILibraryExportService>();
        export.Setup(e => e.GetExportMetadataAsync(It.IsAny<string>(), default)).ReturnsAsync(new ExportMetadata { Version = "2.0", VideoCount = 3 });
        var dialog = new ImportDataViewModel(export.Object, backups.Object);
        await dialog.UseFileAsync("C:/export.json");

        await dialog.ImportCommand.ExecuteAsync(null);

        dialog.ResultText.Should().Contain("Nothing was imported").And.Contain("disk full");
        export.Verify(e => e.ImportLibraryAsync(It.IsAny<string>(), It.IsAny<ImportMergeStrategy>(), It.IsAny<bool>(), default), Times.Never);

        backups.Setup(b => b.BackUpNowAsync(default)).ReturnsAsync(new BackupResult(true, "Backed up the library to x.db"));
        export.Setup(e => e.ImportLibraryAsync("C:/export.json", ImportMergeStrategy.Merge, false, default))
            .ReturnsAsync(new ImportResult { Success = true, Statistics = { ChannelsImported = 2, VideosSkipped = 1 } });
        dialog.SelectedStrategy = ImportDataViewModel.Strategies.Single(s => s.Strategy == ImportMergeStrategy.Merge);

        await dialog.ImportCommand.ExecuteAsync(null);

        dialog.ResultText.Should().StartWith("Imported 2, skipped 1, updated 0, failed 0.");
    }

    [Fact]
    public async Task AFileThatIsNotAnExport_ShouldBeRefused()
    {
        var export = new Mock<ILibraryExportService>();
        var dialog = new ImportDataViewModel(export.Object, Mock.Of<IBackupService>());

        await dialog.UseFileAsync("C:/notes.json");

        dialog.ResultText.Should().Contain("is not a Jo3ba export");
        dialog.ImportCommand.CanExecute(null).Should().BeFalse();
    }

    private static string Export(string channelUrl, string? folder, string name = "Speaker") => $$"""
        {
          "Metadata": { "Version": "2.0", "ChannelCount": 1 },
          "Channels": [ { "Url": "{{channelUrl}}", "Name": "{{name}}", "DownloadFolder": {{(folder == null ? "null" : $"\"{folder}\"")}} } ]
        }
        """;
}
