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
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly MakeItOfflineDbContext _context;
    private readonly VideoRepository _videos;
    private readonly ObservableCollection<DownloadItem> _items = [];
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly LivestreamRecorder _recorder;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Finish", Guid.NewGuid().ToString("N"));

    public LivestreamRecorderFinishTests()
    {
        Directory.CreateDirectory(_folder);
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _videos = new VideoRepository(new TestDbContextFactory(options));
        _queue.Setup(q => q.QueueItems).Returns(_items);
        _recorder = new LivestreamRecorder(_queue.Object, _videos);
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
    public async Task Finish_JoinsThePictureAndTheSound()
    {
        var picture = Write("Talk.f299.mp4.part", 5000);
        var sound = Write("Talk.f140.m4a.part", 500);
        var video = await AddAsync(sound);
        var joiner = new Mock<ISplitMediaTool>();
        joiner.Setup(j => j.ProbeAsync(picture, "ffmpeg", It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new MediaStreamSummary(true, false, "h264", null, 1, 1, null));
        joiner.Setup(j => j.ProbeAsync(sound, "ffmpeg", It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new MediaStreamSummary(false, true, null, "aac", null, null, null));
        joiner.Setup(j => j.MuxAsync(picture, sound, It.IsAny<string>(), "ffmpeg", It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync((string _, string _, string target, string? _, System.Threading.CancellationToken _) =>
            {
                File.WriteAllText(target, "joined");
                return new SplitMuxResult(true, null);
            });
        var recorder = new LivestreamRecorder(_queue.Object, _videos, new AppSettings { FFmpegPath = "ffmpeg" }, joiner.Object);

        (await recorder.FinishAsync(video)).Should().Be(Path.Combine(_folder, "Talk.mkv"));

        Directory.GetFiles(_folder).Should().ContainSingle("both parts are in the joined file");
        (await _videos.GetByIdAsync(video.Id))!.FilePath.Should().Be(Path.Combine(_folder, "Talk.mkv"));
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
