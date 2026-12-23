using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class SavedOptionFilesTests
{
    [Fact]
    public void CustomDownload_UsesNewLocalIdsAndPreservesFiltersAndWaits()
    {
        var source = new CustomDownload
        {
            Name = "Lessons",
            ProfileId = 774,
            MirrorId = "remote-id",
            CheckFirst = false,
            FromMirror = true,
            MinWaitSeconds = 10,
            MaxWaitSeconds = 120,
            OnlyWithSubtitles = true,
            SubtitleLanguages = "en, ar",
            Livestreams = CustomDownloadLivestreams.Skip,
            SplitIntoClips = true
        };
        var settings = new AppSettings
        {
            CustomDownloads = [source, new() { Name = "lessons (2)" }],
            Mirror = new MirrorSettings { Instances = [new() { Id = "local-id", Name = "Home" }] }
        };
        var text = SavedOptionFiles.Export(source, "Lectures", "Home");
        text.Should().NotContain(source.Id).And.NotContain("remote-id").And.NotContain("774");
        var copy = SavedOptionFiles.ImportCustom(text, settings, [new ProfileChoice(25, "Lectures")]);
        copy.Id.Should().NotBe(source.Id);
        copy.Name.Should().Be("Lessons (3)");
        copy.ProfileId.Should().Be(25);
        copy.MirrorId.Should().Be("local-id");
        copy.Should().BeEquivalentTo(source, opts => opts.Excluding(s => s.Id).Excluding(s => s.Name)
            .Excluding(s => s.ProfileId).Excluding(s => s.MirrorId));
        settings.CustomDownloads.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(CustomDownloadLivestreams.All, 0)]
    [InlineData(CustomDownloadLivestreams.Skip, 1)]
    [InlineData(CustomDownloadLivestreams.Only, 2)]
    [InlineData(CustomDownloadLivestreams.OnlyFinished, 6)]
    public void CustomDownload_KeepsItsLivestreamChoice_AsTheNumberOlderFilesHave(CustomDownloadLivestreams choice, int number)
    {
        var text = SavedOptionFiles.Export(new CustomDownload { Name = "S", Livestreams = choice }, null, null);

        text.Should().Contain($"\"Livestreams\": {number}");
        SavedOptionFiles.ImportCustom(text, new AppSettings(), []).Livestreams.Should().Be(choice);
    }

    [Fact]
    public void MissingOrAmbiguousDependenciesAreNotSilentlyReplaced()
    {
        var source = new CustomDownload { Name = "Test", ProfileId = 1, MirrorId = "id", FromMirror = true };
        var text = SavedOptionFiles.Export(source, "Custom", "My mirror");
        var settings = new AppSettings();
        var missing = () => SavedOptionFiles.ImportCustom(text, settings, []);
        var ambiguous = () => SavedOptionFiles.ImportCustom(text, settings, [new(1, "Custom"), new(2, "CUSTOM")]);
        var missingMirror = () => SavedOptionFiles.ImportCustom(text, settings, [new(2, "Custom")]);
        missing.Should().Throw<InvalidDataException>().WithMessage("*Custom*");
        ambiguous.Should().Throw<InvalidDataException>().WithMessage("*Custom*");
        missingMirror.Should().Throw<InvalidDataException>().WithMessage("*My mirror*");
        settings.CustomDownloads.Should().BeEmpty();
    }

    [Fact]
    public void FFmpeg_RoundTripsEveryPresetAndAvoidsBuiltInAndSavedNames()
    {
        foreach (var preset in ConversionPreset.GetBuiltInPresets())
        {
            var source = FFmpegOptionSet.From(preset.Name, preset, preset.AdditionalArgs, "slow", "_نسخة_{ext}");
            var settings = new AppSettings { FFmpegOptionSets = [new() { Name = source.Name + " (2)" }] };
            var copy = SavedOptionFiles.ImportFFmpeg(SavedOptionFiles.Export(source), settings);
            copy.Name.Should().Be(source.Name + " (3)");
            copy.Should().BeEquivalentTo(source, opts => opts.Excluding(s => s.Name));
        }
    }

    [Theory]
    [InlineData("OutputFormat", "../other")]
    [InlineData("FileNameEnding", "sub/folder")]
    [InlineData("AdditionalArgs", "-i other.mp4")]
    [InlineData("AdditionalArgs", "-preset medium second.mp4")]
    [InlineData("AdditionalArgs", "-preset")]
    [InlineData("VideoCodec", "copy -f file")]
    [InlineData("EncoderSpeed", "unknown")]
    public void FFmpeg_RejectsUnsafeOrInvalidFields(string key, string value)
    {
        var json = $$"""{"Format":"jo3ba-options-1","FFmpeg":{"Name":"Example","{{key}}":"{{value}}"} }""";
        var read = () => SavedOptionFiles.ImportFFmpeg(json, new AppSettings());
        read.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Import_RejectsWrongKindInvalidWaitAndUnsupportedSchema()
    {
        var json = SavedOptionFiles.Export(new CustomDownload { Name = "Example", MinWaitSeconds = 12 }, null, null);
        var settings = new AppSettings();
        Action wrong = () => SavedOptionFiles.ImportFFmpeg(json, settings);
        Action wait = () => SavedOptionFiles.ImportCustom(json.Replace("12", "99999"), settings, []);
        Action schema = () => SavedOptionFiles.ImportCustom(json.Replace("jo3ba-options-1", "future"), settings, []);
        wrong.Should().Throw<InvalidDataException>();
        wait.Should().Throw<InvalidDataException>();
        schema.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public async Task Files_RejectOversizedImportsAndExportsBeforeOverwriting()
    {
        var file = Path.GetTempFileName();
        try
        {
            var text = new string('a', 65537);
            await File.WriteAllTextAsync(file, text);
            await Assert.ThrowsAsync<InvalidDataException>(() => SavedOptionFiles.LoadAsync(file));
            await Assert.ThrowsAsync<InvalidDataException>(() => SavedOptionFiles.SaveAsync(file, new string('ب', 40000)));
            (await File.ReadAllTextAsync(file)).Should().Be(text);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
