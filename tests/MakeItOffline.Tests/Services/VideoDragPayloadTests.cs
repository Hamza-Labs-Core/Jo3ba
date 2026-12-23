using System;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>What a video dragged out of the library gives the other app (LI33, Tartube's Drag tab).</summary>
public sealed class VideoDragPayloadTests
{
    private static Video Make(int i, string? file = null) => new()
    {
        Id = i,
        Url = $"https://www.youtube.com/watch?v=drag{i:D7}",
        Title = $"Talk {i}",
        FilePath = file,
        ThumbnailFilePath = file == null ? null : file + ".jpg"
    };

    [Fact]
    public void Default_ShouldGiveTheFile_AndItsPath()
    {
        var payload = VideoDragPayload.Build([Make(1, @"C:\Videos\Talk 1.mp4")], VideoDragOptions.Default, _ => true);

        payload.Files.Should().Equal(@"C:\Videos\Talk 1.mp4");
        payload.Text.Should().Be(@"C:\Videos\Talk 1.mp4");
    }

    [Fact]
    public void EveryDetail_ShouldBeOneLine_InTartubesOrder_WithASeparatorBeforeEachVideo()
    {
        var options = new VideoDragOptions(FilePath: true, Url: true, Name: true, ThumbnailPath: true, Separator: true);

        var payload = VideoDragPayload.Build([Make(1, "/v/a.mp4"), Make(2, "/v/b.mp4")], options, _ => true);

        payload.Text.Split(Environment.NewLine).Should().Equal(
            VideoDragPayload.SeparatorLine, "/v/a.mp4", "https://www.youtube.com/watch?v=drag0000001", "Talk 1", "/v/a.mp4.jpg",
            VideoDragPayload.SeparatorLine, "/v/b.mp4", "https://www.youtube.com/watch?v=drag0000002", "Talk 2", "/v/b.mp4.jpg");
        payload.Files.Should().Equal("/v/a.mp4", "/v/b.mp4");
    }

    [Fact]
    public void AFileNotOnDisk_ShouldBeNamed_ButNotGiven()
    {
        var payload = VideoDragPayload.Build([Make(1, "/v/gone.mp4")], VideoDragOptions.Default, _ => false);

        payload.Files.Should().BeEmpty();
        payload.Text.Should().Be("/v/gone.mp4");
    }

    [Fact]
    public void AVideoNotDownloaded_ShouldGiveItsAddressWhenChosen_AndNothingOtherwise()
    {
        VideoDragPayload.Build([Make(1)], VideoDragOptions.Default, _ => true).IsEmpty.Should().BeTrue();

        var payload = VideoDragPayload.Build([Make(1)], VideoDragOptions.Default with { Url = true }, _ => true);
        payload.Text.Should().Be("https://www.youtube.com/watch?v=drag0000001");
    }

    [Fact]
    public void TheSameFileTwice_ShouldBeGivenOnce()
    {
        var payload = VideoDragPayload.Build([Make(1, "/v/a.mp4"), Make(2, "/v/a.mp4")], VideoDragOptions.Default, _ => true);

        payload.Files.Should().ContainSingle();
    }

    [Fact]
    public void Messages_ShouldGiveTheVideosErrorsAndWarnings_WhenChosen()
    {
        var video = Make(1, "/v/a.mp4");
        video.ErrorMessage = "HTTP Error 403";
        var options = VideoDragOptions.From(new AppSettings { DragVideoMessages = true });

        VideoDragPayload.Build([video], options, _ => true).Text.Should().StartWith("/v/a.mp4").And.Contain("HTTP Error 403");
        VideoDragPayload.Build([video], VideoDragOptions.Default, _ => true).Text.Should().Be("/v/a.mp4");
    }

    [Fact]
    public void AnError_ShouldGiveItsNameAddressAndMessage()
    {
        var text = MakeItOffline.Avalonia.ViewModels.QueueViewModel.TextOf(new QueueErrorEntry(
            Source: "Queue", Title: "Talk", Message: "HTTP Error 403", Url: "https://example.com/v", Timestamp: DateTime.UtcNow, DownloadQueueId: null));

        text.Should().Contain("Talk").And.Contain("https://example.com/v").And.Contain("HTTP Error 403");
    }

    [Fact]
    public void Options_ShouldComeFromTheSettings()
    {
        var settings = new AppSettings { DragVideoFilePath = false, DragVideoUrl = true, DragVideoName = true, DragSeparator = true };

        VideoDragOptions.From(settings).Should().Be(new VideoDragOptions(false, true, true, false, true));
        VideoDragOptions.From(null).Should().Be(VideoDragOptions.Default);
    }
}
