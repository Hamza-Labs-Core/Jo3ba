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
