using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// File-name rules: templates are checked, previewed and turned into yt-dlp options; the channel's or playlist's rules
/// win over the profile's, which win over Settings'.
/// </summary>
public sealed class FileNameTemplateTests
{
    private readonly ILoggerService _logger = new Mock<ILoggerService>().Object;

    [Theory]
    [InlineData("%(title)s.%(ext)s")]
    [InlineData("%(upload_date)s - %(title)s.%(ext)s")]
    [InlineData("%(channel)s - %(title)s.%(ext)s")]
    [InlineData("%(playlist_index)03d - %(title)s.%(ext)s")]
    [InlineData("%(title).80s [%(id)s].%(ext)s")]
    [InlineData("%(upload_date>%Y-%m-%d)s %(title)s.%(ext)s")]
    [InlineData("%(release_date,upload_date)s %(title)s.%(ext)s")]
    [InlineData("%(series|No series)s - %(title)s.%(ext)s")]
    [InlineData("100%% %(title)s.%(ext)s")]
    public void Validate_ShouldAcceptTemplatesYtDlpReads(string template)
    {
        FileNameTemplate.Validate(template).Should().BeNull();
    }

    [Theory]
    [InlineData("%(nosuchfield)s.%(ext)s", "nosuchfield")]
    [InlineData("%(title.%(ext)s", "%(ext)s")]
    [InlineData("%(title)s.%(ext", "not finished")]
    [InlineData("%(title).%(ext)s", "needs a type")]
    [InlineData("%()s.%(ext)s", "names no field")]
    [InlineData("%(title)s", "%(ext)s")]
    [InlineData("%(channel)s/%(title)s.%(ext)s", "file name only")]
    [InlineData(@"..\%(title)s.%(ext)s", "file name only")]
    [InlineData("..%(title)s.%(ext)s", "'..'")]
    [InlineData("%(title)s?.%(ext)s", "cannot be in a file name")]
    [InlineData("%(title)s\n.%(ext)s", "control characters")]
    public void Validate_ShouldRefuseBadFieldsAndUnsafePathParts(string template, string reason)
    {
        FileNameTemplate.Validate(template).Should().Contain(reason);
    }

    [Fact]
    public void Validate_ShouldRefuseATooLongTemplate()
    {
        FileNameTemplate.Validate(new string('a', 500) + "%(ext)s").Should().Contain("500");
    }

    [Theory]
    [InlineData(5, "between")]
    [InlineData(251, "between")]
    public void ValidateRules_ShouldRefuseALengthOutOfRange(int length, string reason)
    {
        FileNameTemplate.ValidateRules(new FileNameRules { MaxLength = length }).Should().Contain(reason);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("\\")]
    [InlineData("\"")]
    [InlineData("%")]
    [InlineData("12345678901")]
    public void ValidateRules_ShouldRefuseAReplacementThatCannotBeInAFileName(string with)
    {
        FileNameTemplate.ValidateRules(new FileNameRules { ReplaceCharacters = "#", ReplaceWith = with }).Should().NotBeNull();
    }

    [Fact]
    public void ValidateRules_ShouldAcceptEmptyReplacementAndCommonOptions()
    {
        FileNameTemplate.ValidateRules(new FileNameRules
        {
            Template = "%(title)s.%(ext)s",
            RestrictToAscii = true,
            WindowsSafe = true,
            MaxLength = 120,
            ReplaceCharacters = "#&!\"",
            ReplaceWith = string.Empty
        }).Should().BeNull();
    }

    [Theory]
    [InlineData(null, "How To Build Offline Archives.mp4")]
    [InlineData("%(upload_date)s - %(title)s.%(ext)s", "20261210 - How To Build Offline Archives.mp4")]
    [InlineData("%(channel)s - %(title)s.%(ext)s", "Tech Archive - How To Build Offline Archives.mp4")]
    [InlineData("%(playlist_index)03d - %(title)s.%(ext)s", "001 - How To Build Offline Archives.mp4")]
    [InlineData("%(title)s [%(id)s].%(ext)s", "How To Build Offline Archives [dQw4w9WgXcQ].mp4")]
    [InlineData("%(upload_date>%Y-%m-%d)s %(title)s.%(ext)s", "2026-12-10 How To Build Offline Archives.mp4")]
    [InlineData("%(title).6s.%(ext)s", "How To.mp4")]
    [InlineData("%(series|No series)s.%(ext)s", "No series.mp4")]
    [InlineData("%(series,channel)s.%(ext)s", "Tech Archive.mp4")]
    public void Preview_ShouldFillTheFieldsAsYtDlpWould(string? template, string expected)
    {
        FileNameTemplate.Preview(new FileNameRules { Template = template }).Should().Be(expected);
    }

    [Fact]
    public void Preview_WithRestrictedNames_ShouldUseUnderscoresInTheFieldsOnly()
    {
        var rules = new FileNameRules { Template = "%(upload_date)s - %(title)s.%(ext)s", RestrictToAscii = true };

        FileNameTemplate.Preview(rules).Should().Be("20261210 - How_To_Build_Offline_Archives.mp4");
    }

    [Fact]
    public void Preview_WithAMaximumLength_ShouldCutTheNameBeforeItsExtension()
    {
        FileNameTemplate.Preview(new FileNameRules { MaxLength = 10 }, "mkv").Should().Be("How To Bui.mkv");
    }

    [Fact]
    public void Preview_WithReplacedCharacters_ShouldChangeTheTextFieldsOnly()
    {
        var rules = new FileNameRules { Template = "%(title)s [%(id)s].%(ext)s", ReplaceCharacters = " W", ReplaceWith = "-" };

        FileNameTemplate.Preview(rules).Should().Be("How-To-Build-Offline-Archives [dQw4w9WgXcQ].mp4", "the ID is not a text field");
    }

    [Theory]
    [InlineData("Song: Part 1", false, "Song： Part 1")]
    [InlineData("A/B", false, "A⧸B")]
    [InlineData("Café déjà vu", true, "Cafe_deja_vu")]
    [InlineData("Song: Part 1", true, "Song_-_Part_1")]
    [InlineData("مرحبا", true, "_")]
    public void Sanitize_ShouldCleanValuesLikeYtDlp(string value, bool restricted, string expected)
    {
        FileNameTemplate.Sanitize(value, restricted).Should().Be(expected);
    }

    [Fact]
    public void Resolve_ShouldPreferTheSubscriptionThenTheProfileThenSettings()
    {
        var settings = new FileNameRules { Template = "%(id)s.%(ext)s" };
        var profile = new FileNameRules { RestrictToAscii = true };
        var subscription = new FileNameRules { Template = "%(playlist_index)03d - %(title)s.%(ext)s" };

        FileNameTemplate.Resolve(subscription, profile, settings).Should().Be((subscription, FileNameSource.Subscription));
        FileNameTemplate.Resolve(null, profile, settings).Should().Be((profile, FileNameSource.Profile));
        FileNameTemplate.Resolve(new FileNameRules(), null, settings).Should().Be((settings, FileNameSource.Settings));
        FileNameTemplate.Resolve(null, null, null).Source.Should().Be(FileNameSource.Settings);
    }

    [Fact]
    public void Apply_ShouldSetTheTemplateInTheFolderAndTheOptions()
    {
        var options = new OptionSet();
        var folder = Path.Combine(Path.GetTempPath(), "jo3ba-names");

        var used = FileNameTemplate.Apply(options, new FileNameRules
        {
            Template = "%(upload_date)s - %(title)s.%(ext)s",
            RestrictToAscii = true,
            WindowsSafe = true,
            MaxLength = 80
        }, folder, _logger);

        used.Should().Be("%(upload_date)s - %(title)s.%(ext)s");
        options.Output.Should().Be(Path.Combine(folder, "%(upload_date)s - %(title)s.%(ext)s"));
        YtDlpArgs.Count(options, "--restrict-filenames").Should().Be(1);
        YtDlpArgs.Count(options, "--windows-filenames").Should().Be(1);
        YtDlpArgs.Values(options, "--trim-filenames").Should().Equal("80");
    }

    [Fact]
    public void Apply_WithATemplateThatIsNotAllowed_ShouldUseTheDefault()
    {
        var options = new OptionSet();

        FileNameTemplate.Apply(options, new FileNameRules { Template = "%(uploader)s/%(title)s.%(ext)s" }, "lib", _logger)
            .Should().Be(FileNameTemplate.Default);
        options.Output.Should().Be(Path.Combine("lib", FileNameTemplate.Default));
    }

    [Fact]
    public void Apply_WithReplacedCharacters_ShouldReplaceThemInTheTextFieldsOfTheTemplate()
    {
        var options = new OptionSet();

        FileNameTemplate.Apply(options, new FileNameRules
        {
            Template = "%(channel)s - %(title)s [%(id)s].%(ext)s",
            ReplaceCharacters = "#\"",
            ReplaceWith = "_"
        }, "lib", _logger);

        options.ToString().Should().Contain("--replace-in-metadata \"channel,title\" \"[\\u0023\\u0022]\" \"_\"");
    }

    [Fact]
    public void CharacterClass_ShouldWriteEveryCharacterAsAnEscape()
    {
        FileNameTemplate.CharacterClass("a\\\"😀").Should().Be("[\\u0061\\u005c\\u0022\\U0001f600]");
    }

    [Fact]
    public void Apply_WithPlaylistFields_ShouldGiveYtDlpThePlaceInThePlaylist()
    {
        var options = new OptionSet();

        FileNameTemplate.Apply(options, new FileNameRules { Template = "%(playlist_index)03d - %(playlist_title)s - %(title)s.%(ext)s" },
            "lib", _logger, new PlaylistPlace(4, "Lectures 2026", 7, null));

        var text = options.ToString();
        text.Should().Contain("--parse-metadata \"7:%(playlist_index)s\"");
        text.Should().Contain("--parse-metadata \"%(playlist_title|Lectures 2026)s:%(playlist_title)s\"");
    }

    [Fact]
    public void Apply_WithAPlaylistNameYtDlpWouldMisread_ShouldLeaveTheNameOut()
    {
        var options = new OptionSet();

        FileNameTemplate.Apply(options, new FileNameRules { Template = "%(playlist)s - %(title)s.%(ext)s" },
            "lib", _logger, new PlaylistPlace(4, "Talks: \"best\" of", 2, null));

        options.ToString().Should().NotContain("--parse-metadata");
    }

    [Fact]
    public void Apply_WithoutPlaylistFields_ShouldNotTouchPlaylistMetadata()
    {
        var options = new OptionSet();

        FileNameTemplate.Apply(options, new FileNameRules(), "lib", _logger, new PlaylistPlace(4, "Lectures", 7, null));

        options.ToString().Should().NotContain("--parse-metadata").And.NotContain("--replace-in-metadata");
    }

    [Fact]
    public void PredictFileName_ShouldNameThePartFileAsYtDlpWill()
    {
        var video = new VideoData { ID = "abc123", Title = "Lecture: One", UploadDate = new DateTime(2026, 3, 4) };

        FileNameTemplate.PredictFileName(new FileNameRules { Template = "%(upload_date)s %(title)s [%(id)s].%(ext)s" }, video, "webm")
            .Should().Be("20260304 Lecture： One [abc123].webm");
        FileNameTemplate.PredictFileName(null, video, "mp4").Should().Be("Lecture： One.mp4");
        FileNameTemplate.PredictFileName(new FileNameRules { Template = "%(playlist_index)03d - %(title)s.%(ext)s" }, video, "mp4",
            new PlaylistPlace(1, "List", 12, null)).Should().Be("012 - Lecture： One.mp4");
    }

    [Fact]
    public void Fields_ShouldListEachFieldOnce()
    {
        FileNameTemplate.Fields("%(title)s %(upload_date>%Y)s %(release_date,upload_date)s %(title)s.%(ext)s")
            .Should().Equal("title", "upload_date", "release_date", "ext");
    }

    [Fact]
    public void Rules_ShouldRoundTripThroughJsonAndClearWhenNothingIsSet()
    {
        var rules = new FileNameRules { Template = "%(title)s.%(ext)s", MaxLength = 90, ReplaceCharacters = "#", ReplaceWith = "" };

        var read = FileNameRules.FromJson(rules.ToJson());

        read.Should().BeEquivalentTo(rules.Normalized());
        new FileNameRules().ToJson().Should().BeNull();
        FileNameRules.FromJson("not json").Should().BeNull();
        FileNameRules.FromJson(null).Should().BeNull();
    }

    [Fact]
    public void ProfileColumns_ShouldHoldTheRules()
    {
        var profile = new DownloadProfile { Name = "Names" };
        profile.GetFileNameRules().Should().BeNull("a profile without file names follows Settings");

        profile.SetFileNameRules(new FileNameRules { Template = " %(id)s.%(ext)s ", WindowsSafe = true, ReplaceCharacters = "#", ReplaceWith = "" });

        profile.OutputTemplate.Should().Be("%(id)s.%(ext)s");
        profile.WindowsFileNames.Should().BeTrue();
        profile.ReplaceCharactersWith.Should().BeEmpty();
        var rules = profile.GetFileNameRules()!;
        rules.ReplaceWith.Should().BeEmpty();
        profile.Clone("Copy").GetFileNameRules().Should().BeEquivalentTo(rules);

        profile.SetFileNameRules(null);
        profile.GetFileNameRules().Should().BeNull();
    }

    [Fact]
    public void Presets_ShouldAllBeValidAndIncludeTheCommonChoices()
    {
        OutputTemplatePresets.All.Select(p => p.Template).Should().Contain(new[]
        {
            "%(title)s.%(ext)s",
            "%(upload_date)s - %(title)s.%(ext)s",
            "%(channel)s - %(title)s.%(ext)s",
            "%(playlist_index)03d - %(title)s.%(ext)s",
            "%(title)s [%(id)s].%(ext)s"
        });
        OutputTemplatePresets.All.Should().OnlyContain(p => FileNameTemplate.Validate(p.Template) == null && p.Label.Length > 0);
    }
}
