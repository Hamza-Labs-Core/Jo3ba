using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The Timestamps, Create clips and Remove slices windows: what they start from, what they refuse, and what they ask
/// the cutting service to do.
/// </summary>
public sealed class VideoCutViewModelTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"cutvm-{Guid.NewGuid():N}.mp4");
    private readonly FakeCutService _service = new();

    public VideoCutViewModelTests() => File.WriteAllBytes(_file, [1]);

    public void Dispose() => File.Delete(_file);

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private Video NewVideo(string? description = "0:00 Intro\n1:00 Middle\n2:00 End", string? file = "") => new()
    {
        Id = 7,
        Url = "https://example.com/v",
        Title = "A video",
        FilePath = file == "" ? _file : file,
        Duration = S(150),
        Description = description
    };

    [Fact]
    public void Clips_ShouldStartFromTheTimestamps_EachToTheNext()
    {
        var vm = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Clips);

        vm.Text.Should().Be("0:00-1:00 Intro\n1:00-2:00 Middle\n2:00-2:30 End");
        vm.IsClips.Should().BeTrue();
        vm.RunCommand.CanExecute(null).Should().BeTrue();
        vm.StatusText.Should().BeEmpty();
    }

    [Fact]
    public void Slices_ShouldStartEmpty_AndInsertTimestampsFillsThem()
    {
        var vm = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Slices);
        vm.Text.Should().BeEmpty();
        vm.IsSlices.Should().BeTrue();

        vm.InsertTimestampsCommand.Execute(null);

        vm.Text.Should().StartWith("0:00-1:00 Intro");
    }

    [Fact]
    public void InsertTimestamps_WithNone_ShouldSaySo()
    {
        var vm = new VideoCutViewModel(NewVideo(description: null), _service, VideoCutMode.Slices);

        vm.InsertTimestampsCommand.Execute(null);

        vm.HasError.Should().BeTrue();
        vm.ErrorMessage.Should().Contain("no timestamps");
    }

    [Fact]
    public void WithoutAFileOrFFmpeg_CreateShouldBeOff_AndSayWhy()
    {
        var noFile = new VideoCutViewModel(NewVideo(file: null), _service, VideoCutMode.Clips);
        noFile.RunCommand.CanExecute(null).Should().BeFalse();
        noFile.StatusText.Should().Contain("no file");

        _service.FFmpeg = false;
        var noFFmpeg = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Clips);
        noFFmpeg.RunCommand.CanExecute(null).Should().BeFalse();
        noFFmpeg.StatusText.Should().Contain("FFmpeg");
    }

    [Fact]
    public async Task CreateClips_ShouldPassTheClipsWithEnds_AndReportWhatWasMade()
    {
        var vm = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Clips) { Text = "0:10 First\n1:00-1:10 Second", ReEncode = true };

        await vm.RunCommand.ExecuteAsync(null);

        _service.Clips.Should().Equal(new VideoTimestamp(S(10), S(60), "First"), new VideoTimestamp(S(60), S(70), "Second"));
        _service.ReEncode.Should().BeTrue();
        vm.Changed.Should().BeTrue();
        vm.StatusText.Should().Be("Made 2 clips in clips folder. They are in the Video clips view.");
        vm.HasError.Should().BeFalse();
        vm.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task Run_WithLinesThatAreNotTimes_ShouldNotCut()
    {
        var vm = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Clips) { Text = "0:10 Fine\nlater" };

        await vm.RunCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("Line 2 is not a timestamp: later");
        _service.Clips.Should().BeNull();
    }

    [Fact]
    public async Task RemoveSlices_ShouldNeedAnEndForEverySlice()
    {
        var vm = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Slices) { Text = "0:00-0:10 Intro\n1:30 Advert" };

        await vm.RunCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("The slice at 1:30 needs an end, such as 1:30-…");
        _service.Slices.Should().BeNull();
    }

    [Fact]
    public async Task RemoveSlices_ShouldReportTheNewLength_OrThatNothingChanged()
    {
        var vm = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Slices) { Text = "0:00-0:10 Intro" };

        await vm.RunCommand.ExecuteAsync(null);

        _service.Slices.Should().Equal(new VideoTimestamp(S(0), S(10), "Intro"));
        vm.Changed.Should().BeTrue();
        vm.StatusText.Should().Be("Removed 0:10 from the video. It is now 2:20 long.");
        vm.Text.Should().BeEmpty();

        _service.SlicesResult = SlicesResult.Failed("disk full");
        var failed = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Slices) { Text = "0:00-0:10" };
        await failed.RunCommand.ExecuteAsync(null);
        failed.Changed.Should().BeFalse();
        failed.ErrorMessage.Should().Be("disk full");
        failed.StatusText.Should().Be("The video was not changed.");
    }

    [Fact]
    public async Task Slices_ShouldBeSavedWithTheVideo_AndBeThereNextTime()
    {
        var video = NewVideo();
        var vm = new VideoCutViewModel(video, _service, VideoCutMode.Slices) { Text = "0:10 no end" };
        await vm.SaveSlicesCommand.ExecuteAsync(null);
        vm.HasError.Should().BeTrue();
        _service.SavedSlices.Should().BeNull();

        vm.Text = "0:10-0:20 Advert";
        await vm.SaveSlicesCommand.ExecuteAsync(null);
        _service.SavedSlices.Should().Equal(new VideoTimestamp(S(10), S(20), "Advert"));
        vm.HasError.Should().BeFalse();
        vm.Changed.Should().BeFalse("the file is as it was");
        new VideoCutViewModel(video, _service, VideoCutMode.Slices).Text.Should().Be("0:10-0:20 Advert");

        vm.Text = "";
        await vm.SaveSlicesCommand.ExecuteAsync(null);
        video.Slices.Should().BeNull();
    }

    [Fact]
    public void InsertSponsorBlock_ShouldAddThePartsOnce_KeepingWhatIsWritten()
    {
        var json = Path.ChangeExtension(_file, ".info.json");
        var vm = new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Slices) { Text = "0:00-0:05 Mine" };
        vm.InsertSponsorBlockCommand.Execute(null);
        vm.ErrorMessage.Should().Contain("no SponsorBlock parts");
        try
        {
            File.WriteAllText(json, """{"sponsorblock_chapters":[{"start_time":10,"end_time":20,"title":"Sponsor"}]}""");
            vm.InsertSponsorBlockCommand.Execute(null);
            vm.InsertSponsorBlockCommand.Execute(null);
            vm.Text.Should().Be("0:00-0:05 Mine\n0:10-0:20 Sponsor");
            vm.HasError.Should().BeFalse();
        }
        finally
        {
            File.Delete(json);
        }
    }

    [Fact]
    public void ExactCuts_ShouldStartAsSettingsSay()
    {
        _service.ExactCuts = true;
        new VideoCutViewModel(NewVideo(), _service, VideoCutMode.Clips).ReEncode.Should().BeTrue();
    }

    [Fact]
    public void Timestamps_ShouldShowWhereTheyCameFrom_AndReadAgain()
    {
        var vm = new VideoTimestampsViewModel(NewVideo(), _service);

        vm.Text.Should().Be("0:00 Intro\n1:00 Middle\n2:00 End");
        vm.SourceText.Should().Be("3 timestamps from the description (not saved yet)");

        vm.Text = string.Empty;
        vm.ReadDescriptionCommand.Execute(null);
        vm.Text.Should().StartWith("0:00 Intro");

        vm.ReadChaptersCommand.Execute(null);
        vm.ErrorMessage.Should().Be("The video's .info.json has no chapters.");
    }

    [Fact]
    public async Task Timestamps_Save_ShouldStoreThemSorted_AndClose()
    {
        var video = NewVideo();
        var vm = new VideoTimestampsViewModel(video, _service) { Text = "2:00 Later\n0:30 Earlier" };
        var closed = false;
        vm.CloseRequested += (_, _) => closed = true;

        await vm.SaveCommand.ExecuteAsync(null);

        _service.SavedTimestamps.Should().Equal(new VideoTimestamp(S(30), null, "Earlier"), new VideoTimestamp(S(120), null, "Later"));
        vm.Saved.Should().BeTrue();
        closed.Should().BeTrue();
        new VideoTimestampsViewModel(video, _service).SourceText.Should().Be("2 saved timestamps");
    }

    [Fact]
    public async Task Timestamps_Save_WithABadLine_ShouldKeepTheWindowOpen()
    {
        var vm = new VideoTimestampsViewModel(NewVideo(), _service) { Text = "x\ny\nz\nw\n1:00 ok" };

        await vm.SaveCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("Line 1 is not a timestamp: x\nLine 2 is not a timestamp: y\nLine 3 is not a timestamp: z\n…and 1 more");
        vm.Saved.Should().BeFalse();
        _service.SavedTimestamps.Should().BeNull();
    }

    [Fact]
    public void VideoClips_ShouldComeJustBeforeTemporary()
    {
        var views = SystemViewItem.CreateAll();

        views[^2].Show.Should().Be(LibraryShow.VideoClips);
        views[^2].AutomationName.Should().Be("Video clips view");
        views[^1].Show.Should().Be(LibraryShow.Temporary);
        LibraryShowFilter.Apply(new LibraryFilter(), LibraryShow.VideoClips, DateTime.UtcNow).ClipsOnly.Should().BeTrue();
        LibraryShowFilter.Apply(new LibraryFilter { ClipsOnly = true }, LibraryShow.All, DateTime.UtcNow).IsEmpty.Should().BeTrue();
    }

    private sealed class FakeCutService : IVideoCutService
    {
        public bool FFmpeg { get; set; } = true;
        public IReadOnlyList<VideoTimestamp>? SavedTimestamps { get; private set; }
        public IReadOnlyList<VideoTimestamp>? Clips { get; private set; }
        public IReadOnlyList<VideoTimestamp>? Slices { get; private set; }
        public bool ReEncode { get; private set; }
        public SlicesResult SlicesResult { get; set; } = new(true, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(140));

        public bool IsFFmpegAvailable() => FFmpeg;

        public bool ExactCuts { get; set; }
        public IReadOnlyList<VideoTimestamp>? SavedSlices { get; private set; }

        public Task SaveSlicesAsync(int videoId, IReadOnlyList<VideoTimestamp>? slices)
        {
            SavedSlices = slices;
            return Task.CompletedTask;
        }

        public Task<string?> CutPartAsync(string source, TimeSpan start, TimeSpan? end, string output, bool reEncode, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ClipsResult?> SplitDownloadAsync(Video video, IReadOnlyList<VideoTimestamp> chapters, CancellationToken cancellationToken = default) =>
            Task.FromResult<ClipsResult?>(null);

        public Task SaveTimestampsAsync(int videoId, IReadOnlyList<VideoTimestamp>? timestamps)
        {
            SavedTimestamps = timestamps;
            return Task.CompletedTask;
        }

        public Task<TimeSpan?> GetDurationAsync(Video video, CancellationToken cancellationToken = default) => Task.FromResult(video.Duration);

        public Task<ClipsResult> CreateClipsAsync(Video video, IReadOnlyList<VideoTimestamp> clips, bool reEncode,
            IProgress<string>? progress = null, CancellationToken cancellationToken = default)
        {
            Clips = clips;
            ReEncode = reEncode;
            var made = clips.Select((c, i) => new MadeClip(100 + i, c.Title, $"clip{i}.mp4", new TimeRange(c.Start, c.End ?? c.Start))).ToList();
            return Task.FromResult(new ClipsResult(made, [], "clips folder"));
        }

        public Task<SlicesResult> RemoveSlicesAsync(Video video, IReadOnlyList<VideoTimestamp> slices, bool reEncode,
            IProgress<string>? progress = null, CancellationToken cancellationToken = default)
        {
            Slices = slices;
            ReEncode = reEncode;
            return Task.FromResult(SlicesResult);
        }
    }
}
