using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class ExternalPlayerTests
{
    private static readonly string[] OneFile = ["/videos/a b.mp4"];

    [Theory]
    [InlineData(null, new string[0])]
    [InlineData("   ", new string[0])]
    [InlineData("{file}", new[] { "{file}" })]
    [InlineData("--fs  --volume=50 {file}", new[] { "--fs", "--volume=50", "{file}" })]
    [InlineData("--title \"My video\" {file}", new[] { "--title", "My video", "{file}" })]
    [InlineData("--sub-file='a b.srt'", new[] { "--sub-file=a b.srt" })]
    [InlineData("\"\" x", new[] { "", "x" })]
    public void SplitArguments_ShouldSplitLikeACommandLine(string? arguments, string[] expected)
    {
        ExternalPlayer.SplitArguments(arguments).Should().Equal(expected);
    }

    [Theory]
    [InlineData("--fs \"{file}")]
    [InlineData("'oops")]
    public void SplitArguments_ShouldRefuseAnOpenQuote(string arguments)
    {
        ExternalPlayer.SplitArguments(arguments).Should().BeNull();
    }

    [Fact]
    public void BuildArguments_ShouldPutTheFileWhereThePlaceholderIs()
    {
        ExternalPlayer.BuildArguments("--fs {file} --loop", OneFile)
            .Should().Equal("--fs", "/videos/a b.mp4", "--loop");
    }

    [Fact]
    public void BuildArguments_ShouldPassEveryFileForAPlaceholderOnItsOwn()
    {
        ExternalPlayer.BuildArguments("{file}", ["/v/1.mp4", "/v/2.mp4"])
            .Should().Equal("/v/1.mp4", "/v/2.mp4");
    }

    [Fact]
    public void BuildArguments_ShouldPutTheFirstFileInsideAnArgument()
    {
        ExternalPlayer.BuildArguments("--play={file}", ["/v/1.mp4", "/v/2.mp4"])
            .Should().Equal("--play=/v/1.mp4");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("--fs")]
    public void BuildArguments_ShouldPutTheFilesLastWithoutAPlaceholder(string? arguments)
    {
        var expected = ExternalPlayer.SplitArguments(arguments)!.Concat(new[] { "/v/1.mp4", "/v/2.mp4" });
        ExternalPlayer.BuildArguments(arguments, ["/v/1.mp4", "/v/2.mp4"]).Should().Equal(expected);
    }

    [Fact]
    public void BuildArguments_ShouldKeepShellCharactersAsText()
    {
        // Started without a shell, so nothing in a file name or argument runs
        ExternalPlayer.BuildArguments("{file}", ["/v/a; rm -rf ~ & $(x).mp4"])
            .Should().Equal("/v/a; rm -rf ~ & $(x).mp4");
    }

    [Fact]
    public void BuildArguments_ShouldThrowForAnOpenQuote()
    {
        var act = () => ExternalPlayer.BuildArguments("\"{file}", OneFile);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void BuildStartInfo_ShouldStartTheProgramWithoutAShell()
    {
        var start = ExternalPlayer.BuildStartInfo("/usr/bin/mpv", "--fs {file}", OneFile);

        start.FileName.Should().Be("/usr/bin/mpv");
        start.UseShellExecute.Should().BeFalse();
        start.Arguments.Should().BeEmpty();
        start.ArgumentList.Should().Equal("--fs", "/videos/a b.mp4");
    }

    [Fact]
    public void BuildStartInfo_ShouldOpenAnAppBundleWithItsOptionsAfterArgs()
    {
        var start = ExternalPlayer.BuildStartInfo("/Applications/IINA.app", "--mpv-fs {file}", ["/v/1.mp4", "/v/2.mp4"], isAppBundle: true);

        start.FileName.Should().Be("open");
        start.UseShellExecute.Should().BeFalse();
        start.ArgumentList.Should().Equal("-a", "/Applications/IINA.app", "/v/1.mp4", "/v/2.mp4", "--args", "--mpv-fs");
    }

    [Theory]
    [InlineData("/Applications/IINA.app", true)]
    [InlineData("/Applications/VLC.app/", true)]
    [InlineData("/Applications/VLC.app/Contents/MacOS/VLC", false)]
    [InlineData("C:\\mpv\\mpv.exe", false)]
    public void IsAppBundle_ShouldKnowMacApps(string path, bool expected)
    {
        ExternalPlayer.IsAppBundle(path).Should().Be(expected);
    }

    [Fact]
    public void Detect_ShouldFindWindowsPlayersInProgramFiles()
    {
        const string programFiles = "C:\\Program Files";
        var vlc = Path.Combine(programFiles, @"VideoLAN\VLC\vlc.exe");
        var mpc = Path.Combine(programFiles, @"MPC-HC\mpc-hc64.exe");
        var existing = new HashSet<string> { vlc, mpc };

        var found = ExternalPlayer.Detect(PlayerPlatform.Windows, existing.Contains, [],
            name => name == "ProgramFiles" ? programFiles : null);

        found.Should().Equal(new DetectedPlayer("VLC", vlc), new DetectedPlayer("MPC-HC", mpc));
    }

    [Fact]
    public void Detect_ShouldFindMacPlayersInApplications()
    {
        var existing = new HashSet<string> { "/Applications/IINA.app/Contents/MacOS/iina-cli", "/opt/homebrew/bin/mpv" };

        var found = ExternalPlayer.Detect(PlayerPlatform.MacOS, existing.Contains, [], _ => null);

        found.Select(p => p.Name).Should().Equal("IINA", "mpv");
        found[1].Path.Should().Be("/opt/homebrew/bin/mpv");
    }

    [Fact]
    public void Detect_ShouldFindPlayersOnThePath()
    {
        var folder = Path.Combine(Path.GetTempPath(), "players");
        var mpv = Path.Combine(folder, "mpv");
        var found = ExternalPlayer.Detect(PlayerPlatform.Linux, p => p == mpv, ["", "relative/bin", $"\"{folder}\""], _ => null);

        found.Should().Equal(new DetectedPlayer("mpv", mpv));
    }

    [Fact]
    public void Detect_ShouldFindNothingAndSurviveErrors()
    {
        ExternalPlayer.Detect(PlayerPlatform.Linux, _ => throw new UnauthorizedAccessException(), [], _ => null)
            .Should().BeEmpty();
    }

    [Fact]
    public void DetectedPlayer_ShouldShowItsNameAndPath()
    {
        new DetectedPlayer("mpv", "/usr/bin/mpv").ToString().Should().Be("mpv (/usr/bin/mpv)");
    }
}

public class VideoLauncherTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "jo3ba-videos");
    private static readonly string Program = Path.Combine(Path.GetTempPath(), "players", OperatingSystem.IsWindows() ? "mpv.exe" : "mpv");

    private readonly Mock<IVideoStateService> _state = new();
    private readonly List<ProcessStartInfo> _started = [];
    private readonly HashSet<string> _files = [];

    private static Video MakeVideo(int id) => new()
    {
        Id = id,
        Url = $"https://example.com/{id}",
        Title = $"Video {id}",
        FilePath = $"video {id}.mp4"
    };

    private static string FileOf(int id) => Path.Combine(Folder, $"video {id}.mp4");

    private VideoLauncher Create(AppSettings settings, Action<ProcessStartInfo>? start = null) =>
        new(settings, _state.Object, fileExists: _files.Contains, directoryExists: _ => false, start: start ?? _started.Add);

    private AppSettings External(string arguments = "{file}")
    {
        _files.Add(Program);
        return new AppSettings
        {
            DownloadFolder = Folder,
            VideoPlayer = VideoPlayerChoice.External,
            ExternalPlayerPath = Program,
            ExternalPlayerArguments = arguments
        };
    }

    private List<Video> ThreeVideos()
    {
        foreach (var id in new[] { 1, 2, 3 })
            _files.Add(FileOf(id));
        return [MakeVideo(1), MakeVideo(2), MakeVideo(3)];
    }

    [Fact]
    public void NewSettings_ShouldUseTheBuiltInPlayer()
    {
        var settings = new AppSettings();
        settings.VideoPlayer.Should().Be(VideoPlayerChoice.BuiltIn);
        settings.ExternalPlayerArguments.Should().Be("{file}");
        Create(settings).UsesBuiltInPlayer.Should().BeTrue();
    }

    [Fact]
    public void UnknownChoice_ShouldFallBackToTheBuiltInPlayer()
    {
        Create(new AppSettings { VideoPlayer = (VideoPlayerChoice)42 }).Choice.Should().Be(VideoPlayerChoice.BuiltIn);
    }

    private void AssertMarkedOnly(int id)
    {
        _state.Verify(s => s.SetWatchedAsync(It.Is<IReadOnlyCollection<int>>(ids => ids.Count == 1 && ids.Single() == id), true), Times.Once);
        _state.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PlayAll_ShouldMarkTheFirstPlayableRowEvenWhenPathsRepeat()
    {
        var videos = ThreeVideos();
        _files.Remove(FileOf(1));
        videos[2].FilePath = videos[1].FilePath;

        (await Create(External()).PlayAsync(videos, playAll: true)).Should().BeNull();

        AssertMarkedOnly(2);
    }

    [Fact]
    public async Task Play_ShouldNotCreateHistoryForAFileOutsideTheLibrary()
    {
        var videos = ThreeVideos();
        videos[0].Id = 0;
        (await Create(External()).PlayAsync(videos, playAll: true)).Should().BeNull();
        _started.Should().ContainSingle();
        _state.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OpenWithDefaultApp_ShouldNotMarkWhenOpeningFails()
    {
        var videos = ThreeVideos();
        var launcher = Create(External(), _ => throw new Win32Exception("No app"));
        (await launcher.OpenWithDefaultAppAsync(videos[0])).Should().NotBeNullOrEmpty();
        _state.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Play_WhenSavingFails_ShouldNotReportAPlayerFailureOrLaunchTwice()
    {
        _state.Setup(s => s.SetWatchedAsync(It.IsAny<IReadOnlyCollection<int>>(), true))
            .ThrowsAsync(new InvalidOperationException("Database unavailable"));
        (await Create(External()).PlayAsync(ThreeVideos())).Should().BeNull();
        _started.Should().ContainSingle();
        AssertMarkedOnly(1);
    }

    [Fact]
    public async Task Play_ShouldStartTheProgramWithTheChosenVideoOnly()
    {
        var videos = ThreeVideos();

        (await Create(External("--fs {file}")).PlayAsync(videos, startIndex: 1)).Should().BeNull();

        _started.Should().ContainSingle();
        _started[0].FileName.Should().Be(Program);
        _started[0].UseShellExecute.Should().BeFalse();
        _started[0].ArgumentList.Should().Equal("--fs", FileOf(2));
        AssertMarkedOnly(2);
    }

    [Fact]
    public async Task PlayAll_ShouldPassTheRestOfTheList()
    {
        var videos = ThreeVideos();

        (await Create(External()).PlayAsync(videos, startIndex: 1, playAll: true)).Should().BeNull();

        _started.Single().ArgumentList.Should().Equal(FileOf(2), FileOf(3));
        AssertMarkedOnly(2);
    }

    [Fact]
    public async Task Shuffle_ShouldPassEveryVideoInSomeOrder()
    {
        var videos = ThreeVideos();

        (await Create(External()).PlayAsync(videos, shuffle: true)).Should().BeNull();

        _started.Single().ArgumentList.Should().BeEquivalentTo(new[] { FileOf(1), FileOf(2), FileOf(3) });
        AssertMarkedOnly(videos.Single(v => FileOf(v.Id) == _started.Single().ArgumentList[0]).Id);
    }

    [Fact]
    public void FilesFor_ShouldShuffleWithTheGivenRandom()
    {
        var videos = ThreeVideos();
        var launcher = Create(External());

        launcher.FilesFor(videos, 0, shuffle: true, new Random(7))
            .Should().Equal(launcher.FilesFor(videos, 0, shuffle: true, new Random(7)));
    }

    [Fact]
    public void FilesFor_ShouldLeaveOutMissingFiles()
    {
        var videos = ThreeVideos();
        _files.Remove(FileOf(2));

        Create(External()).FilesFor(videos, 0, shuffle: false).Should().Equal(FileOf(1), FileOf(3));
    }

    [Fact]
    public void FilesFor_ShouldStopBeforeTheCommandLineGetsTooLong()
    {
        var videos = Enumerable.Range(1, VideoLauncher.MaxFiles + 50).Select(MakeVideo).ToList();
        foreach (var video in videos)
            _files.Add(FileOf(video.Id));

        var files = Create(External()).FilesFor(videos, 0, shuffle: false);

        files.Count.Should().BeLessThanOrEqualTo(VideoLauncher.MaxFiles);
        files.Sum(f => f.Length + 3).Should().BeLessThanOrEqualTo(VideoLauncher.MaxCommandLength);
        files[0].Should().Be(FileOf(1));
    }

    [Fact]
    public async Task Play_ShouldOpenOneVideoInTheDefaultApp()
    {
        var videos = ThreeVideos();
        var settings = new AppSettings { DownloadFolder = Folder, VideoPlayer = VideoPlayerChoice.SystemDefault };

        (await Create(settings).PlayAsync(videos, startIndex: 0, playAll: true)).Should().BeNull();

        _started.Single().FileName.Should().Be(FileOf(1));
        _started[0].UseShellExecute.Should().BeTrue();
        AssertMarkedOnly(1);
    }

    [Fact]
    public async Task OpenWithDefaultApp_ShouldWorkWhateverPlayerIsChosen()
    {
        ThreeVideos();

        (await Create(External()).OpenWithDefaultAppAsync(MakeVideo(3))).Should().BeNull();

        _started.Single().FileName.Should().Be(FileOf(3));
        AssertMarkedOnly(3);
    }

    [Fact]
    public void AFileConvertedElsewhere_ShouldBeFoundByItsName()
    {
        var folder = Directory.CreateTempSubdirectory("jo3ba-play-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "Talk.mkv"), "video");
            File.WriteAllText(Path.Combine(folder, "Talk.jpg"), "picture");
            File.WriteAllText(Path.Combine(folder, "Other.mp4"), "video");

            VideoPlayerService.FindPlayableFile("Talk.mp4", folder).Should().Be(Path.Combine(folder, "Talk.mkv"));
            VideoPlayerService.FindPlayableFile("Other.mp4", folder).Should().Be(Path.Combine(folder, "Other.mp4"));
            VideoPlayerService.FindPlayableFile("Gone.mp4", folder).Should().BeNull();
            VideoPlayerService.FindPlayableFile(null, folder).Should().BeNull();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Play_ShouldSayWhenTheFileIsMissing()
    {
        (await Create(External()).PlayAsync([MakeVideo(9)])).Should().Contain("missing");
        (await Create(External()).OpenWithDefaultAppAsync(MakeVideo(9))).Should().Contain("missing");
        (await Create(External()).PlayAsync([])).Should().Contain("missing");
        _started.Should().BeEmpty();
        _state.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Play_ShouldSayWhenNoProgramIsChosen()
    {
        var settings = External();
        settings.ExternalPlayerPath = "  ";

        (await Create(settings).PlayAsync(ThreeVideos())).Should().Contain("Choose the player program");
        _started.Should().BeEmpty();
        _state.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Play_ShouldSayWhenTheProgramIsNotThere()
    {
        var settings = External();
        _files.Remove(Program);

        (await Create(settings).PlayAsync(ThreeVideos())).Should().Contain("was not found").And.Contain(Program);
        _started.Should().BeEmpty();
        _state.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Play_ShouldSayWhenAQuoteIsOpen()
    {
        (await Create(External("\"{file}")).PlayAsync(ThreeVideos())).Should().Contain("quote");
        _started.Should().BeEmpty();
        _state.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Play_ShouldSayWhenTheProgramCannotStart()
    {
        var launcher = Create(External(), _ => throw new Win32Exception("Access is denied"));

        (await launcher.PlayAsync(ThreeVideos())).Should().Contain("could not start").And.Contain("Access is denied");
        _state.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Play_ShouldFindAProgramOnThePathByName()
    {
        var settings = External();
        settings.ExternalPlayerPath = "mpv";

        (await Create(settings).PlayAsync(ThreeVideos())).Should().BeNull();
        _started.Single().FileName.Should().Be("mpv");
    }
}

public class PlaybackSettingsTests
{
    [Fact]
    public void ResetGeneral_ShouldPutThePlayerBack()
    {
        var settings = new AppSettings
        {
            VideoPlayer = VideoPlayerChoice.External,
            ExternalPlayerPath = "/usr/bin/mpv",
            ExternalPlayerArguments = "--fs"
        };

        SettingsDefaults.Reset(settings, SettingsSection.General);

        settings.VideoPlayer.Should().Be(VideoPlayerChoice.BuiltIn);
        settings.ExternalPlayerPath.Should().BeEmpty();
        settings.ExternalPlayerArguments.Should().Be(ExternalPlayer.FilePlaceholder);
    }

    [Fact]
    public void Choice_ShouldBeSavedAsText()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings { VideoPlayer = VideoPlayerChoice.SystemDefault });
        json.Should().Contain("\"VideoPlayer\":\"SystemDefault\"");
        System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!.VideoPlayer.Should().Be(VideoPlayerChoice.SystemDefault);
    }

    [Theory]
    [InlineData(VideoPlayerChoice.BuiltIn, "", "{file}", null)]
    [InlineData(VideoPlayerChoice.External, "", "{file}", "Choose the player program")]
    [InlineData(VideoPlayerChoice.External, "/nowhere/mpv", "{file}", "no program")]
    [InlineData(VideoPlayerChoice.External, "mpv", "\"{file}", "quote")]
    [InlineData(VideoPlayerChoice.External, "mpv", "--fs {file}", null)]
    public void Validator_ShouldWarnAboutThePlayer(VideoPlayerChoice choice, string program, string arguments, string? warning)
    {
        var settings = new AppSettings
        {
            DownloadFolder = Path.GetTempPath(),
            VideoPlayer = choice,
            ExternalPlayerPath = program,
            ExternalPlayerArguments = arguments
        };

        var problem = new SettingsValidator(_ => false, _ => false).Validate(settings)
            .SingleOrDefault(p => p.Field == SettingsFields.ExternalPlayer);

        if (warning == null)
        {
            problem.Should().BeNull();
        }
        else
        {
            problem.Should().NotBeNull();
            problem!.Message.Should().Contain(warning);
            problem.IsError.Should().BeFalse("a player problem must not stop saving");
        }
    }

    [Fact]
    public void SettingsScreen_ShouldShowTheProgramOnlyForAnotherProgram()
    {
        var settings = new AppSettings();
        var screen = new SettingsViewModel(() => settings, _ => Task.CompletedTask);
        var changed = new List<string?>();
        screen.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        screen.PlayerChoice.Text.Should().Be("Built-in player");
        screen.IsExternalPlayer.Should().BeFalse();

        screen.PlayerChoice = "Another program";
        settings.VideoPlayer.Should().Be(VideoPlayerChoice.External);
        screen.IsExternalPlayer.Should().BeTrue();
        changed.Should().Contain(nameof(SettingsViewModel.IsExternalPlayer));

        screen.PlayerChoice = "System default app";
        settings.VideoPlayer.Should().Be(VideoPlayerChoice.SystemDefault);

        screen.PlayerChoice = "Something else";
        settings.VideoPlayer.Should().Be(VideoPlayerChoice.SystemDefault);
        screen.PlayerChoices.Should().HaveCount(Enum.GetValues<VideoPlayerChoice>().Length);
    }

    [Fact]
    public void SettingsScreen_ShouldSaveTheTypedProgram()
    {
        var settings = new AppSettings();
        var screen = new SettingsViewModel(() => settings, _ => Task.CompletedTask);

        screen.ExternalPlayerPath = "/usr/bin/vlc";

        settings.ExternalPlayerPath.Should().Be("/usr/bin/vlc");
    }
}
