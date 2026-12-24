using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>Settings → Downloads → extra arguments for listing formats and subtitles.</summary>
public class FormatListingArgumentsTests
{
    [Fact]
    public void Arguments_ShouldBeAddedToTheListing()
    {
        var options = new OptionSet();

        FormatListingService.ApplyArguments(options, "--extractor-args youtube:player_client=tv --no-playlist");

        YtDlpArgs.Values(options, "--extractor-args").Should().Equal("youtube:player_client=tv");
        FormatListingService.BuildArguments("https://example.com/v", options)
            .Should().Contain("--extractor-args").And.EndWith("-J --no-playlist --no-warnings -- \"https://example.com/v\"");
    }

    [Theory]
    [InlineData("--no-simulate")]
    [InlineData("--print title")]
    [InlineData("-F")]
    [InlineData("--exec calc")]
    [InlineData("-o out.mp4")]
    [InlineData("https://example.com/other")]
    [InlineData("--user-agent \"open")]
    public void ArgumentsThatWouldBreakTheListing_ShouldBeRefusedAndNotUsed(string arguments)
    {
        FormatListingService.ValidateArguments(arguments).Should().NotBeNull();

        var options = new OptionSet();
        var before = options.ToString();
        FormatListingService.ApplyArguments(options, arguments);
        options.ToString().Should().Be(before);

        var settings = new AppSettings { DownloadFolder = System.IO.Path.GetTempPath() };
        settings.Download.FormatListingArguments = arguments;
        new SettingsValidator(_ => true, _ => true).Validate(settings)
            .Should().Contain(p => p.Field == SettingsFields.FormatListingArguments && p.IsError)
            .And.NotContain(p => p.Field == SettingsFields.SubtitleListingArguments);

        settings.Download.FormatListingArguments = null;
        settings.Download.SubtitleListingArguments = arguments;
        new SettingsValidator(_ => true, _ => true).Validate(settings)
            .Should().Contain(p => p.Field == SettingsFields.SubtitleListingArguments && p.IsError);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void NoArguments_ShouldAddNothing(string? arguments)
    {
        FormatListingService.ValidateArguments(arguments).Should().BeNull();
        var options = new OptionSet();
        var before = options.ToString();
        FormatListingService.ApplyArguments(options, arguments);
        options.ToString().Should().Be(before);
    }
}
