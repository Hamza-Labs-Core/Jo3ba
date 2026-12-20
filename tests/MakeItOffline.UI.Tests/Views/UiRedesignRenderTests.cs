using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Automation;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>
/// Headless Avalonia render tests for the redesigned MainWindow chrome and multi-layout LibraryView
/// (Cinema Vault A, Archival Deck B, Three-Pane Studio C).
/// </summary>
public class UiRedesignRenderTests : AvaloniaTestBase, IDisposable
{
    private readonly string _tempDir;
    private readonly IsolatedDbFactory _contextFactory;

    public UiRedesignRenderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineUITests", "Redesign", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _contextFactory = new IsolatedDbFactory(Path.Combine(_tempDir, "ui.db"));
        using var db = _contextFactory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    [AvaloniaFact]
    public void MainWindow_ShouldKeepAppearanceSettingsOutOfTheToolbar()
    {
        var window = RunOnUIThread(() => new MainWindow());

        RunOnUIThread(() => window.FindControl<Button>("ThemeSwitcherButton")).Should().BeNull();
        RunOnUIThread(() => window.FindControl<Button>("LayoutSwitcherButton")).Should().BeNull();
        RunOnUIThread(() => window.FindControl<TextBox>("GlobalSearchBox")).Should().NotBeNull();
        RunOnUIThread(() => window.FindControl<Border>("MainLeftNavRail")).Should().NotBeNull();
        RunOnUIThread(() => window.Icon).Should().NotBeNull();

        using var iconStream = global::Avalonia.Platform.AssetLoader.Open(new Uri("avares://Jo3ba/Assets/Brand/jo3ba.ico"));
        var icon = RunOnUIThread(() => new WindowIcon(iconStream));
        icon.Should().NotBeNull();
    }

    [AvaloniaFact]
    public async Task LibraryMenus_TargetClickedSourceAndOnlyOfferDownloadsForPendingVideos()
    {
        using var db = _contextFactory.CreateDbContext();
        db.AddRange(new Channel { Name = "Channel", Url = "channel", IsSubscribed = true },
            new Playlist { Name = "Playlist", Url = "playlist", IsSubscribed = false },
            new Video { Title = "Pending", Url = "pending" },
            new Video { Title = "Complete", Url = "complete", Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete });
        await db.SaveChangesAsync();
        var vm = new LibraryViewModel(new VideoRepository(_contextFactory), _contextFactory);
        await vm.InitialLoad;
        var service = Substitute.For<ISubscriptionService>();
        var settings = new AppSettings();
        var subscriptions = new SubscriptionsViewModel(service, new BackgroundPollingService(service, settings), settings);
        vm.AttachSubscriptions(subscriptions, () => { });
        var view = new LibraryView { DataContext = vm };
        var window = new Window { Width = 1360, Height = 820, Content = view };
        window.Show();
        try
        {
            WaitForIdle();
            var list = view.FindControl<ListBox>("LibrariesListBox")!;
            var rows = list.GetVisualDescendants().OfType<Grid>()
                .Where(g => g.IsVisible && g.ContextMenu != null && g.DataContext is LibrarySidebarItem).ToList();
            rows.Should().HaveCount(2);
            foreach (var row in rows)
            {
                var menu = row.ContextMenu!;
                var close = ElementActions.OpenMenu(row.FindAncestorOfType<ListBoxItem>()!);
                WaitForIdle();
                menu.IsOpen.Should().BeTrue("the automation must open the menu of the visible row");
                var check = menu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == "Check for new videos");
                check.Command.Should().BeSameAs(vm.SubscriptionActions!.Check);
                check.CommandParameter.Should().BeSameAs(row.DataContext);
                var entry = (LibrarySidebarItem)row.DataContext!;
                var marks = menu.Items.OfType<MakeItOffline.Avalonia.Views.Controls.MarkAllMenuItem>().Single();
                marks.Header.Should().Be("Mark all videos as");
                var choices = marks.Items.OfType<MenuItem>().ToList();
                choices.Should().HaveCount(VideoMarkChoice.All.Count);
                choices.Should().OnlyContain(c => ReferenceEquals(c.Command, vm.MarkAllCommand));
                ((VideoMarkRequest)choices[0].CommandParameter!).Should().Be(new VideoMarkRequest(entry, VideoMarkChoice.All[0]));
                menu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == "Subscribe").IsVisible.Should().Be(!entry.IsSubscribed);
                menu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == "Unsubscribe").IsVisible.Should().Be(entry.IsSubscribed);
                close();
            }

            foreach (var grid in new[] { false, true })
            {
                if (grid)
                    vm.SetGridViewModeCommand.Execute(null);
                else
                    vm.SetListViewModeCommand.Execute(null);
                WaitForIdle();
                var buttons = view.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Command == vm.AddToQueueCommand && b.DataContext is Video).ToList();
                buttons.Should().Contain(b => ((Video)b.DataContext!).Url == "pending" && b.IsVisible);
                buttons.Should().Contain(b => ((Video)b.DataContext!).Url == "complete" && !b.IsVisible);
                buttons.Should().NotContain(b => ((Video)b.DataContext!).Url == "complete" && b.IsVisible);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async System.Threading.Tasks.Task LibraryView_ShouldRenderAllThreeLayoutsAndInspectorCleanly()
    {
        var repo = new VideoRepository(_contextFactory);
        await repo.AddAsync(new Video
        {
            Title = "Building Local-First Desktop Apps with Avalonia",
            Url = "https://example.com/v1",
            Uploader = "Kernel Atelier",
            Duration = TimeSpan.FromMinutes(24),
            FileSizeBytes = 640_000_000,
            Quality = "4K",
            Format = "MKV",
            IsNew = true,
            WatchPercent = 40,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        });

        var vm = new LibraryViewModel(repo, _contextFactory);
        await vm.RefreshCurrentPageAsync();

        var view = RunOnUIThread(() => new LibraryView { DataContext = vm });
        var window = RunOnUIThread(() =>
        {
            var w = new Window { Width = 1360, Height = 820, Content = view };
            w.Show();
            return w;
        });
        WaitForIdle();

        var featuredBanner = RunOnUIThread(() => view.FindControl<Border>("FeaturedCinemaBanner"));
        var inspectorPanel = RunOnUIThread(() => view.FindControl<Border>("VideoInspectorPanel"));
        var inspectorEmpty = RunOnUIThread(() => view.FindControl<StackPanel>("InspectorEmptyState"));
        var inspectorDetails = RunOnUIThread(() => view.FindControl<ScrollViewer>("InspectorDetailsScroll"));
        var quickBar = RunOnUIThread(() => view.FindControl<StackPanel>("ArchivalDeckQuickBar"));

        featuredBanner.Should().NotBeNull();
        inspectorPanel.Should().NotBeNull();
        inspectorEmpty.Should().NotBeNull();
        inspectorDetails.Should().NotBeNull();
        quickBar.Should().NotBeNull();

        // Direction A: Cinema Vault — Banner visible, Inspector visible (empty state before selection), QuickBar hidden
        RunOnUIThread(() => vm.SetUiLayout(UiLayoutMode.CinemaVault));
        WaitForIdle();
        RunOnUIThread(() => featuredBanner!.IsEffectivelyVisible).Should().BeTrue();
        RunOnUIThread(() => inspectorPanel!.IsEffectivelyVisible).Should().BeTrue();
        RunOnUIThread(() => inspectorEmpty!.IsEffectivelyVisible).Should().BeTrue();
        RunOnUIThread(() => inspectorDetails!.IsEffectivelyVisible).Should().BeFalse();
        RunOnUIThread(() => quickBar!.IsEffectivelyVisible).Should().BeFalse();

        // Selecting a video switches Inspector from empty state to details
        RunOnUIThread(() => vm.SelectVideoForInspectorCommand.Execute(vm.Videos[0]));
        WaitForIdle();
        RunOnUIThread(() => inspectorEmpty!.IsEffectivelyVisible).Should().BeFalse();
        RunOnUIThread(() => inspectorDetails!.IsEffectivelyVisible).Should().BeTrue();

        // Direction B: Archival Deck — Banner hidden, Inspector collapsed by default, QuickBar visible
        RunOnUIThread(() => vm.SetUiLayout(UiLayoutMode.ArchivalDeck));
        WaitForIdle();
        RunOnUIThread(() => featuredBanner!.IsEffectivelyVisible).Should().BeFalse();
        RunOnUIThread(() => inspectorPanel!.IsEffectivelyVisible).Should().BeFalse();
        RunOnUIThread(() => quickBar!.IsEffectivelyVisible).Should().BeTrue();

        // Direction C: Studio — Banner hidden, Inspector visible, QuickBar hidden
        RunOnUIThread(() => vm.SetUiLayout(UiLayoutMode.Studio));
        WaitForIdle();
        RunOnUIThread(() => featuredBanner!.IsEffectivelyVisible).Should().BeFalse();
        RunOnUIThread(() => inspectorPanel!.IsEffectivelyVisible).Should().BeTrue();
        RunOnUIThread(() => quickBar!.IsEffectivelyVisible).Should().BeFalse();

        RunOnUIThread(() => vm.SetGridViewModeCommand.Execute(null));
        WaitForIdle();
        vm.IsGridViewMode.Should().BeTrue();

        RunOnUIThread(() => vm.SetListViewModeCommand.Execute(null));
        WaitForIdle();
        vm.IsListViewMode.Should().BeTrue();

        RunOnUIThread(() => window.Close());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }
    }

    private sealed class IsolatedDbFactory(string dbPath) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
            return new MakeItOfflineDbContext(options);
        }
    }
}
