using System;
using System.IO;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The rules behind the download options taken from Tartube: format strings and conversions in profiles (DL6, DL52,
/// DL53), the name chosen in Add Download (DL60), errors and warnings to ignore (DL54) and where companion files go
/// (DL49).
/// </summary>
public sealed class DownloadParityLogicTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "ParityLogic", Guid.NewGuid().ToString("N"));

    public DownloadParityLogicTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
            // Best effort: the temporary folder is removed by the system later
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("137+140")]
    [InlineData("bv*[height<=720]+ba/b")]
    [InlineData("(bv*[vcodec^=avc1]+ba)/b")]
    [InlineData("best[ext=mp4]")]
    public void ValidateFormatString_ShouldAcceptYtDlpFormats(string? format) =>
        ProfileValidator.ValidateFormatString(format).Should().BeNull();

    [Theory]
    [InlineData("137 +140")]
    [InlineData("-f")]
    [InlineData("best\"")]
    [InlineData("best`")]
    [InlineData("a\\b")]
    public void ValidateFormatString_ShouldRefuseSpacesQuotesAndOptions(string format) =>
        ProfileValidator.ValidateFormatString(format).Should().NotBeNull();

    [Theory]
    [InlineData("bv*[height<=720")]
    [InlineData("(bv+ba/b")]
    [InlineData("bv]")]
    [InlineData("(bv[height<=720)]")]
    public void ValidateFormatString_ShouldRefuseBracketsThatAreNotClosed(string format) =>
        ProfileValidator.ValidateFormatString(format).Should().Contain("not closed");

    [Fact]
    public void ValidateFormatString_ShouldRefuseAVeryLongFormat() =>
        ProfileValidator.ValidateFormatString(new string('b', ProfileValidator.MaxFormatStringLength + 1)).Should().NotBeNull();

    [Theory]
    [InlineData("mp4", true)]
    [InlineData("mkv", true)]
    [InlineData("aac>m4a/mov>mp4/mkv", true)]
    [InlineData("exe", false)]
    [InlineData("mp4;rm", false)]
    [InlineData("a>b>mp4", false)]
    [InlineData(">mp4", false)]
    public void ValidateRemuxVideo_ShouldAcceptContainersAndRules(string value, bool valid) =>
        (ProfileValidator.ValidateRemuxVideo(value) == null).Should().Be(valid);

    [Fact]
    public void ValidateRecodeVideo_ShouldRefuseWhatIsNotAFormat()
    {
        ProfileValidator.ValidateRecodeVideo("mp4").Should().BeNull();
        ProfileValidator.ValidateRecodeVideo("mp4 --exec x").Should().NotBeNull();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("jpg", true)]
    [InlineData("PNG", true)]
    [InlineData("webp", true)]
    [InlineData("gif", false)]
    public void ValidateConvertThumbnails_ShouldAcceptJpgPngAndWebp(string? value, bool valid) =>
        (ProfileValidator.ValidateConvertThumbnails(value) == null).Should().Be(valid);

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(16, true)]
    [InlineData(0, false)]
    [InlineData(17, false)]
    public void ValidateConcurrentFragments_ShouldAcceptEmptyOrOneToSixteen(int? value, bool valid) =>
        (ProfileValidator.ValidateConcurrentFragments(value) == null).Should().Be(valid);

    [Fact]
    public void Profile_ToYtDlpOptions_ShouldShowTheFormatStringAndConversions()
    {
        var profile = new DownloadProfile
        {
            Name = "Mine",
            VideoQuality = "720",
            FormatString = " 137+140 ",
            RemuxVideo = "mkv",
            RecodeVideo = "mp4",
            ConvertThumbnails = "png",
            ConcurrentFragments = 4
        };

        var options = profile.ToYtDlpOptions();

        options.Should().Contain("-f 137+140");
        options.Should().Contain("--remux-video mkv");
        options.Should().Contain("--recode-video mp4");
        options.Should().Contain("--convert-thumbnails png");
        options.Should().Contain("-N 4");
        options.Should().NotContain("height<=720");
    }

    [Fact]
    public void Profile_ToYtDlpOptions_AudioOnly_ShouldNotRemuxOrRecode()
    {
        var profile = new DownloadProfile { Name = "Audio", AudioOnly = true, AudioFormat = "mp3", RemuxVideo = "mkv", RecodeVideo = "mp4", ConcurrentFragments = 1 };

        var options = profile.ToYtDlpOptions();

        options.Should().NotContain("--remux-video").And.NotContain("--recode-video").And.NotContain("-N ");
    }

    [Fact]
    public void Profile_Clone_ShouldKeepTheFormatStringAndConversions()
    {
        var profile = new DownloadProfile
        {
            Name = "Mine",
            FormatString = "137+140",
            RemuxVideo = "mkv",
            RecodeVideo = "mp4",
            ConvertThumbnails = "webp",
            ConcurrentFragments = 8
        };

        var copy = profile.Clone("Copy");

        copy.FormatString.Should().Be("137+140");
        copy.RemuxVideo.Should().Be("mkv");
        copy.RecodeVideo.Should().Be("mp4");
        copy.ConvertThumbnails.Should().Be("webp");
        copy.ConcurrentFragments.Should().Be(8);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData(" My talk ", "My talk")]
    [InlineData("My talk.mp4", "My talk")]
    [InlineData("Song.MP3", "Song")]
    [InlineData("Notes.v2", "Notes.v2")]
    [InlineData(".mp4", ".mp4")]
    public void ChosenFileName_Normalize_ShouldTrimAndDropAMediaExtension(string? typed, string? expected) =>
        ChosenFileName.Normalize(typed).Should().Be(expected);

    [Theory]
    [InlineData("a:b")]
    [InlineData("a/b")]
    [InlineData("a..b")]
    public void ChosenFileName_Validate_ShouldRefuseNamesThatCannotNameAFile(string name)
    {
        ChosenFileName.Validate(name).Should().NotBeNull();
        ChosenFileName.Rules(name).Should().BeNull();
    }

    [Fact]
    public void ChosenFileName_Rules_ShouldNameTheFileWithTheExtensionYtDlpChooses()
    {
        ChosenFileName.Validate("My talk").Should().BeNull();
        ChosenFileName.Rules("My talk.mkv")!.Template.Should().Be("My talk.%(ext)s");
        ChosenFileName.Rules(null).Should().BeNull();
    }

    [Fact]
    public void IgnoredMessages_ByDefault_ShouldIgnoreOnlyTheHarmlessWarnings()
    {
        var ignored = IgnoredMessages.From(new DownloadSettings());

        ignored.Matches("WARNING: [youtube] abc: Some formats may be missing").Should().BeTrue();
        ignored.Matches("ERROR: HTTP Error 404: Not Found").Should().BeFalse();
        ignored.Matches("ERROR: Video unavailable. This video contains content from X, who has blocked it on copyright grounds").Should().BeFalse();
    }

    [Fact]
    public void IgnoredMessages_KindsSwitchedOn_ShouldIgnoreTheirErrors()
    {
        var ignored = IgnoredMessages.From(new DownloadSettings
        {
            IgnoredMessages = "",
            IgnoreNotFoundErrors = true,
            IgnoreCopyrightErrors = true,
            IgnoreAgeRestrictedErrors = true
        });

        ignored.Matches("ERROR: unable to download video data: HTTP Error 404: Not Found").Should().BeTrue();
        ignored.Matches("ERROR: [youtube] abc: Video unavailable. blocked it in your country on copyright grounds").Should().BeTrue();
        ignored.Matches("ERROR: Some other failure").Should().BeFalse();
    }

    [Fact]
    public void IgnoredMessages_PlainLines_ShouldMatchAnyCase()
    {
        var ignored = IgnoredMessages.From(new DownloadSettings { IgnoredMessages = "  members only  \n\n" });

        ignored.Match("ERROR: This video is MEMBERS ONLY").Should().Be("members only");
        ignored.Without(["WARNING: members only", "WARNING: kept"]).Should().Equal("WARNING: kept");
    }

    [Fact]
    public void IgnoredMessages_RegularExpressions_ShouldMatchAndABadOneShouldBeShown()
    {
        var settings = new DownloadSettings { IgnoredMessages = "^ERROR: .*private video$\n(", IgnoredMessagesAreRegex = true };

        var ignored = IgnoredMessages.From(settings);

        ignored.Matches("ERROR: [youtube] abc: Private video").Should().BeTrue();
        ignored.Matches("ERROR: (").Should().BeFalse();
        IgnoredMessages.Validate(settings.IgnoredMessages, regex: true).Should().Contain("(");
        IgnoredMessages.Validate(settings.IgnoredMessages, regex: false).Should().BeNull();
    }

    [Fact]
    public void IgnoredMessages_NothingIgnored_ShouldKeepEveryLine()
    {
        var ignored = IgnoredMessages.From(new DownloadSettings { IgnoredMessages = "" });

        ignored.IsEmpty.Should().BeTrue();
        ignored.Without(["a", "b"]).Should().Equal("a", "b");
        IgnoredMessages.From(null).IsEmpty.Should().BeTrue();
    }

    [Theory]
    [InlineData("Talk.info.json", CompanionFilePlacer.Kind.InfoJson)]
    [InlineData("Talk.description", CompanionFilePlacer.Kind.Description)]
    [InlineData("Talk.webp", CompanionFilePlacer.Kind.Thumbnail)]
    [InlineData("Talk.jpg", CompanionFilePlacer.Kind.Thumbnail)]
    [InlineData("Talk.en.vtt", CompanionFilePlacer.Kind.Subtitles)]
    [InlineData("Talk.ar.srt", CompanionFilePlacer.Kind.Subtitles)]
    [InlineData("Talk.mp4", null)]
    [InlineData("Talk.json", null)]
    public void CompanionFilePlacer_KindOf_ShouldKnowCompanionFilesByName(string file, CompanionFilePlacer.Kind? kind) =>
        CompanionFilePlacer.KindOf(file).Should().Be(kind);

    [Fact]
    public void CompanionFilePlacer_SubFolders_ShouldBeTartubesDataAndThumbsAndSubs()
    {
        CompanionFilePlacer.SubFolderFor(CompanionFilePlacer.Kind.InfoJson).Should().Be(".data");
        CompanionFilePlacer.SubFolderFor(CompanionFilePlacer.Kind.Description).Should().Be(".data");
        CompanionFilePlacer.SubFolderFor(CompanionFilePlacer.Kind.Thumbnail).Should().Be(".thumbs");
        CompanionFilePlacer.SubFolderFor(CompanionFilePlacer.Kind.Subtitles).Should().Be(".subs");
        CompanionFilePlacer.IsSubFolderName(".THUMBS").Should().BeTrue();
        CompanionFilePlacer.IsSubFolderName("thumbs").Should().BeFalse();
        CompanionFilePlacer.AllNextToVideo(new DownloadSettings()).Should().BeTrue();
        CompanionFilePlacer.AllNextToVideo(new DownloadSettings { SubtitlePlacement = CompanionPlacement.SubFolder }).Should().BeFalse();
    }

    [Fact]
    public void CompanionFilePlacer_FindInfoJson_ShouldLookNextToTheVideoThenInData()
    {
        var video = Path.Combine(_folder, "Talk.mp4");
        CompanionFilePlacer.FindInfoJson(video).Should().BeNull();

        Directory.CreateDirectory(Path.Combine(_folder, ".data"));
        var inData = Path.Combine(_folder, ".data", "Talk.info.json");
        File.WriteAllText(inData, "{}");
        CompanionFilePlacer.FindInfoJson(video).Should().Be(inData);

        var nextTo = Path.Combine(_folder, "Talk.info.json");
        File.WriteAllText(nextTo, "{}");
        CompanionFilePlacer.FindInfoJson(video).Should().Be(nextTo);
    }

    [Fact]
    public void FileScanner_CompanionStem_ShouldGiveFilesInSubFoldersToTheVideoAbove()
    {
        var stem = Path.Combine(_folder, ".thumbs", "Talk");

        FileScannerService.CompanionStem(stem).Should().Be(Path.Combine(_folder, "Talk"));
        FileScannerService.CompanionStem(Path.Combine(_folder, "Talk")).Should().Be(Path.Combine(_folder, "Talk"));
        FileScannerService.CompanionStem(Path.Combine(_folder, "Other", "Talk")).Should().Be(Path.Combine(_folder, "Other", "Talk"));
    }

    [Fact]
    public void SettingsDefaults_ResetDownloads_ShouldPutTheNewOptionsBack()
    {
        var settings = new AppSettings();
        settings.Download.EmbedThumbnail = true;
        settings.Download.ConcurrentFragments = 8;
        settings.Download.InfoJsonPlacement = CompanionPlacement.DeleteAfterDownload;
        settings.Download.IgnoreNotFoundErrors = true;
        settings.Download.IgnoredMessages = "x";
        settings.Download.IgnoredMessagesAreRegex = true;
        settings.StopPlaylistCheckAfterKnownVideos = true;
        settings.CountFilteredVideosAsKnown = true;
        settings.Download.ArchivePlace = ArchivePlace.BesideVideos;
        settings.Download.ArchiveOutsideLibrary = true;
        settings.Download.Clone().Should().BeEquivalentTo(settings.Download);

        SettingsDefaults.Reset(settings, SettingsSection.Downloads);
        SettingsDefaults.Reset(settings, SettingsSection.Subscriptions);

        settings.Download.EmbedThumbnail.Should().BeFalse();
        settings.Download.ConcurrentFragments.Should().Be(1);
        settings.Download.InfoJsonPlacement.Should().Be(CompanionPlacement.NextToVideo);
        settings.Download.IgnoreNotFoundErrors.Should().BeFalse();
        settings.Download.IgnoredMessages.Should().Be(IgnoredMessages.Defaults);
        settings.Download.IgnoredMessagesAreRegex.Should().BeFalse();
        settings.StopPlaylistCheckAfterKnownVideos.Should().BeFalse();
        settings.CountFilteredVideosAsKnown.Should().BeFalse();
        settings.Download.ArchivePlace.Should().Be(ArchivePlace.OneFile);
        settings.Download.ArchiveOutsideLibrary.Should().BeFalse();
    }
}
