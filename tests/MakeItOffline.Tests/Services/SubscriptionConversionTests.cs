using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Search;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

public sealed class SubscriptionConversionTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly SubscriptionConversionService _service;

    public SubscriptionConversionTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();

        _factory = new TestDbContextFactory(options);
        _service = new SubscriptionConversionService(_factory) { ActivityTracker = _activity };
    }

    public void Dispose() => _connection.Dispose();

    /// <summary>Its own, so checks of other tests that run at the same time do not count.</summary>
    private readonly LibraryActivityTracker _activity = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Convert_WhileACheckOrDownloadRuns_ShouldChangeNothing(bool fromChannel)
    {
        var id = fromChannel
            ? await AddAsync(new Channel { Url = "https://example.com/a", Name = "A" })
            : await AddAsync(new Playlist { Url = "https://example.com/a", Name = "A" });
        Task<SubscriptionConversionResult> ConvertAsync() => fromChannel ? _service.ConvertChannelToPlaylistAsync(id) : _service.ConvertPlaylistToChannelAsync(id);

        using (_activity.Enter())
        {
            var refused = await ConvertAsync();
            refused.Success.Should().BeFalse();
            refused.Message.Should().StartWith("Checks or downloads are running");
            await using var ctx = _factory.CreateDbContext();
            (await ctx.Channels.CountAsync(), await ctx.Playlists.CountAsync()).Should().Be(fromChannel ? (1, 0) : (0, 1));
        }

        (await ConvertAsync()).Success.Should().BeTrue();
        new SubscriptionConversionService(_factory).ActivityTracker.Should().BeSameAs(LibraryActivityTracker.Global, "checks and downloads count there");
    }

    [Theory]
    [InlineData(null, 14, 30, null)]
    [InlineData(14, null, 30, null)]
    [InlineData(null, 60, 30, 60)]
    [InlineData(60, null, 30, 60)]
    [InlineData(14, 21, 30, 21)]
    [InlineData(21, 14, 30, 21)]
    [InlineData(null, 14, 7, 14)]
    public async Task ConvertIntoAnExistingRow_ShouldDeleteFilesAfterTheLongerTime(int? fromDays, int? toDays, int byDefault, int? expected)
    {
        var id = await AddAsync(new Channel { Url = "https://example.com/a", Name = "A", AutoDelete = true, AutoDeleteOlderThanDays = fromDays });
        await AddAsync(new Playlist { Url = "https://example.com/a", Name = "A", AutoDelete = true, AutoDeleteOlderThanDays = toDays });
        var service = new SubscriptionConversionService(_factory, settings: new AppSettings { AutoDeleteOlderThanDays = byDefault }) { ActivityTracker = _activity };

        await service.ConvertChannelToPlaylistAsync(id);

        await using var ctx = _factory.CreateDbContext();
        (await ctx.Playlists.SingleAsync()).Should().BeEquivalentTo(new { AutoDelete = true, AutoDeleteOlderThanDays = expected });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Convert_ShouldKeepItInSavedSearchesAndWaitingDownloads(bool fromChannel)
    {
        // The IDs of the two kinds differ, so a mix-up shows
        await AddAsync(new Channel { Url = "https://example.com/x", Name = "X" });
        var id = fromChannel
            ? await AddAsync(new Channel { Url = "https://example.com/a", Name = "A" })
            : await AddAsync(new Playlist { Url = "https://example.com/a", Name = "A" });
        LibraryFilter Of(int? channel, int? playlist) => new() { SearchText = "cats", FavoritesOnly = true, ChannelId = channel, PlaylistId = playlist };
        var mine = await AddAsync(SavedLibrarySearch.Create("Mine", fromChannel ? Of(id, null) : Of(null, id)));
        var other = await AddAsync(SavedLibrarySearch.Create("Other", fromChannel ? Of(null, id) : Of(id, null)));
        var from = new UnlistedSource(fromChannel ? id : null, fromChannel ? null : id, 4);
        await AddAsync(new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = "https://example.com/v", UnlistedChannelId = from.ChannelId, UnlistedPlaylistId = from.PlaylistId, UnlistedPosition = 4 });
        var waiting = new DownloadItem { Url = "https://example.com/v", Unlisted = from };
        var ordinary = new DownloadItem { Url = "https://example.com/w" };
        var queue = new Mock<IDownloadQueueManager>();
        queue.Setup(q => q.QueueItems).Returns([waiting, ordinary]);
        var subscriptions = new Mock<ISubscriptionService>();
        var settings = new AppSettings();
        using var polling = new BackgroundPollingService(subscriptions.Object, settings);
        var screen = new SubscriptionsViewModel(subscriptions.Object, polling, settings, queue: queue.Object) { ConversionService = _service };

        if (fromChannel)
            await screen.ConvertChannelToPlaylistCommand.ExecuteAsync(new Channel { Id = id, Url = "u", Name = "A" });
        else
            await screen.ConvertPlaylistToChannelCommand.ExecuteAsync(new Playlist { Id = id, Url = "u", Name = "A" });

        await using var ctx = _factory.CreateDbContext();
        var target = fromChannel ? (await ctx.Playlists.SingleAsync()).Id : (await ctx.Channels.SingleAsync(c => c.Name == "A")).Id;
        var expected = new UnlistedSource(fromChannel ? null : target, fromChannel ? target : null, 4);
        SavedLibrarySearch.ToFilter(await ctx.SavedSearches.SingleAsync(s => s.Id == mine)).Should().Be(Of(expected.ChannelId, expected.PlaylistId));
        SavedLibrarySearch.ToFilter(await ctx.SavedSearches.SingleAsync(s => s.Id == other)).Should().Be(fromChannel ? Of(null, id) : Of(id, null));
        var saved = await ctx.DownloadQueue.SingleAsync();
        new UnlistedSource(saved.UnlistedChannelId, saved.UnlistedPlaylistId, saved.UnlistedPosition).Should().Be(expected);
        waiting.Unlisted.Should().Be(expected);
        ordinary.Unlisted.Should().BeNull();
    }

    [Fact]
    public async Task ConvertChannelToPlaylistAndBack_ShouldKeepDontAddVideos()
    {
        int channelId;
        await using (var ctx = _factory.CreateDbContext())
        {
            var channel = new Channel { Url = "https://www.youtube.com/playlist?list=PLnoadds", Name = "Files only", DontAddVideos = true, IsSubscribed = true, CreatedAt = DateTime.UtcNow };
            ctx.Channels.Add(channel);
            await ctx.SaveChangesAsync();
            channelId = channel.Id;
        }

        var playlist = await _service.ConvertChannelToPlaylistAsync(channelId);
        await using (var ctx = _factory.CreateDbContext())
            (await ctx.Playlists.SingleAsync(p => p.Id == playlist.TargetId)).DontAddVideos.Should().BeTrue();

        var back = await _service.ConvertPlaylistToChannelAsync(playlist.TargetId);
        await using (var ctx = _factory.CreateDbContext())
            (await ctx.Channels.SingleAsync(c => c.Id == back.TargetId)).DontAddVideos.Should().BeTrue();
    }

    [Fact]
    public async Task ConvertChannelToPlaylistAndBack_ShouldPreserveVideosAndSettings()
    {
        int channelId;
        await using (var ctx = _factory.CreateDbContext())
        {
            var channel = new Channel
            {
                Url = "https://www.youtube.com/playlist?list=PL123456",
                Name = "Accidental Channel",
                DownloadFolder = @"D:\Archive\Accidental",
                AutoDownload = true,
                AlwaysSimulate = true,
                AutoDelete = true,
                AutoDeleteOlderThanDays = 30,
                VpnRoute = "Direct",
                IsSubscribed = true,
                CreatedAt = DateTime.UtcNow
            };
            ctx.Channels.Add(channel);
            await ctx.SaveChangesAsync();
            channelId = channel.Id;

            ctx.Videos.AddRange(
                new Video { Url = "https://youtu.be/aaaaaaaaaaa", Title = "First", ChannelId = channelId, Status = DownloadStatus.Complete, UploadDate = new DateTime(2026, 1, 1), CreatedAt = DateTime.UtcNow },
                new Video { Url = "https://youtu.be/bbbbbbbbbbb", Title = "Second", ChannelId = channelId, Status = DownloadStatus.Complete, UploadDate = new DateTime(2026, 1, 2), CreatedAt = DateTime.UtcNow });
            await ctx.SaveChangesAsync();
        }

        // Convert Channel -> Playlist
        var toPlaylist = await _service.ConvertChannelToPlaylistAsync(channelId);
        toPlaylist.Success.Should().BeTrue();
        toPlaylist.MovedVideoCount.Should().Be(2);

        await using (var ctx = _factory.CreateDbContext())
        {
            (await ctx.Channels.AnyAsync(c => c.Id == channelId)).Should().BeFalse();
            var playlist = await ctx.Playlists.Include(p => p.PlaylistVideos).SingleAsync(p => p.Id == toPlaylist.TargetId);
            playlist.Name.Should().Be("Accidental Channel");
            playlist.DownloadFolder.Should().Be(@"D:\Archive\Accidental");
            playlist.AutoDownload.Should().BeTrue();
            playlist.AlwaysSimulate.Should().BeTrue();
            playlist.AutoDelete.Should().BeTrue();
            playlist.AutoDeleteOlderThanDays.Should().Be(30);
            playlist.VpnRoute.Should().Be("Direct");
            playlist.IsSubscribed.Should().BeTrue();
            playlist.PlaylistVideos.Select(pv => pv.Position).Order().Should().Equal(1, 2);

            var videos = await ctx.Videos.ToListAsync();
            videos.Should().HaveCount(2);
            videos.Should().OnlyContain(v => v.ChannelId == null);
        }

        // Convert Playlist -> Channel
        var toChannel = await _service.ConvertPlaylistToChannelAsync(toPlaylist.TargetId);
        toChannel.Success.Should().BeTrue();
        toChannel.MovedVideoCount.Should().Be(2);

        await using (var ctx = _factory.CreateDbContext())
        {
            (await ctx.Playlists.AnyAsync(p => p.Id == toPlaylist.TargetId)).Should().BeFalse();
            (await ctx.PlaylistVideos.CountAsync()).Should().Be(0);
            var channel = await ctx.Channels.Include(c => c.Videos).SingleAsync(c => c.Id == toChannel.TargetId);
            channel.Name.Should().Be("Accidental Channel");
            channel.DownloadFolder.Should().Be(@"D:\Archive\Accidental");
            channel.AutoDownload.Should().BeTrue();
            channel.VpnRoute.Should().Be("Direct");
            channel.Videos.Should().HaveCount(2);
        }
    }

    [Fact]
    public async Task ConvertMissingIds_ShouldReturnFailureGracefully()
    {
        (await _service.ConvertChannelToPlaylistAsync(9999)).Success.Should().BeFalse();
        (await _service.ConvertPlaylistToChannelAsync(9999)).Success.Should().BeFalse();
    }

    /// <summary>
    /// Every column both kinds have must survive a conversion in both directions, also one that is added later: a new
    /// one of an unknown type fails here until it gets a value.
    /// </summary>
    [Fact]
    public async Task Convert_ShouldKeepEverySharedColumn()
    {
        int channelId;
        Dictionary<string, object?> expected;
        await using (var ctx = _factory.CreateDbContext())
        {
            var profile = new DownloadProfile { Name = "Small" };
            ctx.DownloadProfiles.Add(profile);
            await ctx.SaveChangesAsync();

            var channel = new Channel { Url = "https://example.com/list", Name = "Name", ChannelId = "PL1" };
            ctx.Channels.Add(channel);
            var entry = ctx.Entry(channel);
            var number = 1;
            foreach (var name in SharedColumns(ctx))
            {
                var property = entry.Property(name);
                var type = Nullable.GetUnderlyingType(property.Metadata.ClrType) ?? property.Metadata.ClrType;
                property.CurrentValue = name switch
                {
                    nameof(Channel.Url) or nameof(Channel.Name) => property.CurrentValue,
                    nameof(Channel.DownloadProfileId) => profile.Id,
                    _ when type == typeof(string) => name + " value",
                    _ when type == typeof(int) => number++,
                    // Not what a new row starts with
                    _ when type == typeof(bool) => !(bool)property.CurrentValue!,
                    _ when type == typeof(DateTime) => new DateTime(2026, 1, number++),
                    _ => throw new InvalidOperationException($"Give {name} ({type.Name}) a test value")
                };
            }

            await ctx.SaveChangesAsync();
            channelId = channel.Id;
            expected = SharedColumns(ctx).ToDictionary(name => name, name => entry.Property(name).CurrentValue);
        }

        expected.Should().ContainKeys("CustomName", "IsFavorite", "DontCheck", "DontDownload", "FeedUrl", "FileNames", "PlaylistStart",
            "PlaylistEnd", "PlaylistItems", "MaxNewDownloads", "ReadList");

        var toPlaylist = await _service.ConvertChannelToPlaylistAsync(channelId);
        await using (var ctx = _factory.CreateDbContext())
        {
            var playlist = await ctx.Playlists.SingleAsync(p => p.Id == toPlaylist.TargetId);
            playlist.PlaylistId.Should().Be("PL1");
            Values(ctx, playlist).Should().BeEquivalentTo(expected);
        }

        var toChannel = await _service.ConvertPlaylistToChannelAsync(toPlaylist.TargetId);
        await using (var ctx = _factory.CreateDbContext())
        {
            var channel = await ctx.Channels.SingleAsync(c => c.Id == toChannel.TargetId);
            channel.ChannelId.Should().Be("PL1");
            Values(ctx, channel).Should().BeEquivalentTo(expected);
        }
    }

    private static List<string> SharedColumns(MakeItOfflineDbContext ctx) =>
        ctx.Model.FindEntityType(typeof(Channel))!.GetProperties().Select(p => p.Name)
            .Intersect(ctx.Model.FindEntityType(typeof(Playlist))!.GetProperties().Select(p => p.Name))
            // Its own number, and the site's ID of a channel against the parent channel of a playlist
            .Except(["Id", "ChannelId"]).ToList();

    private static Dictionary<string, object?> Values(MakeItOfflineDbContext ctx, object row) =>
        SharedColumns(ctx).ToDictionary(name => name, name => ctx.Entry(row).Property(name).CurrentValue);

    [Fact]
    public async Task ConvertChannelToPlaylist_ShouldSayWhichAddressesAreLost()
    {
        var id = await AddAsync(new Channel { Url = "https://example.com/a", Name = "A", ExtraUrls = "https://example.com/b\nhttps://example.com/c" });

        var result = await _service.ConvertChannelToPlaylistAsync(id);

        result.Message.Should().Contain("https://example.com/b").And.Contain("https://example.com/c").And.NotContain("https://example.com/a");
    }

    [Fact]
    public async Task ConvertPlaylistToChannel_ShouldLeaveVideosOfAnotherChannelWithIt()
    {
        var otherId = await AddAsync(new Channel { Url = "https://example.com/other", Name = "Other" });
        int playlistId;
        await using (var ctx = _factory.CreateDbContext())
        {
            var playlist = new Playlist { Url = "https://example.com/list", Name = "Mixed" };
            var theirs = new Video { Url = "https://example.com/1", Title = "Theirs", ChannelId = otherId };
            var own = new Video { Url = "https://example.com/2", Title = "Own" };
            ctx.PlaylistVideos.AddRange(
                new PlaylistVideo { Playlist = playlist, Video = theirs, Position = 1 },
                new PlaylistVideo { Playlist = playlist, Video = own, Position = 2 });
            await ctx.SaveChangesAsync();
            playlistId = playlist.Id;
        }

        var result = await _service.ConvertPlaylistToChannelAsync(playlistId);

        result.MovedVideoCount.Should().Be(1);
        result.Message.Should().Contain(Loc.F("Subscriptions.ConvertVideosStay", 1));
        await using var after = _factory.CreateDbContext();
        (await after.Videos.SingleAsync(v => v.Title == "Theirs")).ChannelId.Should().Be(otherId);
        (await after.Videos.SingleAsync(v => v.Title == "Own")).ChannelId.Should().Be(result.TargetId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConvertIntoAnExistingRow_ShouldKeepTheBlocksOfBothAndItsOwnSettings(bool toPlaylist)
    {
        var channel = new Channel
        {
            Url = "https://example.com/same",
            Name = "C",
            CustomName = "My channel",
            DontCheck = toPlaylist,
            DontDownload = !toPlaylist,
            AutoDelete = toPlaylist,
            PlaylistEnd = toPlaylist ? 5 : null,
            FeedUrl = "https://example.com/feed",
            LastCheckError = "old error"
        };
        var playlist = new Playlist
        {
            Url = channel.Url,
            Name = "P",
            DontCheck = !toPlaylist,
            DontDownload = toPlaylist,
            AutoDelete = !toPlaylist,
            PlaylistEnd = toPlaylist ? null : 5,
            FeedUrl = channel.FeedUrl,
            LastCheckError = "old error"
        };
        if (toPlaylist)
            playlist.PlaylistStart = 3;
        else
            channel.PlaylistStart = 3;
        var channelId = await AddAsync(channel);
        var playlistId = await AddAsync(playlist);

        var result = toPlaylist
            ? await _service.ConvertChannelToPlaylistAsync(channelId)
            : await _service.ConvertPlaylistToChannelAsync(playlistId);

        result.TargetId.Should().Be(toPlaylist ? playlistId : channelId);
        await using var ctx = _factory.CreateDbContext();
        object row = toPlaylist ? await ctx.Playlists.SingleAsync() : await ctx.Channels.SingleAsync();
        var values = Values(ctx, row);
        values["DontCheck"].Should().Be(true);
        values["DontDownload"].Should().Be(true);
        values["AutoDelete"].Should().Be(false, "one of them did not allow its files to be deleted");
        values["PlaylistStart"].Should().Be(3);
        values["PlaylistEnd"].Should().BeNull("the range it had is not mixed with the other one");
        values["CustomName"].Should().Be("My channel");
        values["FeedUrl"].Should().Be("https://example.com/feed");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Convert_ShouldKeepItInItsSchedulesRulesAndCheckSets(bool fromChannel)
    {
        // The IDs of the two kinds differ, so a mix-up shows
        await AddAsync(new Channel { Url = "https://example.com/x", Name = "X" });
        var id = fromChannel
            ? await AddAsync(new Channel { Url = "https://example.com/a", Name = "A" })
            : await AddAsync(new Playlist { Url = "https://example.com/a", Name = "A" });
        await using (var ctx = _factory.CreateDbContext())
        {
            ctx.ScheduledDownloads.Add(new ScheduledDownload
            {
                Name = "Nightly",
                Targets = { new ScheduledDownloadTarget { ChannelId = fromChannel ? id : null, PlaylistId = fromChannel ? null : id } }
            });
            var rule = new DownloadRule { Name = "Only A", ConditionsJson = "[]", ActionsJson = "{}" };
            var scope = new RuleScope();
            (fromChannel ? scope.ChannelIds : scope.PlaylistIds).Add(id);
            rule.SetConditions([new RuleCondition { Type = RuleConditionType.ChannelIs, Value = JsonSerializer.Serialize(scope) }]);
            ctx.DownloadRules.Add(rule);
            await ctx.SaveChangesAsync();
        }

        var set = new SubscriptionCheckProfile(Guid.NewGuid(), "Set", fromChannel ? [id] : [], fromChannel ? [] : [id]);
        var settings = new AppSettings { SubscriptionCheckProfiles = [set] };
        var saver = new Mock<ISettingsService>();
        var service = new SubscriptionConversionService(_factory, settings: settings, settingsService: saver.Object) { ActivityTracker = _activity };

        var result = fromChannel ? await service.ConvertChannelToPlaylistAsync(id) : await service.ConvertPlaylistToChannelAsync(id);

        int? channelId = fromChannel ? null : result.TargetId;
        int? playlistId = fromChannel ? result.TargetId : null;
        await using (var ctx = _factory.CreateDbContext())
        {
            var target = await ctx.Set<ScheduledDownloadTarget>().SingleAsync();
            target.ChannelId.Should().Be(channelId);
            target.PlaylistId.Should().Be(playlistId);
            var scope = JsonSerializer.Deserialize<RuleScope>((await ctx.DownloadRules.SingleAsync()).GetConditions().Single().Value)!;
            scope.ChannelIds.Should().Equal(channelId is int c ? [c] : []);
            scope.PlaylistIds.Should().Equal(playlistId is int p ? [p] : []);
        }

        var saved = settings.SubscriptionCheckProfiles.Should().ContainSingle().Subject;
        saved.Id.Should().Be(set.Id);
        saved.ChannelIds.Should().Equal(channelId is int setChannel ? [setChannel] : []);
        saved.PlaylistIds.Should().Equal(playlistId is int setPlaylist ? [setPlaylist] : []);
        saver.Verify(s => s.SaveSettingsAsync(settings), Times.Once);
    }

    [Fact]
    public async Task ConvertIntoAnExistingRow_ShouldNameItOnceInASchedule()
    {
        var channelId = await AddAsync(new Channel { Url = "https://example.com/a", Name = "A" });
        var playlistId = await AddAsync(new Playlist { Url = "https://example.com/a", Name = "A" });
        await AddAsync(new ScheduledDownload
        {
            Name = "Both",
            Targets = { new ScheduledDownloadTarget { ChannelId = channelId }, new ScheduledDownloadTarget { PlaylistId = playlistId } }
        });

        await _service.ConvertChannelToPlaylistAsync(channelId);

        await using var ctx = _factory.CreateDbContext();
        (await ctx.Set<ScheduledDownloadTarget>().SingleAsync()).PlaylistId.Should().Be(playlistId);
    }

    private async Task<int> AddAsync(object row)
    {
        await using var ctx = _factory.CreateDbContext();
        ctx.Add(row);
        await ctx.SaveChangesAsync();
        return (int)ctx.Entry(row).Property("Id").CurrentValue!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Convert_ShouldKeepWhatWasDownloadedWithoutALibraryRow(bool targetExists)
    {
        const string address = "https://www.youtube.com/playlist?list=PLnoadds";
        int channelId;
        await using (var ctx = _factory.CreateDbContext())
        {
            var channel = new Channel { Url = address, Name = "Files only", DontAddVideos = true, CreatedAt = DateTime.UtcNow };
            ctx.UnlistedDownloads.AddRange(
                new UnlistedDownload { Url = "https://youtu.be/a", Channel = channel },
                new UnlistedDownload { Url = "https://youtu.be/b", Channel = channel });
            if (targetExists)
                ctx.UnlistedDownloads.Add(new UnlistedDownload { Url = "https://youtu.be/a", Playlist = new Playlist { Url = address, Name = "There before", CreatedAt = DateTime.UtcNow } });
            await ctx.SaveChangesAsync();
            channelId = channel.Id;
        }

        async Task<object[]> SavedAsync() => await _factory.CreateDbContext().UnlistedDownloads.OrderBy(d => d.Url)
            .Select(d => (object)new { d.Url, d.ChannelId, d.PlaylistId }).ToArrayAsync();

        var playlist = await _service.ConvertChannelToPlaylistAsync(channelId);
        (await SavedAsync()).Should().BeEquivalentTo(new[] { "https://youtu.be/a", "https://youtu.be/b" }
            .Select(url => new { Url = url, ChannelId = (int?)null, PlaylistId = (int?)playlist.TargetId }));

        var back = await _service.ConvertPlaylistToChannelAsync(playlist.TargetId);
        (await SavedAsync()).Should().BeEquivalentTo(new[] { "https://youtu.be/a", "https://youtu.be/b" }
            .Select(url => new { Url = url, ChannelId = (int?)back.TargetId, PlaylistId = (int?)null }));
    }
}
