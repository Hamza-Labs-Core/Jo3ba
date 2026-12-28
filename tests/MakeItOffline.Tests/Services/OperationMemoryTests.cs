using System;
using System.Collections.ObjectModel;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>Operations stay in the list until the app closes, so each keeps only what is shown or used of it.</summary>
public sealed class OperationMemoryTests
{
    private static Video Found(int i, Action<Video>? change = null)
    {
        var video = new Video
        {
            Id = i + 1,
            Url = $"https://www.youtube.com/watch?v=v{i:0000000000}",
            Title = $"Video {i}",
            Description = new string('x', 2000),
            Uploader = "Someone",
            Status = DownloadStatus.Queued
        };
        change?.Invoke(video);
        return video;
    }

    [Fact]
    public void FoundVideos_ShouldKeepWhatQueuingThemNeeds_AndNotTheirDescriptions()
    {
        var unlisted = new UnlistedSource(3, null);
        var starts = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Video[] found =
        [
            Found(0),
            Found(1, v => v.DontDownload = true),
            Found(2, v => v.FolderBlocksDownload = true),
            Found(3, v => v.IsHeldOlderVideo = true),
            Found(4, v => { v.LiveStatus = VideoLiveStatus.Upcoming; v.LiveStartsAt = starts; }),
            Found(5, v => v.Unlisted = unlisted)
        ];
        var operation = new OperationHistoryEntry();

        operation.AddFoundVideos(found);

        operation.FoundVideos.Should().OnlyContain(v => v.Description == null);
        operation.FoundVideos.Select(v => (v.Id, v.Url, v.Title, v.Status, v.SkipAutomaticDownload, v.IsWaitingLivestream, v.LiveStartsAt))
            .Should().Equal(found.Select(v => (v.Id, v.Url, v.Title, v.Status, v.SkipAutomaticDownload, v.IsWaitingLivestream, v.LiveStartsAt)));
        UnlistedDownloads.Pending(operation.FoundVideos, "vpn").Should().BeEquivalentTo(UnlistedDownloads.Pending(found, "vpn"));
        operation.FoundVideos[5].Unlisted.Should().BeSameAs(unlisted);
        found[0].Description.Should().NotBeNull("the check itself goes on with the video");
    }

    [Fact]
    public void ManyOperations_ShouldLetTheOldestEndedOnesGo()
    {
        var operations = new ObservableCollection<OperationHistoryEntry>();
        var running = new OperationHistoryEntry { Title = "Running" };
        var toDownload = new OperationHistoryEntry { Title = "Found some", Status = OperationStatus.Completed };
        toDownload.AddFoundVideos([Found(0)]);
        OperationsHistoryService.Insert(operations, running);
        OperationsHistoryService.Insert(operations, toDownload);
        for (var i = 0; i < OperationsHistoryService.MaxOperations + 20; i++)
            OperationsHistoryService.Insert(operations, new OperationHistoryEntry { Title = $"{i}", Status = OperationStatus.Completed });

        operations.Should().HaveCount(OperationsHistoryService.MaxOperations);
        operations.Should().Contain(running).And.Contain(toDownload);
        operations[0].Title.Should().Be($"{OperationsHistoryService.MaxOperations + 19}");
        operations[^3].Title.Should().Be("22", "the oldest went first");
    }
}
