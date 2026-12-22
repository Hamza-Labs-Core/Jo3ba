using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Finish recording: an interrupted recording's unfinished file becomes the video's file.</summary>
public sealed class LivestreamRecorderFinishTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly MakeItOfflineDbContext _context;
    private readonly VideoRepository _videos;
    private readonly ObservableCollection<DownloadItem> _items = [];
    private readonly LivestreamRecorder _recorder;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Finish", Guid.NewGuid().ToString("N"));

    public LivestreamRecorderFinishTests()
    {
        Directory.CreateDirectory(_folder);
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _videos = new VideoRepository(new TestDbContextFactory(options));
        var queue = new Mock<IDownloadQueueManager>();
        queue.Setup(q => q.QueueItems).Returns(_items);
        _recorder = new LivestreamRecorder(queue.Object, _videos);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        Directory.Delete(_folder, true);
    }

    private string Write(string name, int size, bool mpegTs = false)
    {
        var bytes = new byte[size];
        if (mpegTs)
        {
            for (var i = 0; i < size; i += 188)
                bytes[i] = 0x47;
        }

        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private Task<Video> AddAsync(string partial) => _videos.AddAsync(new Video
    {
        Url = "https://www.youtube.com/watch?v=finish00001",
        Title = "Talk",
        LiveStatus = VideoLiveStatus.Live,
        LiveRecording = LiveRecordingState.Interrupted,
        PartialFilePath = partial,
        Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Failed,
        CreatedAt = DateTime.UtcNow
    });

    [Fact]
    public async Task Finish_KeepsTheLargestPartOfThisRecording()
    {
        Write("Talk.f299.mp4.part", 5000, mpegTs: true);
        var sound = Write("Talk.f140.m4a.part", 500);
        var other = Write("Talk 2.f299.mp4.part", 9000);
        var video = await AddAsync(sound);
        video.HasUnfinishedRecording.Should().BeTrue();

        var file = await _recorder.FinishAsync(video);

        file.Should().Be(Path.Combine(_folder, "Talk.f299.ts"));
        File.Exists(file).Should().BeTrue();
        File.Exists(other).Should().BeTrue("another video's file is not touched");
        var saved = (await _videos.GetByIdAsync(video.Id))!;
        saved.IsDownloaded.Should().BeTrue();
        saved.FilePath.Should().Be(file);
        saved.FileSizeBytes.Should().Be(5000);
        saved.PartialFilePath.Should().BeNull();
        saved.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        saved.LiveRecording.Should().Be(LiveRecordingState.Complete);
    }

    [Fact]
    public async Task Finish_KeepsTheExtensionOfAFileThatIsNotMpegTs()
    {
        var video = await AddAsync(Write("Talk.mp4.part", 3000));

        (await _recorder.FinishAsync(video)).Should().Be(Path.Combine(_folder, "Talk.mp4"));
    }

    [Fact]
    public async Task Finish_WithoutARecordedFile_ChangesNothing()
    {
        var video = await AddAsync(Path.Combine(_folder, "gone.mp4.part"));

        (await _recorder.FinishAsync(video)).Should().BeNull();
        (await _videos.GetByIdAsync(video.Id))!.IsDownloaded.Should().BeFalse();
    }

    [Fact]
    public async Task Finish_WhileItIsRecorded_IsRefused()
    {
        var part = Write("Talk.mp4.part", 3000);
        var video = await AddAsync(part);
        _items.Add(new DownloadItem { Url = video.Url, Status = MakeItOffline.Avalonia.Models.DownloadStatus.Downloading });

        await _recorder.Invoking(r => r.FinishAsync(video)).Should().ThrowAsync<InvalidOperationException>();
        File.Exists(part).Should().BeTrue();
    }
}
