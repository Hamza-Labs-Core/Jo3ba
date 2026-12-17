using System;
using Xunit;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Tests.Models;

/// <summary>
/// Unit tests for DownloadProfile model
/// </summary>
public class DownloadProfileTests
{
    [Fact]
    public void DownloadProfile_Should_HaveRequiredProperties()
    {
        // Arrange & Act
        var profile = new DownloadProfile
        {
            Name = "Test Profile",
            VideoQuality = "1080",
            Format = "mp4"
        };

        // Assert
        Assert.NotNull(profile);
        Assert.Equal("Test Profile", profile.Name);
        Assert.Equal("1080", profile.VideoQuality);
        Assert.Equal("mp4", profile.Format);
    }

    [Fact]
    public void DownloadProfile_Should_HaveDefaultValues()
    {
        // Arrange & Act
        var profile = new DownloadProfile
        {
            Name = "Default Test"
        };

        // Assert
        Assert.Equal("Default Test", profile.Name);
        Assert.Null(profile.VideoQuality);
        Assert.Null(profile.Format);
        Assert.Null(profile.AudioQuality);
        Assert.False(profile.AudioOnly);
        Assert.False(profile.IsDefault);
        Assert.False(profile.IsBuiltIn);
        Assert.Null(profile.OutputTemplate);
        Assert.False(profile.EmbedSubtitles);
        Assert.False(profile.EmbedThumbnail);
        Assert.False(profile.EmbedMetadata);
        Assert.Null(profile.CustomArguments);
    }

    [Fact]
    public void DownloadProfile_Should_SupportAudioOnlyMode()
    {
        // Arrange & Act
        var profile = new DownloadProfile
        {
            Name = "Audio Only",
            AudioOnly = true,
            AudioFormat = "mp3",
            AudioQuality = "192"
        };

        // Assert
        Assert.True(profile.AudioOnly);
        Assert.Equal("mp3", profile.AudioFormat);
        Assert.Equal("192", profile.AudioQuality);
    }

    [Fact]
    public void DownloadProfile_Should_SupportCustomOutputTemplate()
    {
        // Arrange
        var customTemplate = "%(title)s - %(uploader)s.%(ext)s";

        // Act
        var profile = new DownloadProfile
        {
            Name = "Custom Template Profile",
            OutputTemplate = customTemplate
        };

        // Assert
        Assert.Equal(customTemplate, profile.OutputTemplate);
    }

    [Fact]
    public void DownloadProfile_Should_SupportEmbeddingOptions()
    {
        // Arrange & Act
        var profile = new DownloadProfile
        {
            Name = "Embed Profile",
            EmbedSubtitles = true,
            EmbedThumbnail = true,
            EmbedMetadata = true
        };

        // Assert
        Assert.True(profile.EmbedSubtitles);
        Assert.True(profile.EmbedThumbnail);
        Assert.True(profile.EmbedMetadata);
    }

    [Fact]
    public void DownloadProfile_Should_HaveTimestamps()
    {
        // Arrange
        var beforeCreation = DateTime.UtcNow;

        // Act
        var profile = new DownloadProfile
        {
            Name = "Timestamp Test"
        };
        var afterCreation = DateTime.UtcNow;

        // Assert
        Assert.InRange(profile.CreatedAt, beforeCreation.AddSeconds(-1), afterCreation.AddSeconds(1));
        Assert.Null(profile.UpdatedAt);
    }

    [Fact]
    public void DownloadProfile_Should_AllowSettingUpdateTimestamp()
    {
        // Arrange
        var profile = new DownloadProfile
        {
            Name = "Update Test"
        };
        var updateTime = DateTime.UtcNow;

        // Act
        profile.UpdatedAt = updateTime;

        // Assert
        Assert.Equal(updateTime, profile.UpdatedAt);
    }

    [Fact]
    public void DownloadProfile_Should_SupportVideoQuality()
    {
        // Arrange & Act
        var profile = new DownloadProfile
        {
            Name = "Quality Test",
            VideoQuality = "720"
        };

        // Assert
        Assert.Equal("720", profile.VideoQuality);
    }

    [Fact]
    public void DownloadProfile_Should_SupportCustomArguments()
    {
        // Arrange
        var args = "--no-playlist --age-limit 18";

        // Act
        var profile = new DownloadProfile
        {
            Name = "Custom Args",
            CustomArguments = args
        };

        // Assert
        Assert.Equal(args, profile.CustomArguments);
    }

    [Fact]
    public void DownloadProfile_Should_BeMarkableAsDefault()
    {
        // Arrange & Act
        var profile = new DownloadProfile
        {
            Name = "Default Profile",
            IsDefault = true
        };

        // Assert
        Assert.True(profile.IsDefault);
    }

    [Fact]
    public void DownloadProfile_Should_BeMarkableAsBuiltIn()
    {
        // Arrange & Act
        var profile = new DownloadProfile
        {
            Name = "Built-in Profile",
            IsBuiltIn = true
        };

        // Assert
        Assert.True(profile.IsBuiltIn);
    }

    [Fact]
    public void DownloadProfile_Should_GenerateYtDlpOptions()
    {
        // Arrange
        var profile = new DownloadProfile
        {
            Name = "Options Test",
            VideoQuality = "1080",
            Format = "mp4",
            SubtitleMode = ProfileSubtitleMode.Custom,
            EmbedSubtitles = true,
            CustomArguments = "--no-playlist"
        };

        // Act
        var options = profile.ToYtDlpOptions();

        // Assert
        Assert.NotNull(options);
        Assert.Contains("-f", options);
        Assert.Contains("bestvideo[height<=1080]+bestaudio/best[height<=1080]", options);
        Assert.Contains("--merge-output-format", options);
        Assert.Contains("mp4", options);
        Assert.Contains("--embed-subs", options);
        Assert.Contains("--no-playlist", options);
    }

    [Fact]
    public void DownloadProfile_AudioOnly_Should_GenerateCorrectOptions()
    {
        // Arrange
        var profile = new DownloadProfile
        {
            Name = "Audio Profile",
            AudioOnly = true,
            AudioFormat = "mp3",
            AudioQuality = "192"
        };

        // Act
        var options = profile.ToYtDlpOptions();

        // Assert
        Assert.NotNull(options);
        Assert.Contains("-x", options); // Extract audio
        Assert.Contains("--audio-format", options);
        Assert.Contains("mp3", options);
        Assert.Contains("--audio-quality", options);
        Assert.Contains("192K", options);
    }

    [Fact]
    public void DownloadProfile_Clone_Should_CreateNewProfile()
    {
        // Arrange
        var original = new DownloadProfile
        {
            Name = "Original",
            VideoQuality = "1080",
            Format = "mp4",
            EmbedSubtitles = true,
            IsDefault = true,
            IsBuiltIn = true
        };

        // Act
        var cloned = original.Clone("Cloned Profile");

        // Assert
        Assert.Equal("Cloned Profile", cloned.Name);
        Assert.Equal(original.VideoQuality, cloned.VideoQuality);
        Assert.Equal(original.Format, cloned.Format);
        Assert.Equal(original.EmbedSubtitles, cloned.EmbedSubtitles);
        Assert.False(cloned.IsDefault); // Should not copy these flags
        Assert.False(cloned.IsBuiltIn);
    }

    [Fact]
    public void DownloadProfile_GetDescription_Should_ReturnCorrectString()
    {
        // Arrange
        var videoProfile = new DownloadProfile
        {
            Name = "Video Profile",
            VideoQuality = "1080",
            Format = "mp4",
            EmbedSubtitles = true
        };

        var audioProfile = new DownloadProfile
        {
            Name = "Audio Profile",
            AudioOnly = true,
            AudioFormat = "mp3",
            AudioQuality = "192"
        };

        // Act
        var videoDescription = videoProfile.GetDescription();
        var audioDescription = audioProfile.GetDescription();

        // Assert
        Assert.Contains("1080p", videoDescription);
        Assert.Contains("MP4", videoDescription);
        Assert.Equal("Audio only (mp3 @ 192 kbps)", audioDescription);
    }

    [Fact]
    public void Clone_ShouldCopyTheSubtitleAndSponsorBlockChoices()
    {
        var profile = new DownloadProfile
        {
            Name = "Spanish",
            SubtitleMode = ProfileSubtitleMode.Custom,
            SubtitleLanguages = "es,en",
            SubtitleFormat = SubtitleFormat.VTT,
            IncludeAutoGeneratedSubtitles = false,
            DownloadAllSubtitles = false,
            EmbedSubtitles = true,
            SponsorBlockMode = SponsorBlockMode.Remove
        };

        var clone = profile.Clone("Spanish copy");

        Assert.Equal(ProfileSubtitleMode.Custom, clone.SubtitleMode);
        Assert.Equal("es,en", clone.SubtitleLanguages);
        Assert.Equal(SubtitleFormat.VTT, clone.SubtitleFormat);
        Assert.False(clone.IncludeAutoGeneratedSubtitles);
        Assert.False(clone.DownloadAllSubtitles);
        Assert.True(clone.EmbedSubtitles);
        Assert.Equal(SponsorBlockMode.Remove, clone.SponsorBlockMode);
    }

    [Fact]
    public void NewProfile_ShouldFollowSettingsForSubtitlesAndSponsorBlock()
    {
        var profile = new DownloadProfile { Name = "Plain" };

        Assert.Equal(ProfileSubtitleMode.Settings, profile.SubtitleMode);
        Assert.Null(profile.BuildSubtitleOptions());
        Assert.Null(profile.SponsorBlockMode);
    }

    [Fact]
    public void GetDescription_ShouldNameTheSubtitleAndSponsorBlockChoices()
    {
        var custom = new DownloadProfile
        {
            Name = "Spanish",
            SubtitleMode = ProfileSubtitleMode.Custom,
            SubtitleLanguages = "es",
            SubtitleFormat = SubtitleFormat.VTT,
            SponsorBlockMode = SponsorBlockMode.Remove
        };
        var none = new DownloadProfile { Name = "Quiet", AudioOnly = true, AudioFormat = "mp3", AudioQuality = "192", SubtitleMode = ProfileSubtitleMode.None };

        Assert.Contains("subtitles: es as VTT", custom.GetDescription());
        Assert.Contains("SponsorBlock: remove", custom.GetDescription());
        Assert.Equal("Audio only (mp3 @ 192 kbps), no subtitles", none.GetDescription());
    }

    [Fact]
    public void Chapters_ShouldBeOffForANewProfile()
    {
        var profile = new DownloadProfile { Name = "Plain" };

        Assert.False(profile.SplitChapters);
        Assert.Null(profile.RemoveChapters);
        Assert.DoesNotContain("chapters", profile.ToYtDlpOptions());
    }

    [Fact]
    public void ToYtDlpOptions_ShouldSplitAndRemoveChapters()
    {
        var profile = new DownloadProfile { Name = "Lectures", SplitChapters = true, RemoveChapters = " (?i)intro " };

        var options = profile.ToYtDlpOptions();

        Assert.Contains("--split-chapters", options);
        Assert.Contains("--remove-chapters (?i)intro", options);
    }

    [Fact]
    public void Clone_ShouldCopyTheChapterChoices()
    {
        var profile = new DownloadProfile { Name = "Lectures", SplitChapters = true, RemoveChapters = "outro" };

        var clone = profile.Clone("Lectures copy");

        Assert.True(clone.SplitChapters);
        Assert.Equal("outro", clone.RemoveChapters);
    }

    [Fact]
    public void GetDescription_ShouldNameTheChapterChoices()
    {
        var profile = new DownloadProfile { Name = "Lectures", SplitChapters = true, RemoveChapters = "outro" };

        Assert.Contains("split into chapters", profile.GetDescription());
        Assert.Contains("removes chapters", profile.GetDescription());
    }
}
