using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Helpers;
using Xunit;
using static MakeItOffline.Tests.Helpers.DownloadHarness;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The Vorbis encoder refuses a bit rate that is too high for mono or a low sample rate, so a profile's kbps become a
/// quality of the encoder's own scale.
/// </summary>
public sealed class VorbisQualityTests : IAsyncLifetime
{
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync() => _harness = await DownloadHarness.CreateAsync();

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private async Task<string> QualityAsync(string kbps)
    {
        _harness.Downloads.Clear();
        await _harness.RunAsync(new DownloadProfile { Name = "V" + kbps, AudioOnly = true, AudioFormat = "vorbis", AudioQuality = kbps });
        return Last(_harness.Downloads.Single(), "--audio-quality")!;
    }

    [Theory]
    [InlineData("500", "0")]
    [InlineData("320", "1")]
    [InlineData("256", "2")]
    [InlineData("192", "4")]
    [InlineData("160", "5")]
    [InlineData("128", "6")]
    [InlineData("100", "7")]
    [InlineData("96", "8")]
    [InlineData("64", "10")]
    [InlineData("32", "10")]
    public async Task ABitRate_ShouldBecomeTheQualityWithThatRate(string kbps, string quality) => (await QualityAsync(kbps)).Should().Be(quality);

    [Fact]
    public async Task YoutubeDl_ShouldGetTheEncodersOwnNumber()
    {
        _harness.Settings.YtDlpPath = "youtube-dl";

        (await QualityAsync("320")).Should().Be("9", "youtube-dl passes it on as -q:a");
    }

    [Fact]
    public async Task EveryQuality_ShouldEncode_MonoStereoAndLowSampleRates()
    {
        foreach (var kbps in new[] { "320", "256", "192", "128" })
        {
            // As yt-dlp turns its scale (0 is best) into the encoder's
            var scale = (10 - double.Parse(await QualityAsync(kbps), CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture);
            foreach (var rate in new[] { 22050, 44100, 48000 })
            {
                foreach (var channels in new[] { 1, 2 })
                {
                    var file = Path.Combine(_harness.Folder, $"{kbps}-{rate}-{channels}.ogg");
                    if (await EncodeAsync($"-f lavfi -i sine=440:sample_rate={rate}:duration=1 -ac {channels} -acodec libvorbis -q:a {scale} \"{file}\"") is not int exit)
                        return;
                    exit.Should().Be(0, file);
                    new FileInfo(file).Length.Should().BeGreaterThan(1000);
                }
            }
        }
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
