using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>Saved FFmpeg option sets in Convert format… (ST13, Tartube's FFmpeg options managers).</summary>
public sealed class ConvertOptionSetsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"jo3ba-option-sets-{Guid.NewGuid():N}");
    private readonly AppSettings _settings = new();
    private int _saves;

    public ConvertOptionSetsTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    // ===== FFmpegOptionSet =====

    [Theory]
    [InlineData(null, "-preset slow", "-preset slow")]
    [InlineData("", "-crf 20", "-crf 20")]
    [InlineData("fast", "-crf 20 -preset slow -tune film", "-crf 20 -preset fast -tune film")]
    [InlineData("veryslow", "-crf 20", "-crf 20 -preset veryslow")]
    [InlineData("medium", null, "-preset medium")]
    public void WithEncoderSpeed_ShouldReplaceOrAddThePreset(string? speed, string? arguments, string expected)
    {
        FFmpegOptionSet.WithEncoderSpeed(arguments, speed).Should().Be(expected);
    }

    [Theory]
    [InlineData(null, "mp4", "talk_mp4.mp4")]
    [InlineData("", ".mkv", "talk_mkv.mkv")]
    [InlineData(" (small)", "mp4", "talk (small).mp4")]
    [InlineData("-{ext}-hq", "webm", "talk-webm-hq.webm")]
    [InlineData("_a/b:c?", "mp3", "talk_abc.mp3")]
    public void FileName_ShouldAddTheEndingBeforeTheExtension(string? ending, string extension, string expected)
    {
        FFmpegOptionSet.FileName("talk", ending, extension).Should().Be(expected);
    }

    [Fact]
    public void From_ShouldKeepThePresetAndBackToAPreset()
    {
        var preset = ConversionPreset.GetBuiltInPresets().First();

        var set = FFmpegOptionSet.From(" Small ", preset, " -crf 28 ", "fast", "_small");
        var back = set.ToPreset();

        set.Name.Should().Be("Small");
        set.AdditionalArgs.Should().Be("-crf 28");
        set.EncoderSpeed.Should().Be("fast");
        back.OutputFormat.Should().Be(preset.OutputFormat);
        back.VideoCodec.Should().Be(preset.VideoCodec);
        back.AdditionalArgs.Should().Be("-crf 28");
    }

    // ===== The dialog =====

    [Fact]
    public async Task Save_ShouldKeepTheSetInSettingsAndListItAfterTheBuiltInPresets()
    {
        var vm = Dialog();
        vm.Open(VideoWithFile("talk.webm"));
        vm.AdditionalArgs = "-crf 28";
        vm.EncoderSpeedIndex = Array.IndexOf(FFmpegOptionSet.EncoderSpeeds, "fast") + 1;
        vm.FileNameEnding = "_small";
        vm.OptionSetName = "Small";

        await vm.SaveOptionSetCommand.ExecuteAsync(null);

        _saves.Should().Be(1);
        var saved = _settings.FFmpegOptionSets.Single();
        saved.Name.Should().Be("Small");
        saved.EncoderSpeed.Should().Be("fast");
        saved.FileNameEnding.Should().Be("_small");
        vm.Presets.Last().Name.Should().Be("Small");
        vm.SelectedPreset.Name.Should().Be("Small");
        vm.IsOptionSetSelected.Should().BeTrue();
        vm.OutputNameExample.Should().Be("talk_small.mp4");
    }

    [Fact]
    public async Task Save_UnderTheSameName_ShouldReplaceTheSet()
    {
        var vm = Dialog();
        vm.Open(VideoWithFile("talk.webm"));
        vm.OptionSetName = "Mine";
        await vm.SaveOptionSetCommand.ExecuteAsync(null);
        vm.FileNameEnding = "_v2";
        vm.OptionSetName = "mine";

        await vm.SaveOptionSetCommand.ExecuteAsync(null);

        _settings.FFmpegOptionSets.Should().ContainSingle().Which.FileNameEnding.Should().Be("_v2");
        vm.Presets.Count(p => string.Equals(p.Name, "mine", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
    }

    [Fact]
    public async Task Save_UnderABuiltInName_ShouldBeRefused()
    {
        var vm = Dialog();
        vm.Open(VideoWithFile("talk.webm"));
        vm.OptionSetName = ConversionPreset.GetBuiltInPresets().First().Name;

        await vm.SaveOptionSetCommand.ExecuteAsync(null);

        _settings.FFmpegOptionSets.Should().BeEmpty();
        vm.IsError.Should().BeTrue();
    }

    [Fact]
    public async Task ChoosingASavedSet_ShouldFillItsSpeedAndEnding_AndDeleteShouldRemoveIt()
    {
        _settings.FFmpegOptionSets.Add(new FFmpegOptionSet { Name = "Archive", OutputFormat = "mkv", EncoderSpeed = "slow", FileNameEnding = "_archive" });
        var vm = Dialog();
        vm.Open(VideoWithFile("talk.webm"));

        vm.SelectedPreset = vm.Presets.Single(p => p.Name == "Archive");

        vm.EncoderSpeedIndex.Should().Be(Array.IndexOf(FFmpegOptionSet.EncoderSpeeds, "slow") + 1);
        vm.FileNameEnding.Should().Be("_archive");
        vm.OptionSetName.Should().Be("Archive");
        vm.BuildOutputPath().Should().Be(Path.Combine(_folder, "talk_archive.mkv"));

        await vm.DeleteOptionSetCommand.ExecuteAsync(null);

        _settings.FFmpegOptionSets.Should().BeEmpty();
        vm.Presets.Should().NotContain(p => p.Name == "Archive");
        vm.IsOptionSetSelected.Should().BeFalse();
    }

    [Fact]
    public async Task Convert_ShouldUseTheEncoderSpeedAndTheEnding()
    {
        ConversionPreset? used = null;
        string? output = null;
        var service = new Mock<IConversionService>();
        service.Setup(s => s.ConvertVideoAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ConversionPreset>(),
                It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, ConversionPreset preset, IProgress<double>? _, CancellationToken _) =>
            {
                used = preset;
                output = path;
                return path;
            });
        var vm = Dialog(service.Object);
        vm.Open(VideoWithFile("talk.webm"));
        vm.AdditionalArgs = "-crf 23";
        vm.EncoderSpeedIndex = Array.IndexOf(FFmpegOptionSet.EncoderSpeeds, "veryfast") + 1;
        vm.FileNameEnding = " small";

        await vm.StartConversionCommand.ExecuteAsync(null);

        used!.AdditionalArgs.Should().Be("-crf 23 -preset veryfast");
        output.Should().Be(Path.Combine(_folder, "talk small.mp4"));
    }

    // ===== The options of Tartube's FFmpeg window =====

    [Theory]
    [InlineData(@"^\d+ - ", "", null, "01 - talk.webm", "talk.mp4")]
    [InlineData(@"^(\d+) - (.*)$", "$2 [$1]", null, "01 - talk.webm", "talk [01].mp4")]
    [InlineData(@"^(\d+) - (.*)$", @"\2 (\1)", "_hd", "01 - talk.webm", "talk_hd (01).mp4")]
    [InlineData("talk", "../../x:y", null, "talk.webm", "....xy.mp4")]
    [InlineData("nothing", "x", "_hd", "talk.webm", "talk_hd.mp4")]
    [InlineData(".*", "", null, "talk.webm", "talk.mp4")]
    [InlineData("(", "x", null, "talk.webm", "talk_mp4.mp4")]
    public void FileNameFor_ShouldReplaceWhatMatches(string match, string replacement, string? ending, string source, string expected)
    {
        new FFmpegOptionSet { NameMatches = match, NameReplacement = replacement, FileNameEnding = ending }
            .FileNameFor(source).Should().Be(expected);
    }

    [Fact]
    public void FileNameFor_ShouldGiveUpOnASlowExpression()
    {
        var name = new string('a', 40) + "!";
        new FFmpegOptionSet { NameMatches = "^(a+)+$", NameReplacement = "x" }.FileNameFor(name + ".webm").Should().Be(name + ".mp4");
    }

    [Theory]
    [InlineData(FFmpegSource.Video, FFmpegOutput.Media, null, "mp4")]
    [InlineData(FFmpegSource.Video, FFmpegOutput.Media, ".MKV", "mkv")]
    [InlineData(FFmpegSource.Video, FFmpegOutput.Gif, "mkv", "gif")]
    [InlineData(FFmpegSource.Video, FFmpegOutput.Merge, null, "webm")]
    [InlineData(FFmpegSource.Video, FFmpegOutput.Thumbnail, null, "jpg")]
    [InlineData(FFmpegSource.Thumbnail, FFmpegOutput.Thumbnail, "png", "png")]
    public void ExtensionFor_ShouldFollowWhatIsMade(FFmpegSource source, FFmpegOutput output, string? fileType, string expected)
    {
        new FFmpegOptionSet { Source = source, Output = output, FileType = fileType }.ExtensionFor("talk.webm").Should().Be(expected);
    }

    [Fact]
    public async Task EveryOption_ShouldBeSavedAndComeBack()
    {
        var vm = Dialog();
        vm.Open(VideoWithFile("talk.webm"));
        vm.VideoEncoderIndex = Array.IndexOf(FFmpegOptionSet.VideoEncoders, "h264_nvenc") + 1;
        vm.QualityIndex = 1;
        vm.TargetBitrateKbps = 1500;
        vm.AudioBitrateKbps = 96;
        vm.HardwareDecodingIndex = 1;
        vm.FileType = "mkv";
        vm.OptimisationChoices.Single(c => c.Value == FFmpegOptimisations.FastSeek).IsChosen = true;
        vm.LimitMbps = 2;
        vm.LimitBufferSeconds = 4;
        vm.NameMatches = "a";
        vm.NameReplacement = "b";
        vm.RenameThumbnail = true;
        vm.DeleteOriginal = true;
        vm.OptionSetName = "Mine";

        await vm.SaveOptionSetCommand.ExecuteAsync(null);
        var saved = _settings.FFmpegOptionSets.Single();
        var before = saved.Clone();
        vm.SelectedPreset = vm.Presets.First();
        vm.QualityIndex.Should().Be(0);
        vm.DeleteOriginal.Should().BeFalse();
        vm.SelectedPreset = vm.Presets.Last();
        await vm.SaveOptionSetCommand.ExecuteAsync(null);

        saved.VideoCodec.Should().Be("h264_nvenc");
        saved.VideoBitrate.Should().Be("1500k");
        saved.AudioBitrate.Should().Be("96k");
        saved.HardwareDecoding.Should().Be("auto");
        saved.Optimisations.Should().Be(FFmpegOptimisations.FastSeek);
        saved.LimitBufferSeconds.Should().Be(4);
        _settings.FFmpegOptionSets.Single().Should().BeEquivalentTo(before);
    }

    [Fact]
    public void Open_ShouldLetTheConvertButtonKnowThereIsAVideo()
    {
        var vm = Dialog();
        vm.StartConversionCommand.CanExecute(null).Should().BeFalse();
        var told = false;
        vm.StartConversionCommand.CanExecuteChanged += (_, _) => told = vm.StartConversionCommand.CanExecute(null);

        vm.Open(VideoWithFile("talk.webm"));

        told.Should().BeTrue("a button only asks again when it is told to");
    }

    [Fact]
    public async Task TwoPassesWithoutABitrate_ShouldBeRefused()
    {
        var vm = Dialog();
        vm.Open(VideoWithFile("talk.webm"));
        vm.QualityIndex = 1;
        vm.OptionSetName = "Mine";

        await vm.SaveOptionSetCommand.ExecuteAsync(null);
        _settings.FFmpegOptionSets.Should().BeEmpty();
        vm.IsError.Should().BeTrue();

        await vm.StartConversionCommand.ExecuteAsync(null);
        vm.OutputFilePath.Should().BeNull();
        vm.StatusText.Should().Be(Loc.T("ConvertVideoDialog.TargetBitrateNeeded"));
    }

    [Fact]
    public void Command_ShouldFollowTheOptions()
    {
        var vm = Dialog();
        vm.Open(VideoWithFile("talk.webm"));
        var changes = 0;
        vm.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(vm.CommandPreview) ? 1 : 0;

        vm.OptimisationChoices.Single(c => c.Value == FFmpegOptimisations.Grain).IsChosen = true;

        changes.Should().BePositive();
        vm.CommandPreview.Should().StartWith("ffmpeg ").And.Contain("-i \"talk.webm\"").And.Contain("-tune grain").And.EndWith("\"talk_mp4.mp4\"");

        vm.OutputIndex = (int)FFmpegOutput.Gif;
        vm.CommandPreview.Should().NotContain("-preset", "the preset's arguments are for its encoder").And.EndWith("\"talk_gif.gif\"");
        vm.OutputIndex = (int)FFmpegOutput.Media;
        vm.AdditionalArgs.Should().Be(ConversionPreset.MP4_H264.AdditionalArgs);
    }

    [Fact]
    public async Task Convert_OfTheThumbnail_ShouldReadItAndFinishWithTheOptions()
    {
        var service = new Mock<IConversionService>();
        service.Setup(s => s.ConvertVideoAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ConversionPreset>(),
                It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, ConversionPreset _, IProgress<double>? _, CancellationToken _) => path);
        var vm = Dialog(service.Object);
        (string Input, string Output, bool Deletes)? finished = null;
        vm.FinishConversion = (_, input, output, set) =>
        {
            finished = (input, output, set.DeletesOriginal());
            return Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>(["not deleted"]);
        };
        var video = VideoWithFile("talk.webm");
        vm.Open(video);
        vm.SourceIndex = 1;
        vm.OutputIndex = (int)FFmpegOutput.Thumbnail;
        vm.FileType = "png";
        vm.DeleteOriginal = true;

        await vm.StartConversionCommand.ExecuteAsync(null);
        vm.StatusText.Should().Be(Loc.T("ConvertVideoDialog.NoThumbnail"));

        video.ThumbnailFilePath = Path.Combine(_folder, "talk.webp");
        File.WriteAllText(video.ThumbnailFilePath, "picture");
        await vm.StartConversionCommand.ExecuteAsync(null);

        finished.Should().Be((video.ThumbnailFilePath, Path.Combine(_folder, "talk_png.png"), true));
        vm.IsError.Should().BeTrue();
        vm.StatusText.Should().Contain("talk_png.png").And.EndWith("not deleted");
    }

    [Fact]
    public async Task AThumbnailAsSource_ShouldOnlyMakeAPicture()
    {
        var service = new Mock<IConversionService>();
        ConversionPreset? used = null;
        service.Setup(s => s.ConvertVideoAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ConversionPreset>(),
                It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, ConversionPreset preset, IProgress<double>? _, CancellationToken _) =>
            {
                used = preset;
                return path;
            });
        var vm = Dialog(service.Object);
        var video = VideoWithFile("talk.webm");
        video.ThumbnailFilePath = Path.Combine(_folder, "talk.png");
        File.WriteAllText(video.ThumbnailFilePath, "picture");
        vm.Open(video);

        vm.SourceIndex = 1;

        vm.OutputIndex.Should().Be((int)FFmpegOutput.Thumbnail);
        vm.CommandPreview.Should().EndWith("-frames:v 1 -update 1 \"talk_png.png\"").And.NotContain("libx264");
        await vm.StartConversionCommand.ExecuteAsync(null);
        ConversionCommand.Build(used!, "png").Single().OutputOptions.Should().Be("-frames:v 1 -update 1");

        vm.SourceIndex = 0;
        vm.OutputIndex.Should().Be((int)FFmpegOutput.Media);
        vm.AdditionalArgs.Should().Be(ConversionPreset.MP4_H264.AdditionalArgs);
    }

    [Fact]
    public void ASlowExpressionForTheName_ShouldBeTriedOncePerChange()
    {
        _settings.FFmpegOptionSets = [new() { Name = "Slow", NameMatches = "^(a+)+$", NameReplacement = "x", RenameThumbnail = true }];
        var vm = Dialog();
        vm.Open(VideoWithFile(new string('a', 40) + "!.webm"));
        var changes = new System.Collections.Generic.List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        vm.SelectedPreset = vm.Presets.Last();

        changes.Count(c => c == nameof(vm.OutputNameExample)).Should().Be(1);
        changes.Count(c => c == nameof(vm.CommandPreview)).Should().Be(1);
        changes.Clear();
        vm.SourceIndex = 1;
        changes.Count(c => c == nameof(vm.CommandPreview)).Should().Be(1);
        var time = System.Diagnostics.Stopwatch.StartNew();
        _ = vm.OutputNameExample + vm.CommandPreview;
        time.ElapsedMilliseconds.Should().BeLessThan(200, "the texts are ready");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TheDatabase_CannotBeSwitchedWhileAConversionRunsOrFinishes(int count)
    {
        var activity = new LibraryActivityTracker();
        var service = new Mock<IConversionService>();
        var busy = new System.Collections.Generic.List<bool>();
        service.Setup(s => s.ConvertVideoAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ConversionPreset>(),
                It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, ConversionPreset _, IProgress<double>? _, CancellationToken _) =>
            {
                busy.Add(activity.IsBusy);
                return path;
            });
        var vm = Dialog(service.Object);
        vm.Activity = activity;
        vm.FinishConversion = async (_, _, _, _) =>
        {
            await Task.Yield();
            busy.Add(activity.IsBusy);
            return [];
        };
        vm.Open(Enumerable.Range(1, count).Select(i => VideoWithFile($"talk {i}.webm")).ToList());

        await vm.StartConversionCommand.ExecuteAsync(null);

        busy.Should().HaveCount(count * 2).And.OnlyContain(b => b);
        activity.IsBusy.Should().BeFalse();
    }

    private ConvertVideoDialogViewModel Dialog(IConversionService? service = null) =>
        new(service ?? new Mock<IConversionService>().Object)
        {
            GetSettings = () => _settings,
            SaveSettings = _ =>
            {
                _saves++;
                return Task.CompletedTask;
            }
        };

    private Video VideoWithFile(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "video");
        return new Video { Id = 1, Title = "Talk", Url = "https://example.com/talk", FilePath = path };
    }
}
