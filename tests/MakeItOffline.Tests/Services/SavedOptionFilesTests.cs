using System;
using System.IO;
using System.Linq;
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

    [Fact]
    public void FFmpeg_RoundTripsEverySetting()
    {
        var source = new FFmpegOptionSet
        {
            Name = "Everything",
            OutputFormat = "mp4",
            VideoCodec = "hevc_nvenc",
            AudioCodec = "aac",
            VideoBitrate = "900k",
            AudioBitrate = "96k",
            Resolution = "1280x720",
            Crf = 20,
            AdditionalArgs = "-pix_fmt yuv420p -vf fps=30",
            EncoderSpeed = "slow",
            FileNameEnding = "_small",
            Source = FFmpegSource.Thumbnail,
            Output = FFmpegOutput.Merge,
            FileType = "m4v",
            NoAudio = true,
            TwoPass = true,
            HardwareDecoding = "dxva2",
            BetterPalette = true,
            Optimisations = FFmpegOptimisations.FastSeek | FFmpegOptimisations.ZeroLatency,
            LimitMbps = 2.5m,
            LimitBufferSeconds = 1.2m,
            NameMatches = @"^(\d+) - ",
            NameReplacement = "$1. ",
            RenameThumbnail = true,
            DeleteOriginal = true,
            OnlyAdditionalArgs = true
        };
        foreach (var property in typeof(FFmpegOptionSet).GetProperties())
            property.GetValue(source).Should().NotBe(property.GetValue(new FFmpegOptionSet()) is { } value && property.Name != "OutputFormat" ? value : null,
                "{0} must be set here to be checked", property.Name);

        SavedOptionFiles.ImportFFmpeg(SavedOptionFiles.Export(source), new AppSettings()).Should().BeEquivalentTo(source);
    }

    [Fact]
    public void FFmpeg_SimpleSetsStayReadableForEarlierVersions()
    {
        var json = SavedOptionFiles.Export(FFmpegOptionSet.From("Small", ConversionPreset.MP4_H264, "-crf 28", "fast", "_small"));

        using var document = System.Text.Json.JsonDocument.Parse(json);
        document.RootElement.GetProperty("FFmpeg").EnumerateObject().Select(p => p.Name).Should().BeSubsetOf(
            ["Name", "OutputFormat", "VideoCodec", "AudioCodec", "VideoBitrate", "AudioBitrate", "Resolution", "Crf", "AdditionalArgs", "EncoderSpeed", "FileNameEnding"]);
    }

    [Fact]
    public void FFmpeg_ExportAndImportNameEveryRefusedArgument()
    {
        var set = new FFmpegOptionSet { Name = "Mine", AdditionalArgs = "-crf 20 -i other.mp4 -vf subtitles=x.srt" };
        var json = SavedOptionFiles.Export(new FFmpegOptionSet { Name = "Mine", AdditionalArgs = "-crf 20" }).Replace("-crf 20", set.AdditionalArgs);

        FluentActions.Invoking(() => SavedOptionFiles.Export(set)).Should().Throw<InvalidDataException>()
            .WithMessage("*: -i other.mp4, -vf subtitles=x.srt");
        FluentActions.Invoking(() => SavedOptionFiles.ImportFFmpeg(json, new AppSettings())).Should().Throw<InvalidDataException>()
            .WithMessage("*: -i other.mp4, -vf subtitles=x.srt");
    }

    [Theory]
    [InlineData("\"FileType\":\"../x\"")]
    [InlineData("\"HardwareDecoding\":\"auto -i x\"")]
    [InlineData("\"NameMatches\":\"(\"")]
    [InlineData("\"Optimisations\":4096")]
    [InlineData("\"Output\":9")]
    [InlineData("\"Source\":-1")]
    [InlineData("\"LimitMbps\":-2")]
    public void FFmpeg_RefusesNewSettingsOutOfTheirForm(string setting)
    {
        var json = $$"""{"Format":"jo3ba-options-1","FFmpeg":{"Name":"Example",{{setting}}} }""";
        FluentActions.Invoking(() => SavedOptionFiles.ImportFFmpeg(json, new AppSettings())).Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void FFmpeg_ImportedThumbnailSets_MakeAPicture()
    {
        const string json = """{"Format":"jo3ba-options-1","FFmpeg":{"Name":"Example","Output":1,"Source":1,"DeleteOriginal":true} }""";
        SavedOptionFiles.ImportFFmpeg(json, new AppSettings()).Output.Should().Be(FFmpegOutput.Thumbnail);
        System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{"FFmpegOptionSets":[{"Name":"Saved","Source":1}]}""")!
            .FFmpegOptionSets.Single().Output.Should().Be(FFmpegOutput.Thumbnail);
    }
}
