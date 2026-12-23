using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A part cut out of a downloaded file has what a clip downloaded by yt-dlp has: the details, the cover, and all chapters of
/// the video at their own times. Uses the FFmpeg on this computer; without one there is nothing to check.
/// </summary>
public sealed class CutPartTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "CutPart", Guid.NewGuid().ToString("N"));
    private readonly VideoCutService _service;

    public CutPartTests()
    {
        Directory.CreateDirectory(_folder);
        var settings = new AppSettings { FFmpegPath = "ffmpeg" };
        _service = new VideoCutService(null!, settings, new FfmpegSplitMediaTool());
    }

    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData("mp4", false)]
    [InlineData("mp4", true)]
    [InlineData("mkv", false)]
    [InlineData("mkv", true)]
    [InlineData("m4a", false)]
    [InlineData("m4a", true)]
    [InlineData("mp3", false)]
    [InlineData("flac", false)]
    [InlineData("opus", false)]
    public async Task APart_ShouldKeepTheCoverTheDetailsAndTheChapters(string extension, bool reEncode)
    {
        if (await MakeAsync(extension) is not { } whole)
            return;
        var output = Path.Combine(_folder, "out", "part." + extension);

        (await _service.CutPartAsync(whole, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(18), output, reEncode)).Should().BeNull();

        var before = await ProbeAsync(whole);
        var part = await ProbeAsync(output);
        part.Seconds.Should().BeInRange(5.5, 8);
        part.Title.Should().Be("Talk");
        part.Streams.Should().BeEquivalentTo(before.Streams);
        if (extension != "opus" && extension != "flac")
            part.Chapters.Should().Equal(before.Chapters).And.HaveCount(2);
        Directory.GetFiles(Path.GetDirectoryName(output)!).Should().ContainSingle();
    }

    [Fact]
    public async Task APartAfterTheEnd_ShouldSaySo()
    {
        if (await MakeAsync("m4a") is not { } whole)
            return;

        (await _service.CutPartAsync(whole, TimeSpan.FromSeconds(30), null, Path.Combine(_folder, "part.m4a"), false)).Should().Contain("only 0:20 long");
    }

    [Fact]
    public void FFmpegsList_ShouldBeRead()
    {
        var streams = MediaStreams.Read("""
              Stream #0:0[0x1](und): Video: h264 (High) (avc1 / 0x31637661), yuv420p, 320x180 (default)
              Stream #0:1(eng): Audio: aac (LC), 44100 Hz, stereo, fltp (default)
              Stream #0:3: Attachment: none
              Stream #0:4: Video: mjpeg (Baseline), yuvj420p(pc), 320x180, 90k tbn (attached pic)
            """);

        streams.Videos.Should().Be(1);
        streams.Attachments.Should().Be(1);
        streams.Covers.Should().Equal(4);
    }

    /// <summary>A file of 20 seconds with a cover, a title and two chapters; null without FFmpeg.</summary>
    private async Task<string?> MakeAsync(string extension)
    {
        var cover = Path.Combine(_folder, "cover.jpg");
        if (await RunAsync("ffmpeg", $"-f lavfi -i color=red:s=64x64 -frames:v 1 \"{cover}\"") == null)
            return null;
        var chapters = Path.Combine(_folder, "chapters.txt");
        await File.WriteAllTextAsync(chapters, ";FFMETADATA1\ntitle=Talk\n[CHAPTER]\nTIMEBASE=1/1\nSTART=0\nEND=11\ntitle=One\n[CHAPTER]\nTIMEBASE=1/1\nSTART=11\nEND=20\ntitle=Two\n");
        var tag = Path.Combine(_folder, "picture.txt");
        await File.WriteAllTextAsync(tag, VideoCutPlan.PictureTag(await File.ReadAllBytesAsync(cover), "image/jpeg"));
        var file = Path.Combine(_folder, "whole." + extension);
        const string sound = "-f lavfi -i sine=440:duration=20 ";
        const string picture = "-f lavfi -i testsrc=s=64x64:r=10:d=20 ";
        const string details = "-map_metadata 1 -map_chapters 1 ";
        var arguments = extension switch
        {
            "mp4" => $"{sound}-i \"{chapters}\" -i \"{cover}\" {picture}-map 3 -map 0 -map 2 {details}-g 10 -c:v:1 copy -disposition:v:1 attached_pic",
            "mkv" => $"{sound}-i \"{chapters}\" {picture}-map 2 -map 0 {details}-g 10 -attach \"{cover}\" -metadata:s:t:0 mimetype=image/jpeg -metadata:s:t:0 filename=cover.jpg",
            "opus" => $"{sound}-i \"{chapters}\" -i \"{tag}\" -map 0 {details}-map_metadata:s:a:0 2:g",
            _ => $"{sound}-i \"{chapters}\" -i \"{cover}\" -map 0 -map 2 {details}-c:v copy -disposition:v:0 attached_pic"
        };
        (await RunAsync("ffmpeg", $"{arguments} \"{file}\"")).Should().BeEmpty();
        return file;
    }

    private async Task<(double Seconds, string? Title, List<string> Streams, List<string> Chapters)> ProbeAsync(string file)
    {
        var json = await RunAsync("ffprobe", $"-of json -show_format -show_streams -show_chapters \"{file}\"");
        using var document = JsonDocument.Parse(json!);
        var root = document.RootElement;
        var streams = root.GetProperty("streams").EnumerateArray().ToList();
        var title = streams.Append(root.GetProperty("format")).Select(TitleOf).FirstOrDefault(t => t != null);
        return (Number(root.GetProperty("format").GetProperty("duration")), title,
            streams.Select(s => $"{s.GetProperty("codec_name").GetString()} {s.GetProperty("disposition").GetProperty("attached_pic")}").ToList(),
            root.GetProperty("chapters").EnumerateArray().Select(c => FormattableString.Invariant($"{Number(c.GetProperty("start_time")):0.0} {TitleOf(c)}")).ToList());

        static double Number(JsonElement value) => double.Parse(value.GetString()!, System.Globalization.CultureInfo.InvariantCulture);

        static string? TitleOf(JsonElement element) =>
            element.TryGetProperty("tags", out var tags) && tags.EnumerateObject().FirstOrDefault(t => t.Name.Equals("title", StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.String } tag
                ? tag.Value.GetString()
                : null;
    }

    /// <summary>What a tool printed; null when it is not installed.</summary>
    private static async Task<string?> RunAsync(string tool, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(tool, "-v error " + (tool == "ffmpeg" ? "-y " : "") + arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            var error = process.StandardError.ReadToEndAsync();
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return output + await error;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
