using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
        _service = new SubscriptionConversionService(_factory);
    }

    public void Dispose() => _connection.Dispose();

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
}
