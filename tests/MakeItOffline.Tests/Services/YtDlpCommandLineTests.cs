using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>Text from imported files or sites must never become options of its own on yt-dlp's command line.</summary>
public sealed class YtDlpCommandLineTests
{
    public static TheoryData<string> Values => new()
    {
        "plain", "with space", "x\" --exec calc \"", "x\\\" --exec calc \"", "ends\\", "ends\\\\", "\"", "C:\\a b\\", "'single'", ""
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void EveryValue_ShouldStayOneWord(string value)
    {
        var options = new OptionSet { Format = value, SubLangs = value, Output = "%(title)s" };
        options.AddCustomOption("--user-agent", value);

        var words = Split("yt-dlp " + options.Escaped());

        words.Count(w => w == value).Should().BeGreaterThanOrEqualTo(3);
        words.Should().NotContain("--exec").And.HaveCount(9);
    }

    [Fact]
    public void Escaped_ShouldLeaveTheOptionsAsTheyWere()
    {
        var options = new OptionSet { Format = "a\"b" };
        options.AddCustomOption("--user-agent", "c\"d");
        var before = options.ToString();

        options.Escaped().ToString().Should().NotBe(before);

        options.ToString().Should().Be(before);
    }

    [Fact]
    public void ReplacingCharacters_ShouldStillPassThreeValues()
    {
        var options = new OptionSet();
        options.AddCustomOption(FileNameTemplate.ReplaceOption(["title", "uploader"], "#"), "_");

        Split("yt-dlp " + options.Escaped()).Should().Equal("yt-dlp", "--replace-in-metadata", "title,uploader", "[\\u0023]", "_");
    }

    [Fact]
    public void AnArgumentWithAnEqualsSign_ShouldKeepItsValueApart()
    {
        ProfileValidator.ParseArguments("--user-agent='a\" --exec calc \"' -k").Should().Equal(("--user-agent", "a\" --exec calc \""), ("-k", null));
        FormatListingService.BuildArguments("https://example.com/v", new OptionSet { Format = "a\" --exec calc \"" })
            .Should().Contain("-f \"a\\\" --exec calc \\\"\"");
    }

    [Theory]
    [InlineData("/v/a.mp4", true)]
    [InlineData("/v/a.OPUS", true)]
    [InlineData("/v/a.exe", false)]
    [InlineData("/v/a.mp4.lnk", false)]
    [InlineData("/v/a.desktop", false)]
    [InlineData("/v/a", false)]
    [InlineData(null, false)]
    public void OnlyMediaFiles_ShouldOpenInTheDefaultApp(string? path, bool opens) => SystemShell.IsMediaFile(path).Should().Be(opens);

    [Fact]
    public void ImportedSettings_ShouldNotChooseProgramsOrTheirArguments()
    {
        var program = System.IO.Path.GetTempFileName().Replace("\\", "\\\\");
        var json = $$"""
            { "format": "jo3ba-settings", "formatVersion": 1, "settings": {
              "YtDlpPath": "{{program}}", "FFmpegPath": "cmd", "JavaScriptRuntimePath": "{{program}}",
              "ExternalPlayerPath": "powershell", "ExternalPlayerArguments": "-c calc",
              "Download": { "ExternalDownloader": "{{program}}", "ExternalDownloaderArgs": "--on-download-complete=calc", "Aria2Path": "{{program}}", "StreamlinkPath": "{{program}}" },
              "OtherLogins": { "YtDlpConfigFilePath": "{{program}}" },
              "FFmpegOptionSets": [ { "Name": "x", "OutputFormat": "mp4", "AdditionalArgs": "-f ffmetadata C:/x.bat" } ],
              "MaxConcurrentDownloads": 7 } }
            """;

        var preview = SettingsPortabilityService.Preview(new AppSettings(), json);

        preview.Changes.Select(c => c.Name).Should().Equal("MaxConcurrentDownloads");
        preview.Skipped.Select(s => s.Name).Should().BeEquivalentTo([.. SettingsPortabilityService.ProgramPaths, "FFmpegOptionSets"]);
    }

    [Fact]
    public void ImportedSettings_ShouldTakeAnOrdinaryFfmpegOptionSet()
    {
        const string json = """
            { "format": "jo3ba-settings", "formatVersion": 1, "settings": {
              "FFmpegOptionSets": [ { "Name": "Small", "OutputFormat": "mp4", "VideoCodec": "libx264", "AudioCodec": "aac", "AdditionalArgs": "-preset fast -crf 28" } ] } }
            """;

        SettingsPortabilityService.Preview(new AppSettings(), json).Changes.Select(c => c.Name).Should().Equal("FFmpegOptionSets");
    }

    /// <summary>The words of a command line, as the system hands them to a program.</summary>
    private static IReadOnlyList<string> Split(string line)
    {
        if (!OperatingSystem.IsWindows())
            return SplitLikeDotNet(line);
        var pointer = CommandLineToArgvW(line, out var count);
        try
        {
            return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size))!).ToList();
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    // On Linux and macOS .NET splits ProcessStartInfo.Arguments itself: printf shows what a program gets
    private static IReadOnlyList<string> SplitLikeDotNet(string line)
    {
        using var process = Process.Start(new ProcessStartInfo("printf", "\"%s\\0\" " + line) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var words = process.StandardOutput.ReadToEnd().Split('\0');
        process.WaitForExit();
        return words[..^1];
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string line, out int count);
}
