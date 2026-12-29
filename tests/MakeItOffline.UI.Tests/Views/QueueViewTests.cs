using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;
using NSubstitute;
using System.Collections.ObjectModel;

namespace MakeItOffline.UI.Tests.Views;

public class QueueViewTests : AvaloniaTestBase
{
    [AvaloniaFact]
    public void QueueView_ShouldInitializeSuccessfully()
    {
        var view = RunOnUIThread(() => new QueueView());
        view.Should().NotBeNull();
    }

    [AvaloniaFact]
    public void DownloadsWaitForStart_ShouldBeOnOnlyWhileTheQueueIsHeldAndSomethingWaits()
    {
        var queueManager = Substitute.For<IDownloadQueueManager>();
        queueManager.QueueItems.Returns(new ObservableCollection<DownloadItem>());
        queueManager.GetStatisticsAsync().Returns(new DownloadQueueStatistics());
        var viewModel = new QueueViewModel(queueManager, Substitute.For<ILoggerService>(), Substitute.For<IBatchImportService>());
        var shown = false;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QueueViewModel.DownloadsWaitForStart))
                shown = viewModel.DownloadsWaitForStart;
        };

        queueManager.IsPausedByUser.Returns(true);
        queueManager.PausedByUserChanged += Raise.Event<EventHandler>(queueManager, EventArgs.Empty);
        WaitForIdle();
        shown.Should().BeFalse("nothing waits");

        var item = new DownloadItem { Url = "https://example.com/held", Status = DownloadStatus.Queued };
        queueManager.QueueItems.Add(item);
        WaitForIdle();
        shown.Should().BeTrue();
        viewModel.HasPausedDownloads.Should().BeTrue("Resume all starts the queue too");

        queueManager.IsPausedByUser.Returns(false);
        queueManager.PausedByUserChanged += Raise.Event<EventHandler>(queueManager, EventArgs.Empty);
        WaitForIdle();
        shown.Should().BeFalse();
    }

    [AvaloniaFact]
    public void QueueView_ShouldContainKeyControls()
    {
        // Arrange
        var queueManager = Substitute.For<IDownloadQueueManager>();
        queueManager.QueueItems.Returns(new ObservableCollection<DownloadItem>());
        var logger = Substitute.For<ILoggerService>();
        var batchImportService = Substitute.For<IBatchImportService>();

        var viewModel = new QueueViewModel(queueManager, logger, batchImportService);

        // Act
        var view = RunOnUIThread(() => new QueueView { DataContext = viewModel });

        WaitForIdle();

        // Assert
        view.FindControl<Button>("AddUrlButton").Should().NotBeNull();
        view.FindControl<Button>("StartQueueButton").Should().NotBeNull();
        view.FindControl<ItemsControl>("QueueItemsControl").Should().NotBeNull();
    }

    [AvaloniaFact]
    public void SelectionBar_ShouldShowWhileADownloadIsTicked()
    {
        var queueManager = Substitute.For<IDownloadQueueManager>();
        var item = new DownloadItem { Url = "https://example.com/one", Title = "One", Status = DownloadStatus.Queued };
        queueManager.QueueItems.Returns(new ObservableCollection<DownloadItem> { item });
        queueManager.GetStatisticsAsync().Returns(new DownloadQueueStatistics());
        var view = new QueueView { DataContext = new QueueViewModel(queueManager, Substitute.For<ILoggerService>(), Substitute.For<IBatchImportService>()) };
        var window = new Window { Content = view, Width = 900, Height = 600 };
        window.Show();
        WaitForIdle();
        var bar = view.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == "SelectionBar");
        bar.IsVisible.Should().BeFalse();

        var tick = view.GetVisualDescendants().OfType<CheckBox>().Single(c => c.DataContext == item);
        tick.IsChecked = true;
        WaitForIdle();

        item.IsSelected.Should().BeTrue();
        bar.IsVisible.Should().BeTrue();
        bar.Children.OfType<Button>().Should().HaveCount(7).And.OnlyContain(b => b.Command != null && b.Content != null);
        window.Close();
    }

    [AvaloniaFact]
    public void QueueView_AddUrlDialog_ShouldBeHiddenByDefault()
    {
        // Arrange
        var queueManager = Substitute.For<IDownloadQueueManager>();
        queueManager.QueueItems.Returns(new ObservableCollection<DownloadItem>());
        var logger = Substitute.For<ILoggerService>();
        var batchImportService = Substitute.For<IBatchImportService>();

        var viewModel = new QueueViewModel(queueManager, logger, batchImportService);

        // Act
        var view = RunOnUIThread(() => new QueueView { DataContext = viewModel });

        WaitForIdle();

        // Assert
        var dialog = view.FindControl<Border>("AddUrlDialog");
        dialog.Should().NotBeNull();
        dialog!.IsVisible.Should().BeFalse();
    }

    [AvaloniaFact]
    public void QueueView_ShowAddUrlDialogCommand_ShouldShowDialog()
    {
        // Arrange
        var queueManager = Substitute.For<IDownloadQueueManager>();
        queueManager.QueueItems.Returns(new ObservableCollection<DownloadItem>());
        var logger = Substitute.For<ILoggerService>();
        var batchImportService = Substitute.For<IBatchImportService>();

        var viewModel = new QueueViewModel(queueManager, logger, batchImportService);

        // Act
        var view = RunOnUIThread(() => new QueueView { DataContext = viewModel });

        WaitForIdle();

        RunOnUIThread(() => viewModel.ShowAddUrlDialogCommand.Execute(null));
        WaitForIdle();

        // Assert
        var dialog = view.FindControl<Border>("AddUrlDialog");
        dialog.Should().NotBeNull();
        dialog!.IsVisible.Should().BeTrue();
    }
}
