using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Auto-delete once the downloads are done (Tartube's "After every download operation").</summary>
public sealed class AutoDeleteAfterDownloadsTests
{
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly ObservableCollection<DownloadItem> _items = [];
    private readonly AppSettings _settings = new() { AutoDeleteEnabled = true, AutoDeleteAfterDownloads = true };
    private TaskCompletionSource _quiet = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _waits;
    private int _runs;

    public AutoDeleteAfterDownloadsTests() => _queue.SetupGet(q => q.QueueItems).Returns(_items);

    private AutoDeleteAfterDownloads Create() => new(_queue.Object, _settings, () =>
    {
        _runs++;
        return Task.CompletedTask;
    }, _ =>
    {
        _waits++;
        return _quiet.Task;
    });

    private static DownloadItem Item(DownloadStatus status) => new() { Url = $"https://example.com/{Guid.NewGuid()}", Status = status };

    private void End() => _queue.Raise(q => q.DownloadEnded += null, _queue.Object, Item(DownloadStatus.Complete));

    private async Task RunsAsync(int count)
    {
        await MakeItOffline.Tests.Helpers.TestWait.UntilAsync(() => _runs >= count, $"auto-delete runs {count} times");
        _runs.Should().Be(count);
    }

    [Fact]
    public async Task RunsOnceWhenTheLastDownloadEnds_NotForEachVideo()
    {
        using var watcher = Create();
        var last = Item(DownloadStatus.Downloading);
        _items.Add(last);
        End();
        End();
        _waits.Should().Be(0, "a download still runs");

        last.Status = DownloadStatus.Complete;
        End();
        End();
        _runs.Should().Be(0);
        _quiet.SetResult();

        await RunsAsync(1);
        _waits.Should().Be(1);

        // The next downloads end with a run of their own
        await watcher.CheckAsync();
        _runs.Should().Be(2);
    }

    [Fact]
    public async Task ADownloadAddedMeanwhile_PutsItOffUntilThatEnds()
    {
        using var watcher = Create();
        var check = watcher.CheckAsync();
        var added = Item(DownloadStatus.Queued);
        _items.Add(added);
        _quiet.SetResult();
        await check;
        _runs.Should().Be(0);

        added.Status = DownloadStatus.Failed;
        End();
        await RunsAsync(1);
    }

    [Fact]
    public async Task RunsWhenTheLastDownloadWasCancelled()
    {
        using var watcher = Create();
        _quiet.SetResult();

        _queue.Raise(q => q.DownloadCancelled += null, _queue.Object, Item(DownloadStatus.Cancelled));

        await RunsAsync(1);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void WithAutoDeleteOrItsSettingOff_DoesNotRun(bool autoDelete, bool afterDownloads)
    {
        _settings.AutoDeleteEnabled = autoDelete;
        _settings.AutoDeleteAfterDownloads = afterDownloads;
        using var watcher = Create();

        End();

        _waits.Should().Be(0);
    }

    [Fact]
    public void ItIsOffAtFirst_AsInTartube()
    {
        new AppSettings().AutoDeleteAfterDownloads.Should().BeFalse();
    }
}
