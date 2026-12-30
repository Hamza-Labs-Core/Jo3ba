using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Videos moved to a channel or playlist by hand, with their files (Tartube: drag a video onto one).</summary>
public sealed class SourceVideoMoverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "MoveToSource", Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly SourceVideoMover _mover;

    public SourceVideoMoverTests()
    {
        Directory.CreateDirectory(_root);
        _connection.Open();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options);
        using var context = _factory.CreateDbContext();
        context.Database.EnsureCreated();
        _mover = new SourceVideoMover(_factory, () => _root, Moq.Mock.Of<ILoggerService>());
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_root, true);
    }

    private string At(string name) => Path.GetFullPath(Path.Combine(_root, name));

    private string Write(string name, string text = "media")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
        return At(name);
    }

    private int Save<T>(T entity, Func<T, int> id) where T : class
    {
        using var context = _factory.CreateDbContext();
        context.Add(entity);
        context.SaveChanges();
        return id(entity);
    }

    private int Channel(string name) =>
        Save(new Channel { Name = name, Url = "https://www.youtube.com/@" + name, DownloadFolder = At(name) }, c => c.Id);

    private int Playlist(string name) =>
        Save(new Playlist { Name = name, Url = "https://www.youtube.com/playlist?list=" + name, DownloadFolder = At(name) }, p => p.Id);

    private int Downloaded(string file, int? channel, Action<Video>? change = null)
    {
        var video = new Video
        {
            Title = Path.GetFileNameWithoutExtension(file),
            Url = "https://www.youtube.com/watch?v=" + Guid.NewGuid().ToString("N")[..11],
            FilePath = file,
            Status = DownloadStatus.Complete,
            ChannelId = channel,
            ListRank = 3
        };
        change?.Invoke(video);
        return Save(video, v => v.Id);
    }

    private Video Get(int id)
    {
        using var context = _factory.CreateDbContext();
        return context.Videos.AsNoTracking().Include(v => v.PlaylistVideos).Single(v => v.Id == id);
    }

    [Fact]
    public async Task ToAChannel_TheVideoLeavesTheOldOne_AndItsFilesGoAlong()
    {
        var (old, target) = (Channel("Old"), Channel("New"));
        var thumbnail = Write("Old/Talk.jpg");
        var id = Downloaded(Write("Old/Talk.mp4"), old, v => v.ThumbnailFilePath = thumbnail);
        var gone = Downloaded("", old, v => (v.Status, v.FilePath) = (DownloadStatus.Queued, null));

        var result = await _mover.MoveToChannelAsync([id, gone, id], target);

        (result.Moved, result.There, result.Problems.Count).Should().Be((2, 0, 0));
        var video = Get(id);
        (video.ChannelId, video.ListRank, video.FilePath, video.ThumbnailFilePath).Should().Be((target, null, At("New/Talk.mp4"), At("New/Talk.jpg")));
        File.Exists(At("New/Talk.mp4")).Should().BeTrue();
        Directory.GetFiles(At("Old")).Should().BeEmpty();
        Get(gone).ChannelId.Should().Be(target, "a video that is not downloaded moves too");

        (await _mover.MoveToChannelAsync([id], target)).There.Should().Be(1);
    }

    [Fact]
    public async Task AVideoGoneFromItsOldList_IsNotMissingInTheNewChannel()
    {
        var id = Downloaded(Write("Old/Talk.mp4"), Channel("Old"), v =>
            (v.IsMissing, v.MissingReason, v.MissingDetectedAt) = (true, MissingVideoDetector.RemovedFromListReason, DateTime.UtcNow));

        await _mover.MoveToChannelAsync([id], Channel("New"));

        Get(id).IsMissing.Should().BeFalse();
    }

    [Fact]
    public async Task VideosWhoseFilesCannotMove_StayAsTheyWere_AndTheOthersMove()
    {
        var (old, target) = (Channel("Old"), Channel("New"));
        var taken = Downloaded(Write("Old/Taken.mp4", "mine"), old);
        Write("New/Taken.mp4", "other");
        var away = Downloaded(At("Unplugged/Away.mp4"), old);
        var busy = Downloaded(Write("Old/Busy.mp4"), old, v => v.Status = DownloadStatus.Downloading);
        var fine = Downloaded(Write("Old/Fine.mp4"), old);

        var result = await _mover.MoveToChannelAsync([taken, away, busy, fine], target);

        result.Moved.Should().Be(1);
        result.Problems.Should().HaveCount(3).And.Contain(p => p.StartsWith("Away: ") && p.Contains("Unplugged"));
        foreach (var id in new[] { taken, away, busy })
            (Get(id).ChannelId, Get(id).ListRank).Should().Be((old, 3));
        File.ReadAllText(At("Old/Taken.mp4")).Should().Be("mine");
        File.ReadAllText(At("New/Taken.mp4")).Should().Be("other", "no file is overwritten");
        Get(fine).ChannelId.Should().Be(target);
    }

    [Fact]
    public async Task ToAPlaylist_TheVideoStaysInItsChannel_AndOnlyFilesWithoutOneMove()
    {
        var (channel, playlist) = (Channel("Old"), Playlist("List"));
        var inChannel = Downloaded(Write("Old/Talk.mp4"), channel);
        var alone = Downloaded(Write("Alone.mp4"), null);

        (await _mover.AddToPlaylistAsync([inChannel, alone], playlist)).Moved.Should().Be(2);
        (await _mover.AddToPlaylistAsync([inChannel], playlist)).There.Should().Be(1);

        (Get(inChannel).ChannelId, Get(inChannel).FilePath, Get(inChannel).ListRank).Should().Be((channel, At("Old/Talk.mp4"), 3));
        Get(alone).FilePath.Should().Be(At("List/Alone.mp4"));
        new[] { inChannel, alone }.Select(id => Get(id).PlaylistVideos.Single()).Should()
            .OnlyContain(p => p.AddedByHand).And.Subject.Select(p => p.Position).Should().Equal(0, 1);
    }

    [Fact]
    public async Task AChannelOrPlaylistThatIsGone_IsSaid()
    {
        var id = Downloaded(Write("Talk.mp4"), null);
        await _mover.Awaiting(m => m.MoveToChannelAsync([id], 99)).Should().ThrowAsync<InvalidOperationException>();
        await _mover.Awaiting(m => m.AddToPlaylistAsync([id], 99)).Should().ThrowAsync<InvalidOperationException>();
        File.Exists(At("Talk.mp4")).Should().BeTrue();
    }
}
