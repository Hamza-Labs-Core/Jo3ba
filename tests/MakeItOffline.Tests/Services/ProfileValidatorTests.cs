using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A profile changes the file name and the yt-dlp options only: never the folder, the companion files or safety.
/// </summary>
public sealed class ProfileValidatorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("%(title)s.%(ext)s")]
    [InlineData("%(upload_date)s - %(title)s [%(id)s].%(ext)s")]
    public void FileNameTemplate_ShouldAcceptFileNames(string? template)
    {
        ProfileValidator.ValidateOutputTemplate(template).Should().BeNull();
    }

    [Theory]
    [InlineData("%(uploader)s/%(title)s.%(ext)s", "folder")]
    [InlineData(@"Music\%(title)s.%(ext)s", "folder")]
    [InlineData("..%(title)s.%(ext)s", "..")]
    [InlineData("%(channel)s - %(title)s.%(ext)s", "%(channel)s")]
    [InlineData("%(uploader)s - %(title)s.%(ext)s", "%(uploader)s")]
    [InlineData("%(title)s", "%(ext)s")]
    [InlineData("%(title)s?.%(ext)s", "cannot be in a file name")]
    public void FileNameTemplate_ShouldRefuseWhatWouldLeaveTheChannelFolder(string template, string reason)
    {
        ProfileValidator.ValidateOutputTemplate(template).Should().Contain(reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("--no-mtime")]
    [InlineData("--limit-rate 2M --sponsorblock-remove \"sponsor,intro\"")]
    [InlineData("--retries -1")]
    [InlineData("--postprocessor-args \"ffmpeg:-ac 2\"")]
    public void ExtraArguments_ShouldAcceptOptions(string? arguments)
    {
        ProfileValidator.ValidateCustomArguments(arguments).Should().BeNull();
    }

    [Theory]
    [InlineData("--exec \"rm x\"", "--exec")]
    [InlineData("--exec-before-download echo", "--exec-before-download")]
    [InlineData("-o %(title)s.%(ext)s", "-o")]
    [InlineData("-o%(title)s.%(ext)s", "-o")]
    [InlineData("--output=x.%(ext)s", "--output")]
    [InlineData("-P C:\\Temp", "-P")]
    [InlineData("--paths temp:x", "--paths")]
    [InlineData("--config-location x.conf", "--config-location")]
    [InlineData("--batch-file urls.txt", "--batch-file")]
    [InlineData("-a urls.txt", "-a")]
    [InlineData("--download-archive done.txt", "--download-archive")]
    public void ExtraArguments_ShouldRefuseWhatBreaksFoldersOrSafety(string arguments, string refused)
    {
        ProfileValidator.ValidateCustomArguments(arguments).Should().Contain(refused).And.Contain("cannot be used");
    }

    [Fact]
    public void ExtraArguments_WithAnUnclosedQuote_ShouldSaySo()
    {
        ProfileValidator.ValidateCustomArguments("--sponsorblock-remove \"sponsor").Should().Contain("quote");
    }

    [Fact]
    public void ExtraArguments_WithAUrlOrOtherWord_ShouldSayOnlyOptionsAreAllowed()
    {
        ProfileValidator.ValidateCustomArguments("https://example.com/other").Should().Contain("not an option");
    }

    [Fact]
    public void ParseArguments_ShouldKeepQuotedValuesTogether()
    {
        var parsed = ProfileValidator.ParseArguments("--no-mtime --sponsorblock-remove \"sponsor, intro\" --retries -1");

        parsed.Select(p => (p.Flag, p.Value)).Should().Equal(
            ("--no-mtime", null),
            ("--sponsorblock-remove", "sponsor, intro"),
            ("--retries", "-1"));
    }

    [Fact]
    public void ParseArguments_ShouldReadMinus4AndMinus6AsOptions_AndOtherNumbersAsValues()
    {
        var parsed = ProfileValidator.ParseArguments("-R 7 -4 --retries -1 -6");

        parsed.Select(p => (p.Flag, p.Value)).Should().Equal(
            ("-R", "7"),
            ("-4", null),
            ("--retries", "-1"),
            ("-6", null));
        ProfileValidator.ValidateCustomArguments("--no-mtime -4").Should().BeNull();
    }

    [Fact]
    public void Validate_ShouldReturnTheFirstProblemOfAProfile()
    {
        ProfileValidator.Validate(new DownloadProfile { Name = " " }).Should().Contain("name");
        ProfileValidator.Validate(new DownloadProfile { Name = new string('x', 101) }).Should().Contain("100");
        ProfileValidator.Validate(new DownloadProfile { Name = "Fine", OutputTemplate = "a/b.%(ext)s" }).Should().NotBeNull();
        ProfileValidator.Validate(new DownloadProfile { Name = "Fine", CustomArguments = "--exec x" }).Should().NotBeNull();
        ProfileValidator.Validate(new DownloadProfile { Name = "Fine", CustomArguments = "--no-mtime" }).Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("(?i)intro|outro")]
    [InlineData("^Sponsor")]
    [InlineData("*10:15-15:00")]
    public void RemoveChapters_ShouldAcceptRegularExpressionsAndTimeRanges(string? pattern)
    {
        ProfileValidator.ValidateRemoveChapters(pattern).Should().BeNull();
    }

    [Theory]
    [InlineData("(", "regular expression")]
    [InlineData("[intro", "regular expression")]
    [InlineData("say \"hi\"", "double quotes")]
    [InlineData("intro\noutro", "line breaks")]
    public void RemoveChapters_ShouldRefuseWhatYtDlpCannotTake(string pattern, string problem)
    {
        ProfileValidator.ValidateRemoveChapters(pattern).Should().Contain(problem);
        ProfileValidator.Validate(new DownloadProfile { Name = "Fine", RemoveChapters = pattern }).Should().NotBeNull();
    }

    [Fact]
    public void RemoveChapters_ShouldRefuseTooLongPatterns()
    {
        ProfileValidator.ValidateRemoveChapters(new string('a', 501)).Should().Contain("500");
    }
}
