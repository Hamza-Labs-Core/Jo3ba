using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFMpegCore;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace MakeItOffline.Tests.Services;

/// <summary>The FFmpeg commands of Convert format… and its option sets (ST3, ST13).</summary>
public sealed class ConversionCommandTests(ITestOutputHelper log)
{
    private static FFmpegOptionSet H264() => FFmpegOptionSet.From("Mine", ConversionPreset.MP4_H264, null, null, null);

    private static string One(FFmpegOptionSet set, string extension = "mp4") =>
        ConversionCommand.Build(set.ToPreset(), extension).Should().ContainSingle().Subject.OutputOptions;

    [Fact]
    public void BuiltInPresets_KeepTheirArguments()
    {
        ConversionCommand.Build(ConversionPreset.MP4_720p, "mp4").Should().ContainSingle().Which.OutputOptions
            .Should().Be("-c:v libx264 -vf scale=1280:720 -crf 23 -c:a aac -b:a 128k -preset medium -movflags +faststart");
        ConversionCommand.Build(ConversionPreset.AudioOnly_MP3, "mp3").Should().ContainSingle().Which.OutputOptions
            .Should().Be("-vn -c:a libmp3lame -b:a 320k -q:a 0");
    }

    [Fact]
    public void Optimisations_AreAddedForX264()
    {
        var set = H264();
        set.Optimisations = FFmpegOptimisations.All;
        set.LimitMbps = 1.5m;
        set.LimitBufferSeconds = 3;

        One(set).Should().Contain("-g 15").And.Contain("-tune film,animation,grain,stillimage,fastdecode,zerolatency")
            .And.Contain("-profile:v baseline -level 3.0 -pix_fmt yuv420p").And.Contain("-movflags +faststart")
            .And.Contain("-maxrate 1500k -bufsize 4500k");
        One(set, "mkv").Should().NotContain("faststart");

        set.Crf = 0;
        One(set).Should().NotContain("baseline", "the baseline profile cannot be lossless");
    }

    [Fact]
    public void X265_GetsOnlyTheTuningItKnows()
    {
        var set = H264();
        set.VideoCodec = "libx265";
        set.Optimisations = FFmpegOptimisations.Film | FFmpegOptimisations.Grain | FFmpegOptimisations.FastDecode | FFmpegOptimisations.OldDevices;

        One(set).Should().Contain("-tune grain").And.NotContain("film").And.NotContain("fastdecode").And.NotContain("baseline");
    }

    [Fact]
    public void Vp9_IsNotGivenOptimisationsOfOtherEncoders()
    {
        var set = FFmpegOptionSet.From("Mine", ConversionPreset.WebM_VP9, null, null, null);
        set.Optimisations = FFmpegOptimisations.All;
        set.LimitMbps = 1;

        One(set, "webm").Should().Be("-c:v libvpx-vp9 -crf 31 -c:a libopus -b:a 128k");
    }

    [Theory]
    [InlineData("h264_nvenc", "-rc vbr -cq 23 -b:v 0", "-preset p7")]
    [InlineData("hevc_amf", "-rc cqp -qp_i 23 -qp_p 23", "-quality quality")]
    public void CardEncoders_GetTheirOwnNamesForQualityAndSpeed(string encoder, string quality, string speed)
    {
        var set = H264();
        set.VideoCodec = encoder;
        set.AdditionalArgs = "-preset veryslow";

        One(set).Should().Contain(quality).And.Contain(speed).And.NotContain("-crf").And.NotContain("veryslow");
    }

    [Fact]
    public void TwoPasses_AreTwoRuns_AndOnlyTheSecondWritesTheFile()
    {
        var set = H264();
        set.TwoPass = true;
        set.VideoBitrate = "900k";

        var passes = ConversionCommand.Build(set.ToPreset(), "mp4");

        passes.Select(p => p.WritesOutput).Should().Equal(false, true);
        passes[0].OutputOptions.Should().Be("-c:v libx264 -b:v 900k -an -pass 1 -f null");
        passes[1].OutputOptions.Should().Be("-c:v libx264 -b:v 900k -c:a aac -b:a 192k -pass 2");

        set.VideoCodec = "libx265";
        set.AdditionalArgs = "-x265-params log-level=error";
        ConversionCommand.Build(set.ToPreset(), "mp4")[1].OutputOptions.Should().EndWith("-x265-params log-level=error:pass=2");

        set.VideoCodec = "h264_nvenc";
        One(set).Should().Contain("-b:v 900k").And.Contain("-multipass fullres");
    }

    [Fact]
    public void OtherOutputs_HaveCommandsOfTheirOwn()
    {
        var set = H264();
        set.HardwareDecoding = "auto";
        set.Output = FFmpegOutput.Gif;
        One(set, "gif").Should().BeEmpty();
        set.BetterPalette = true;
        One(set, "gif").Should().Contain("palettegen").And.Contain("paletteuse");
        ConversionCommand.Build(set.ToPreset(), "gif").Single().InputOptions.Should().EndWith("-hwaccel auto");

        set.Output = FFmpegOutput.Merge;
        One(set).Should().Be("-map 0:v -map 1:a -c copy");

        set.Output = FFmpegOutput.Thumbnail;
        One(set, "jpg").Should().Be("-vf thumbnail -frames:v 1 -update 1");
        set.Source = FFmpegSource.Thumbnail;
        One(set, "png").Should().Be("-frames:v 1 -update 1");
    }

    [Fact]
    public void OnlyAdditionalArguments_LeavesEverythingElseOut()
    {
        var set = H264();
        set.HardwareDecoding = "auto";
        set.TwoPass = true;
        set.VideoBitrate = "1M";
        set.AdditionalArgs = "-c copy";
        set.OnlyAdditionalArgs = true;

        ConversionCommand.Describe(set.ToPreset(), "a.mkv", "a.mp4").Should().Be("ffmpeg -hide_banner -i \"a.mkv\" -c copy \"a.mp4\"");
    }

    [Fact]
    public void NoAudio_LeavesTheSoundOut()
    {
        var set = H264();
        set.NoAudio = true;
        One(set).Should().Be("-c:v libx264 -crf 23 -an");
    }

    [Theory]
    [InlineData(FFmpegOutput.Media)]
    [InlineData(FFmpegOutput.Gif)]
    public void AThumbnail_OnlyBecomesAPicture(FFmpegOutput chosen)
    {
        var set = H264();
        set.AdditionalArgs = null;
        set.Output = chosen;
        set.Source = FFmpegSource.Thumbnail;

        set.FileNameFor("talk.png").Should().Be("talk_png.png");
        One(set, "png").Should().Be("-frames:v 1 -update 1");
    }

    // ===== With FFmpeg itself, where it is installed =====

    public static TheoryData<string, FFmpegOptionSet, string, string?> RealConversions()
    {
        FFmpegOptionSet Set(Action<FFmpegOptionSet> change)
        {
            var set = H264();
            set.AdditionalArgs = "-preset ultrafast";
            change(set);
            return set;
        }

        return new TheoryData<string, FFmpegOptionSet, string, string?>
        {
            { "everything", Set(s => { s.Optimisations = FFmpegOptimisations.All & ~FFmpegOptimisations.Animation; s.LimitMbps = 1; }), "h264", "aac" },
            { "x265", Set(s => { s.VideoCodec = "libx265"; s.Optimisations = FFmpegOptimisations.All; }), "hevc", "aac" },
            { "two passes", Set(s => { s.TwoPass = true; s.VideoBitrate = "200k"; }), "h264", "aac" },
            { "two passes x265", Set(s => { s.VideoCodec = "libx265"; s.TwoPass = true; s.VideoBitrate = "200k"; }), "hevc", "aac" },
            { "no sound", Set(s => s.NoAudio = true), "h264", null },
            { "gif", Set(s => { s.Output = FFmpegOutput.Gif; s.AdditionalArgs = null; }), "gif", null },
            { "better gif", Set(s => { s.Output = FFmpegOutput.Gif; s.BetterPalette = true; s.Resolution = "80x60"; s.AdditionalArgs = null; }), "gif", null },
            { "picture", Set(s => { s.Output = FFmpegOutput.Thumbnail; s.AdditionalArgs = null; }), "mjpeg", null },
            { "merge", Set(s => { s.Output = FFmpegOutput.Merge; s.AdditionalArgs = null; }), "h264", "mp3" },
            { "own arguments", Set(s => { s.OnlyAdditionalArgs = true; s.AdditionalArgs = "-c copy"; }), "h264", "aac" }
        };
    }

    [Theory]
    [MemberData(nameof(RealConversions), DisableDiscoveryEnumeration = true)]
    public async Task FFmpeg_AcceptsTheCommands(string name, FFmpegOptionSet set, string videoCodec, string? audioCodec)
    {
        var folder = Directory.CreateTempSubdirectory("jo3ba conversion ").FullName;
        try
        {
            var input = Path.Combine(folder, "talk one.mp4");
            if (!await MakeAsync($"-f lavfi -i testsrc=s=160x120:r=10:d=1 -f lavfi -i sine=d=1 -c:v libx264 -pix_fmt yuv420p -c:a aac \"{input}\"") ||
                !await MakeAsync($"-f lavfi -i sine=d=1 \"{Path.ChangeExtension(input, ".mp3")}\""))
            {
                log.WriteLine("FFmpeg is not installed here: not checked");
                return;
            }

            var service = new ConversionService(new AppSettings(), Mock.Of<IVideoRepository>(), Mock.Of<ILoggerService>());
            var output = Path.Combine(folder, set.FileNameFor(input));
            var reports = new List<double>();

            await service.ConvertVideoAsync(input, output, set.ToPreset(), new Reports(reports));

            var made = await FFProbe.AnalyseAsync(output);
            made.PrimaryVideoStream!.CodecName.Should().Be(videoCodec, name);
            made.PrimaryAudioStream?.CodecName.Should().Be(audioCodec);
            (made.PrimaryAudioStream == null).Should().Be(audioCodec == null);
            reports.Should().BeInAscendingOrder().And.EndWith(100);
            Directory.GetFiles(folder).Should().HaveCount(3, "the first pass leaves nothing behind");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Merge_WithoutAnAudioFile_SaysSo()
    {
        var folder = Directory.CreateTempSubdirectory("jo3ba-merge-").FullName;
        try
        {
            var input = Path.Combine(folder, "talk.mp4");
            if (!await MakeAsync($"-f lavfi -i testsrc=s=160x120:r=10:d=1 \"{input}\""))
            {
                log.WriteLine("FFmpeg is not installed here: not checked");
                return;
            }

            var set = H264();
            set.Output = FFmpegOutput.Merge;
            var service = new ConversionService(new AppSettings(), Mock.Of<IVideoRepository>(), Mock.Of<ILoggerService>());

            await FluentActions.Awaiting(() => service.ConvertVideoAsync(input, Path.Combine(folder, "out.mp4"), set.ToPreset()))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage("*talk.mp4*");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_StopsFFmpegAndLeavesNoHalfFile(bool inTheSecondPass)
    {
        var folder = Directory.CreateTempSubdirectory("jo3ba-cancel-").FullName;
        try
        {
            var input = Path.Combine(folder, "long.mp4");
            if (!await MakeAsync($"-f lavfi -i testsrc2=s=1280x720:r=30:d=20 -c:v libx264 -preset ultrafast \"{input}\""))
            {
                log.WriteLine("FFmpeg is not installed here: not checked");
                return;
            }

            var set = H264();
            set.AdditionalArgs = inTheSecondPass ? null : "-preset veryslow";
            set.TwoPass = inTheSecondPass;
            set.VideoBitrate = "4M";
            var output = Path.Combine(folder, "out.mp4");
            using var cancel = new CancellationTokenSource();
            var service = new ConversionService(new AppSettings(), Mock.Of<IVideoRepository>(), Mock.Of<ILoggerService>());

            var convert = service.ConvertVideoAsync(input, output, set.ToPreset(), null, cancel.Token);
            for (var i = 0; i < 400 && !File.Exists(output); i++)
                await Task.Delay(50);
            await cancel.CancelAsync();

            await FluentActions.Awaiting(() => convert).Should().ThrowAsync<OperationCanceledException>();
            File.Exists(output).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static async Task<bool> MakeAsync(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("ffmpeg", "-v error -y " + arguments) { CreateNoWindow = true, UseShellExecute = false })!;
            await process.WaitForExitAsync();
            process.ExitCode.Should().Be(0);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private sealed class Reports(List<double> values) : IProgress<double>
    {
        public void Report(double value)
        {
            lock (values)
                values.Add(value);
        }
    }
}
