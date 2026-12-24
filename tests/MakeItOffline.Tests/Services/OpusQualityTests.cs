using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Metadata;
using static MakeItOffline.Tests.Helpers.DownloadHarness;

namespace MakeItOffline.Tests.Services;

/// <summary>The Opus encoder takes at most 256 kbps for each channel and refuses more.</summary>
public sealed class OpusQualityTests : IAsyncLifetime
{
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync() => _harness = await DownloadHarness.CreateAsync();

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    /// <param name="channels">Of the video's sound formats; 0 is a format whose channels the site does not tell.</param>
    private async Task<string> QualityAsync(string kbps, params int[] channels)
    {
        _harness.Downloads.Clear();
        _harness.Details.Formats = channels.Select((count, index) => new FormatData
        {
            FormatId = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            VideoCodec = "none",
            AudioCodec = "mp4a.40.2",
            AudioChannels = count == 0 ? null : count
        }).Append(new FormatData { FormatId = "v", VideoCodec = "vp9", AudioCodec = "none" }).ToArray();
        await _harness.RunAsync(new DownloadProfile { Name = "O", AudioOnly = true, AudioFormat = "opus", AudioQuality = kbps });
        return Last(_harness.Downloads.Single(), "--audio-quality")!;
    }

    [Theory]
    [InlineData("192", "192K", 1)]
    [InlineData("256", "256K", 1)]
    [InlineData("320", "256K", 1)]
    [InlineData("320", "256K")]
    [InlineData("320", "256K", 0)]
    [InlineData("320", "256K", 2, 1)]
    [InlineData("320", "320K", 2)]
    [InlineData("320", "320K", 2, 6)]
    [InlineData("600", "512K", 2)]
    public async Task ABitRate_ShouldBeOneTheChannelsAllow(string kbps, string quality, params int[] channels) =>
        (await QualityAsync(kbps, channels)).Should().Be(quality);

    [Fact]
    public async Task OtherFormatsAndTheProfilesOwnArguments_ShouldStay()
    {
        await _harness.RunAsync(new DownloadProfile { Name = "M", AudioOnly = true, AudioFormat = "mp3", AudioQuality = "320" });
        await _harness.RunAsync(new DownloadProfile { Name = "Own", AudioOnly = true, AudioFormat = "opus", AudioQuality = "320", CustomArguments = "--audio-quality 100K" },
            url: "https://www.youtube.com/watch?v=bbbbbbbbbbb");

        Last(_harness.Downloads[0], "--audio-quality").Should().Be("320K");
        Last(_harness.Downloads[1], "--audio-quality").Should().Be("100K");
        new DownloadProfile { Name = "O", AudioOnly = true, AudioFormat = "opus", AudioQuality = "320" }.ToYtDlpOptions().Should().Contain("--audio-quality 256K");
    }

    [Fact]
    public async Task EveryBitRate_ShouldEncode_MonoAndStereo()
    {
        var runs = new List<Task<int?>>();
        foreach (var kbps in new[] { "600", "320", "256", "192", "128" })
        {
            foreach (var channels in new[] { 1, 2 })
            {
                var rate = await QualityAsync(kbps, channels);
                runs.AddRange(new[] { 22050, 44100, 48000 }.Select(sampleRate => EncodeAsync(
                    $"-f lavfi -i sine=440:sample_rate={sampleRate}:duration=1 -ac {channels} -acodec libopus -b:a {rate} \"{Path.Combine(_harness.Folder, $"{kbps}-{sampleRate}-{channels}.opus")}\"")));
            }
        }

        runs.Add(EncodeAsync($"-f lavfi -i sine=440:duration=1 -ac 1 -acodec libopus -b:a 320K \"{Path.Combine(_harness.Folder, "refused.opus")}\""));
        var exits = await Task.WhenAll(runs);
        // Null: FFmpeg is not installed
        if (exits.Contains(null))
            return;

        exits[..^1].Should().OnlyContain(exit => exit == 0);
        exits[^1].Should().NotBe(0, "the encoder refuses it, which is why there is a limit");
        Directory.GetFiles(_harness.Folder, "*-*.opus").Should().HaveCount(30).And.OnlyContain(file => new FileInfo(file).Length > 1000);
    }

    /// <summary>FFmpeg's exit code; null when it is not installed.</summary>
    private static async Task<int?> EncodeAsync(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("ffmpeg", "-v error -y " + arguments) { CreateNoWindow = true, UseShellExecute = false })!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
