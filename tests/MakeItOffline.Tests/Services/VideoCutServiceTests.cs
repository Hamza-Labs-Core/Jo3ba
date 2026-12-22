using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Create clips (LI28) and Remove slices (LI29) on a downloaded video, with FFmpeg replaced by a fake that writes the
/// files it is asked for: the clips become library entries in the Video clips view, and removing slices never loses
/// the original.
/// </summary>
public sealed class VideoCutServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cut-{Guid.NewGuid():N}");
    private readonly string _file;
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly FakeMediaTool _tool = new();
    private readonly AppSettings _settings = new();
    private readonly List<string> _shown = [];
    private readonly VideoCutService _service;
    private readonly Video _video;

    private static readonly byte[] Original = [1, 2, 3, 4, 5, 6, 7, 8];

    public VideoCutServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);

        Directory.CreateDirectory(_folder);
        _file = Path.Combine(_folder, "My show.mp4");
        File.WriteAllBytes(_file, Original);

        using (var context = _factory.CreateDbContext())
        {
            _video = new Video
            {
                Url = "https://example.com/watch?v=show",
                Title = "My show",
                FilePath = _file,
                Duration = TimeSpan.FromSeconds(100),
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow,
                Description = "0:00 Intro\n0:30 Main part\n1:35 Outro"
            };
            context.Videos.Add(_video);
            context.SaveChanges();
        }

        _service = new VideoCutService(_factory, _settings, _tool, _ffmpeg) { ShowFile = _shown.Add };
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private async Task<Video> ReloadAsync(int id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.AsNoTracking().SingleAsync(v => v.Id == id);
    }

    [Fact]
    public async Task CreateClips_ShouldWriteEachClipBesideTheVideo_AndAddThemToTheVideoClipsView()
    {
        var result = await _service.CreateClipsAsync(_video,
            [new VideoTimestamp(S(0), S(30), "Intro"), new VideoTimestamp(S(80), null, "")], reEncode: false);

        result.Problems.Should().BeEmpty();
        result.Folder.Should().Be(Path.Combine(_folder, "My show - clips"));
        result.Made.Select(m => Path.GetFileName(m.FilePath)).Should().Equal("01 Intro.mp4", "02 My show (1.20-1.40).mp4");
        result.Made.Should().OnlyContain(m => File.Exists(m.FilePath));
        File.ReadAllBytes(_file).Should().Equal(Original, "making clips leaves the video as it was");

        _ffmpeg.Calls.Should().HaveCount(2);
        _ffmpeg.Calls[0].Should().ContainInOrder("-ss", "0", "-i", _file, "-t", "30", "-c", "copy");
        _ffmpeg.Calls[1].Should().ContainInOrder("-ss", "80", "-i", _file, "-t", "20");

        var repository = new VideoRepository(_factory);
        var clips = await repository.GetPageAsync(LibraryShowFilter.Apply(new LibraryFilter(), LibraryShow.VideoClips, DateTime.UtcNow),
            VideoSortBy.Title, false, 0, 10);
        clips.Select(c => c.Title).Should().Equal("Intro", "My show (1:20-1:40)");
        clips.Should().OnlyContain(c => c.ClipOfVideoId == _video.Id && c.Status == DownloadStatus.Complete && c.IsClip);
        clips.Select(c => c.Duration).Should().Equal(S(30), S(20));
        clips.Select(c => c.Url).Should().OnlyHaveUniqueItems().And.NotContain(_video.Url, "a clip must not be taken for its video");
        (await repository.GetSystemViewCountsAsync()).VideoClips.Should().Be(2);
    }

    [Fact]
    public async Task CreateClips_WhenFFmpegFailsForOne_ShouldKeepTheOthersAndDeleteTheUnfinishedFile()
    {
        _ffmpeg.FailCall = 1;

        var result = await _service.CreateClipsAsync(_video,
            [new VideoTimestamp(S(0), S(10), "Good"), new VideoTimestamp(S(10), S(20), "Bad")], reEncode: true);

        result.Made.Select(m => m.Title).Should().Equal("Good");
        result.Problems.Should().ContainSingle().Which.Should().Be(new CutProblem("Bad", "broken input"));
        File.Exists(Path.Combine(_folder, "My show - clips", "02 Bad.mp4")).Should().BeFalse();
        _ffmpeg.Calls[0].Should().Contain("-crf");
    }

    [Fact]
    public async Task CreateClips_WithoutFFmpegOrFile_ShouldDoNothing()
    {
        _tool.FFmpeg = null;
        (await _service.CreateClipsAsync(_video, [new VideoTimestamp(S(0), S(5), "a")], false)).Problems.Single().Message
            .Should().Contain("FFmpeg was not found");

        _tool.FFmpeg = "ffmpeg";
        var missing = new Video { Id = _video.Id, Url = _video.Url, Title = "x", FilePath = Path.Combine(_folder, "gone.mp4") };
        (await _service.CreateClipsAsync(missing, [new VideoTimestamp(S(0), S(5), "a")], false)).Problems.Single().Message
            .Should().Contain("no file");
        _ffmpeg.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateClips_ShouldUseTheChosenNamesPlaceAndTitle_AndOpenTheFolderWhenAsked()
    {
        _settings.DownloadFolder = Path.Combine(_folder, "downloads");
        _settings.Clips = new ClipSettings
        {
            NameFormat = ClipNameFormat.VideoNumberTitle,
            Destination = ClipDestination.ClipsFolderPerVideo,
            UntitledName = " Part ",
            OpenFolder = true
        };

        var result = await _service.CreateClipsAsync(_video, [new VideoTimestamp(S(0), S(30), "Intro"), new VideoTimestamp(S(30), S(40), "")], false);

        var folder = Path.Combine(_folder, "downloads", "Video clips", "My show");
        result.Folder.Should().Be(folder);
        result.Made.Select(m => m.FilePath).Should().Equal(Path.Combine(folder, "My show 01 Intro.mp4"), Path.Combine(folder, "My show 02 Part.mp4"));
        result.Made[1].Title.Should().Be("Part");
        _shown.Should().Equal(result.Made[0].FilePath);
    }

    [Fact]
    public async Task CreateClips_BesideTheVideoWithTheSameName_ShouldNeverReplaceTheVideo()
    {
        _settings.Clips = new ClipSettings { NameFormat = ClipNameFormat.Title, Destination = ClipDestination.WithVideo };

        var result = await _service.CreateClipsAsync(_video, [new VideoTimestamp(S(0), S(30), "My show")], false);

        result.Made.Single().FilePath.Should().Be(Path.Combine(_folder, "My show (2).mp4"));
        File.ReadAllBytes(_file).Should().Equal(Original);
        _shown.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateClips_Stopped_ShouldKeepTheClipsThatAreDoneInTheLibrary_AndDeleteTheUnfinishedOne()
    {
        using var cancel = new CancellationTokenSource();
        _ffmpeg.OnCall = () => { if (_ffmpeg.Calls.Count == 2) cancel.Cancel(); };

        var result = await _service.CreateClipsAsync(_video,
            [new VideoTimestamp(S(0), S(10), "One"), new VideoTimestamp(S(10), S(20), "Two"), new VideoTimestamp(S(20), S(30), "Three")],
            false, null, cancel.Token);

        result.Made.Select(m => m.Title).Should().Equal("One");
        result.Problems.Should().ContainSingle().Which.Message.Should().Be("Stopped after 1 of 3 clips.");
        (await ReloadAsync(result.Made[0].VideoId)).FilePath.Should().Be(result.Made[0].FilePath);
        Directory.GetFiles(result.Folder!).Select(f => Path.GetFileName(f)).Should().Equal("01 One.mp4");
    }

    [Fact]
    public async Task SplitDownload_ShouldCutAtTheSitesChapters_OnlyOnce()
    {
        _settings.Clips = new ClipSettings { ExactCuts = true, OpenFolder = true };

        var first = await _service.SplitDownloadAsync(_video, [new VideoTimestamp(S(0), S(50), "First half"), new VideoTimestamp(S(50), null, "Second half")]);

        first!.Made.Select(m => m.Title).Should().Equal("First half", "Second half");
        _ffmpeg.Calls.Should().OnlyContain(c => c.Contains("-crf"));
        _shown.Should().BeEmpty("many downloads would open many folders");

        (await _service.SplitDownloadAsync(_video, [new VideoTimestamp(S(0), S(50), "First half")])).Should().BeNull("its clips are still there");
        foreach (var clip in first.Made)
            File.Delete(clip.FilePath);
        (await _service.SplitDownloadAsync(_video, [])).Should().NotBeNull("the clips are gone, and the description has times");
    }

    [Fact]
    public async Task SplitDownload_ShouldPreferSavedTimestamps_AndDoNothingWithoutAny()
    {
        _video.Timestamps = VideoTimestamps.Serialize([new VideoTimestamp(S(5), S(15), "Mine")]);
        (await _service.SplitDownloadAsync(_video, [new VideoTimestamp(S(0), S(50), "Site")]))!.Made.Single().Title.Should().Be("Mine");

        _video.Timestamps = null;
        _video.Description = "no times here";
        _video.Id = 999;
        (await _service.SplitDownloadAsync(_video, [])).Should().BeNull();
    }

    [Fact]
    public async Task SavedSlices_ShouldStayWithTheVideo_UntilTheyAreCutOut()
    {
        await _service.SaveSlicesAsync(_video.Id, [new VideoTimestamp(S(0), S(10), "advert")]);
        _video.Slices = (await ReloadAsync(_video.Id)).Slices;
        VideoTimestamps.Deserialize(_video.Slices).Should().Equal(new VideoTimestamp(S(0), S(10), "advert"));

        _ffmpeg.FailCall = 0;
        (await _service.RemoveSlicesAsync(_video, VideoTimestamps.Deserialize(_video.Slices), false)).Succeeded.Should().BeFalse();
        (await ReloadAsync(_video.Id)).Slices.Should().NotBeNull("nothing was cut");

        _ffmpeg.FailCall = null;
        (await _service.RemoveSlicesAsync(_video, VideoTimestamps.Deserialize(_video.Slices), false)).Succeeded.Should().BeTrue();
        (await ReloadAsync(_video.Id)).Slices.Should().BeNull("the times would now cut something else");
        _video.Slices.Should().BeNull();

        await _service.SaveSlicesAsync(_video.Id, []);
        (await ReloadAsync(_video.Id)).Slices.Should().BeNull();
    }

    [Fact]
    public void SponsorBlockParts_ShouldBeReadFromTheInfoJson_WithoutSinglePoints()
    {
        const string json = """
            {"chapters":[{"start_time":0,"end_time":5,"title":"x"}],
             "sponsorblock_chapters":[{"start_time":3.5,"end_time":9,"title":"Sponsor","category":"sponsor"},
                                      {"start_time":20,"end_time":20,"title":"Highlight","type":"poi"}]}
            """;
        VideoTimestamps.SponsorBlockFromInfoJson(json).Should().Equal(new VideoTimestamp(S(3.5), S(9), "Sponsor"));
        VideoTimestamps.SponsorBlockFromInfoJson("{}").Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveSlices_ShouldCutEachKeptPart_JoinThem_AndReplaceTheVideo()
    {
        var result = await _service.RemoveSlicesAsync(_video,
            [new VideoTimestamp(S(0), S(10), "intro"), new VideoTimestamp(S(80), S(90), "advert")], reEncode: false);

        result.Succeeded.Should().BeTrue(result.Message);
        result.Removed.Should().Be(S(20));
        result.NewDuration.Should().Be(S(80));

        _ffmpeg.Calls.Should().HaveCount(3, "two kept parts, then the join");
        _ffmpeg.Calls[0].Should().ContainInOrder("-ss", "10", "-i", _file, "-t", "70");
        _ffmpeg.Calls[1].Should().ContainInOrder("-ss", "90", "-i", _file);
        _ffmpeg.Calls[1].Should().NotContain("-t", "the last part runs to the end");
        _ffmpeg.Calls[2].Should().ContainInOrder("-f", "concat");
        _ffmpeg.ConcatLists.Single().Should().Contain("part001.mp4").And.Contain("part002.mp4");

        File.ReadAllBytes(_file).Should().Equal(FakeFfmpeg.Written, "the joined file took the video's place");
        Directory.GetFileSystemEntries(_folder).Select(f => Path.GetFileName(f)).Should().Equal("My show.mp4");

        var stored = await ReloadAsync(_video.Id);
        stored.Duration.Should().Be(S(80));
        stored.FileSizeBytes.Should().Be(FakeFfmpeg.Written.Length);
        VideoTimestamps.Deserialize(stored.Timestamps).Select(t => (t.Start, t.Title)).Should().Equal(
            (S(20), "Main part"), (S(75), "Outro"));
    }

    [Fact]
    public async Task RemoveSlices_OneKeptPart_ShouldNotJoin()
    {
        var result = await _service.RemoveSlicesAsync(_video, [new VideoTimestamp(S(0), S(30), "")], reEncode: true);

        result.Succeeded.Should().BeTrue(result.Message);
        _ffmpeg.Calls.Should().ContainSingle().Which.Should().NotContain("-t", "the part runs to the end");
    }

    [Fact]
    public async Task RemoveSlices_WhenFFmpegFails_ShouldLeaveTheVideoAsItWas()
    {
        _ffmpeg.FailCall = 1;

        var result = await _service.RemoveSlicesAsync(_video,
            [new VideoTimestamp(S(10), S(20), ""), new VideoTimestamp(S(40), S(50), "")], reEncode: false);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("broken input");
        File.ReadAllBytes(_file).Should().Equal(Original);
        Directory.GetFileSystemEntries(_folder).Select(f => Path.GetFileName(f)).Should().Equal("My show.mp4");
        (await ReloadAsync(_video.Id)).Duration.Should().Be(S(100));
    }

    [Fact]
    public async Task RemoveSlices_WhenTheNewFileCannotTakeThePlace_ShouldPutTheOriginalBack()
    {
        var moves = 0;
        _service.MoveFile = (from, to) =>
        {
            if (++moves == 2)
                throw new IOException("in use");
            File.Move(from, to);
        };

        var result = await _service.RemoveSlicesAsync(_video, [new VideoTimestamp(S(0), S(10), "")], reEncode: false);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("in use");
        File.ReadAllBytes(_file).Should().Equal(Original);
        Directory.GetFileSystemEntries(_folder).Select(f => Path.GetFileName(f)).Should().Equal("My show.mp4");
    }

    [Fact]
    public async Task RemoveSlices_WhenTheVideoCannotBeMovedAside_ShouldChangeNothing()
    {
        _service.MoveFile = (_, _) => throw new UnauthorizedAccessException("locked");

        var result = await _service.RemoveSlicesAsync(_video, [new VideoTimestamp(S(0), S(10), "")], reEncode: false);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("locked");
        File.ReadAllBytes(_file).Should().Equal(Original);
    }

    [Fact]
    public async Task RemoveSlices_CoveringTheWholeVideo_OrNothing_ShouldBeRefused()
    {
        (await _service.RemoveSlicesAsync(_video, [new VideoTimestamp(S(0), S(100), "")], false)).Message
            .Should().Contain("whole video");
        (await _service.RemoveSlicesAsync(_video, [new VideoTimestamp(S(200), S(300), "")], false)).Message
            .Should().Contain("at least one slice");
        _ffmpeg.Calls.Should().BeEmpty();
        File.ReadAllBytes(_file).Should().Equal(Original);
    }

    [Fact]
    public async Task RemoveSlices_WithoutAKnownLength_ShouldProbeIt()
    {
        var unknown = await ReloadAsync(_video.Id);
        unknown.Duration = null;
        _tool.Duration = S(50);

        var result = await _service.RemoveSlicesAsync(unknown, [new VideoTimestamp(S(40), S(60), "")], false);

        result.Succeeded.Should().BeTrue(result.Message);
        result.NewDuration.Should().Be(S(40));

        _tool.Duration = null;
        unknown.Duration = null;
        (await _service.RemoveSlicesAsync(unknown, [new VideoTimestamp(S(0), S(5), "")], false)).Message
            .Should().Contain("not known");
    }

    [Fact]
    public async Task SaveTimestamps_ShouldStoreThem_AndNullForgetsThem()
    {
        await _service.SaveTimestampsAsync(_video.Id, [new VideoTimestamp(S(5), null, "Start")]);
        VideoTimestamps.Deserialize((await ReloadAsync(_video.Id)).Timestamps).Single().Title.Should().Be("Start");

        await _service.SaveTimestampsAsync(_video.Id, null);
        (await ReloadAsync(_video.Id)).Timestamps.Should().BeNull();
    }

    [Fact]
    public async Task Cancelling_ShouldStopAndLeaveTheVideo()
    {
        using var cancel = new CancellationTokenSource();
        _ffmpeg.OnCall = cancel.Cancel;

        var act = () => _service.RemoveSlicesAsync(_video, [new VideoTimestamp(S(10), S(20), "")], false, null, cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.ReadAllBytes(_file).Should().Equal(Original);
        Directory.GetFileSystemEntries(_folder).Select(f => Path.GetFileName(f)).Should().Equal("My show.mp4");
    }

    /// <summary>Writes the output file FFmpeg is asked for; can fail one call (counted from 0).</summary>
    private sealed class FakeFfmpeg : IFfmpegProcessRunner
    {
        public static readonly byte[] Written = [9, 9, 9];

        public List<IReadOnlyList<string>> Calls { get; } = [];
        public List<string> ConcatLists { get; } = [];
        public int? FailCall { get; set; }
        public Action? OnCall { get; set; }

        public Task<FfmpegRunResult> RunAsync(string ffmpeg, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            var index = Calls.Count;
            Calls.Add(arguments);
            OnCall?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();

            var output = arguments[^1];
            File.WriteAllBytes(output, Written);
            if (arguments.Contains("concat"))
                ConcatLists.Add(File.ReadAllText(arguments[arguments.ToList().IndexOf("-i") + 1]));

            return Task.FromResult(index == FailCall ? new FfmpegRunResult(1, "broken input") : new FfmpegRunResult(0, string.Empty));
        }
    }

    private sealed class FakeMediaTool : ISplitMediaTool
    {
        public string? FFmpeg { get; set; } = "ffmpeg";
        public TimeSpan? Duration { get; set; }

        public bool IsFFmpegAvailable(string? configuredFFmpegPath) => FFmpeg != null;
        public string? ResolveFFmpegExecutable(string? configuredFFmpegPath) => FFmpeg;
        public string? ResolveFFprobeExecutable(string? configuredFFmpegPath) => FFmpeg;

        public Task<MediaStreamSummary?> ProbeAsync(string filePath, string? configuredFFmpegPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<MediaStreamSummary?>(Duration is { } d ? new MediaStreamSummary(true, true, "h264", "aac", 640, 360, d) : null);

        public Task<SplitMuxResult> MuxAsync(string videoPath, string audioPath, string outputPath, string? configuredFFmpegPath,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
