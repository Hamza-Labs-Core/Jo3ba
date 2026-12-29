using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// A channel, a playlist and a video have the same actions wherever the app shows them (the Library, Subscriptions and
/// library folders), as in Tartube; and the actions that were missing from one of them work there.
/// </summary>
public sealed class SameActionsEverywhereTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly Mock<ISubscriptionService> _service = new();

    public SameActionsEverywhereTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(Array.Empty<Channel>());
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(Array.Empty<Playlist>());
        _service.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        _service.Setup(s => s.GetPendingDownloadsAsync(It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync([]);
    }

    public void Dispose() => _connection.Dispose();

    // ===== The menus =====

    /// <summary>In Subscriptions a ticked row or a button does it, or it names the place the person is already in.</summary>
    private static readonly string[] OnlyInLibrary = ["Common.Subscribe", "Library.AddChannelToLibraryFolder", "Library.RemoveChannelFromLibraryFolder"];

    /// <summary>The Library shows the videos when the row is clicked, and has its own entry for the library folder of a channel.</summary>
    private static readonly string[] OnlyInSubscriptions = ["Subscriptions.ViewVideos", "Subscriptions.LibraryFolder"];

    [Theory]
    [InlineData("LibrarySidebarItem:Channel", "ChannelsListControl")]
    [InlineData("LibrarySidebarItem:Channel", "ChannelsGridControl")]
    [InlineData("LibrarySidebarItem:Playlist", "PlaylistsListControl")]
    [InlineData("LibrarySidebarItem:Playlist", "PlaylistsGridControl")]
    public void TheRightClickMenus_OfTheLibraryAndSubscriptions_ShouldHaveTheSameActions(string libraryRow, string subscriptionsList)
    {
        var kind = libraryRow.Split(':')[1];
        var library = Menus("LibraryView.axaml").Single(m => m.Contains($"{kind}.FavoriteMenuHeader") && m.Contains("Common.Unsubscribe"));
        var subscriptions = Menus("SubscriptionsView.axaml").Single(m => m.Any(e => e == "#" + subscriptionsList));

        var inLibrary = library.Select(e => e.Replace(kind + ".", "")).Where(e => !e.StartsWith('#')).ToHashSet();
        var inSubscriptions = subscriptions.Where(e => !e.StartsWith('#')).ToHashSet();

        inLibrary.Except(inSubscriptions).Except(OnlyInLibrary).Should().BeEmpty("Subscriptions must offer what the Library does");
        inSubscriptions.Except(inLibrary).Except(OnlyInSubscriptions).Should().BeEmpty("the Library must offer what Subscriptions does");
    }

    [Fact]
    public void TheVideoMenus_OfTheListAndTheGallery_ShouldHaveTheSameActions()
    {
        var menus = Menus("LibraryView.axaml").Where(m => m.Contains("Library.RemoveFromLibraryMenu")).ToList();

        menus.Should().HaveCount(2);
        menus[0].Should().Equal(menus[1]);
        menus[0].Should().Contain(["DescriptionsMenuItem", "Library.DownloadVideo", "CustomDownloads.MenuItem", "Common.OpenFolder2", "Common.CopyURL", "Common.Details", "FavoriteMenuHeader"]);
    }

    [Fact]
    public void ChannelsPlaylistsFoldersAndSystemViews_ShouldHaveTheActionsForAllTheirVideos()
    {
        var sources = Menus("LibraryView.axaml").Concat(Menus("SubscriptionsView.axaml")).Where(m => m.Contains("Common.Unsubscribe")).ToList();
        sources.Should().HaveCountGreaterThan(5).And.OnlyContain(m => m.Contains("MarkAllMenuItem") && m.Contains("DescriptionsMenuItem") && m.Contains("VideoCommand.MenuItem"));
        Menus("LibraryView.axaml").Should().ContainSingle(m => m.Contains("#SystemViewsList"))
            .Which.Should().Contain(["MarkAllMenuItem", "DescriptionsMenuItem", "SourceExport.Export", "Common.Details"]);
        var folder = Menus(Path.Combine("Controls", "FolderTreeControl.axaml")).Single(m => m.Contains("FolderTree.EmptyFolder"));
        folder.Should().Contain(["DescriptionsMenuItem", "FolderTree.RemoveVideos"]);
        folder.Count(e => e == "MarkAllMenuItem").Should().Be(2, "all of its videos, or only its own");
    }

    /// <summary>The entries of every right-click menu of a view: their text keys or bound headers, and "#Name" for the list they are in.</summary>
    private static List<List<string>> Menus(string view)
    {
        var file = Path.Combine(Root(), "src", "MakeItOffline", "Views", view);
        return XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "ContextMenu").Select(menu =>
        {
            var entries = menu.Descendants().Where(e => e.Name.LocalName is "MenuItem" or "MarkAllMenuItem" or "DescriptionsMenuItem").ToList();
            var names = entries.Select(e => e.Name.LocalName != "MenuItem" ? e.Name.LocalName : Header((string?)e.Attribute("Header") ?? "")).ToList();
            names.AddRange(entries.Select(e => Regex.Match((string?)e.Attribute("Command") ?? "", @"#\w+").Value).Where(n => n.Length > 0).Distinct());
            return names;
        }).ToList();

        static string Header(string text) => Regex.Match(text, @"Loc\.([\w.]+)\}|Binding ([\w.]+)") is { Success: true } m
            ? m.Groups[1].Value + m.Groups[2].Value
            : text;
    }

    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "MakeItOffline.sln")))
                return folder.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }

    // ===== Mark all videos as =====

    public static TheoryData<VideoMark> Marks => new(Enum.GetValues<VideoMark>());

    [Theory]
    [MemberData(nameof(Marks))]
    public async Task MarkAll_ShouldSetAndClearEachMark_OnlyOnTheChannelsVideos(VideoMark mark)
    {
        var (channelId, _, _) = await SeedAsync();
        var service = new VideoStateService(_factory);
        var scope = new LibraryFilter { ChannelId = channelId };
        // Start from cleared, so what the seed has does not matter
        await service.MarkAllAsync(scope, mark, false);

        // Only a download is new or archived
        string[] marked = mark is VideoMark.New or VideoMark.Archived ? ["In channel 1"] : ["In channel 1", "In channel 2"];
        (await service.MarkAllAsync(scope, mark, true)).Should().Be(marked.Length);
        (await MarkedAsync(mark)).Should().BeEquivalentTo(marked);
        (await service.MarkAllAsync(scope, mark, true)).Should().Be(0, "nothing is left to change");
        (await service.MarkAllAsync(scope, mark, false)).Should().Be(marked.Length);
        (await MarkedAsync(mark)).Should().BeEmpty();
    }

    [Fact]
    public async Task MarkAll_OfALibraryFolder_ShouldReachItsChannelsAndSubfolders()
    {
        var (_, _, folderId) = await SeedAsync();
        var library = await LibraryAsync();
        var folder = library.FolderTreeViewModel!.FindFolder(folderId)!;

        await library.MarkAllCommand.ExecuteAsync(Request(folder, VideoMark.Bookmarked, true));

        (await MarkedAsync(VideoMark.Bookmarked)).Should().BeEquivalentTo(["In channel 1", "In channel 2", "In playlist"]);
        library.ActionResult.Should().Be("Talks: 3 video(s) changed to \"Bookmarked\".");
        await library.MarkAllCommand.ExecuteAsync(Request(folder, VideoMark.Bookmarked, true));
        library.ActionResult.Should().Be("Talks: every video is already \"Bookmarked\".");
    }

    [Fact]
    public async Task MarkFoldersOwnVideos_ShouldLeaveItsChannelsAndSubfolders()
    {
        var (_, _, folderId) = await SeedAsync();
        await PutInFolderAsync("Elsewhere", folderId);
        var library = await LibraryAsync();
        var folder = library.FolderTreeViewModel!.FindFolder(folderId)!;

        await library.MarkAllCommand.ExecuteAsync(Request(folder, VideoMark.Bookmarked, true) with { OnlyFolderVideos = true });

        (await MarkedAsync(VideoMark.Bookmarked)).Should().Equal("Elsewhere");
    }

    /// <summary>The number beside a view follows the selected channel and the search, so its menu acts on those videos too.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SystemViewMenu_ShouldChangeOnlyTheVideosItCounts(bool channel)
    {
        await SeedAsync();
        var library = await LibraryAsync();
        if (channel)
            library.SelectedChannel = library.Channels.Single(c => c.Name == "Channel");
        else
            library.SearchQuery = "channel";
        await TestWait.ForIdleAsync(library);
        await library.RefreshSystemViewCountsAsync();
        var view = library.SystemViews.Single(v => v.Show == LibraryShow.NotDownloaded);
        view.Count.Should().Be(1);

        await library.MarkAllCommand.ExecuteAsync(Request(view, VideoMark.Bookmarked, true));
        (await MarkedAsync(VideoMark.Bookmarked)).Should().Equal("In channel 2");

        await library.ShowSystemViewDetailsCommand.ExecuteAsync(view);
        library.FolderDetails.Details!.Statistics!.TotalVideos.Should().Be(1);
    }

    /// <summary>These marks take videos out of the view while they are applied; still every video of the view gets them whole.</summary>
    [Theory]
    [InlineData(LibraryShow.New)]
    [InlineData(LibraryShow.WatchLater)]
    [InlineData(LibraryShow.Unwatched)]
    [InlineData(LibraryShow.ContinueWatching)]
    public async Task MarkAll_OfAView_ShouldReachEveryVideoInIt_WhenTheMarkTakesThemOutOfIt(LibraryShow show)
    {
        await SeedAsync();
        await using (var context = _factory.CreateDbContext())
        {
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.IsNew, true).SetProperty(v => v.IsWatchLater, true));
            // Half of them were started, so some have a watch history and some do not
            foreach (var id in await context.Videos.Where(v => v.ChannelId != null || show == LibraryShow.ContinueWatching).Select(v => v.Id).ToListAsync())
                context.WatchHistories.Add(new WatchHistory { VideoId = id, PercentComplete = 40, LastPositionSeconds = 60, LastWatchedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var library = await LibraryAsync();
        await library.RefreshSystemViewCountsAsync();
        var view = library.SystemViews.Single(v => v.Show == show);
        view.Count.Should().Be(4);

        await library.MarkAllCommand.ExecuteAsync(Request(view, VideoMark.Watched, true));

        (await MarkedAsync(VideoMark.Watched)).Should().HaveCount(4);
        (await MarkedAsync(VideoMark.New)).Should().BeEmpty("watching ends new");
        (await MarkedAsync(VideoMark.WatchLater)).Should().BeEmpty("and watch later");
    }

    [Fact]
    public async Task MarkAll_OfTheNewView_AsNotNew_ShouldReachEveryVideoInIt()
    {
        await SeedAsync();
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.IsNew, true).SetProperty(v => v.NewSince, DateTime.UtcNow));
        var library = await LibraryAsync();

        await library.MarkAllCommand.ExecuteAsync(Request(library.SystemViews.Single(v => v.Show == LibraryShow.New), VideoMark.New, false));

        await using var check = _factory.CreateDbContext();
        (await check.Videos.CountAsync(v => !v.IsNew && v.NewSince == null)).Should().Be(4);
    }

    [Fact]
    public async Task Descriptions_ShouldBeClearedForAVideoTheSelectionAChannelAndAView()
    {
        var (channelId, _, folderId) = await SeedAsync();
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Description, "text").SetProperty(v => v.IsFavorite, v => v.Title == "Elsewhere"));
        var library = await LibraryAsync();
        var subscriptions = Attach(library);

        await ClearAsync(library.DescriptionsCommand, library.Videos.Single(v => v.Title == "In channel 1"), 1);
        (await DescribedAsync()).Should().BeEquivalentTo(["In channel 2", "In playlist", "Elsewhere"]);
        await ClearAsync(subscriptions.LibraryActions!.DescriptionsCommand, new Channel { Id = channelId, Name = "Channel", Url = "channel" }, 2);
        (await DescribedAsync()).Should().BeEquivalentTo(["In playlist", "Elsewhere"]);
        subscriptions.CheckStatusMessage.Should().Be(Loc.F("Descriptions.Cleared", 1));
        await ClearAsync(library.DescriptionsCommand, library.SystemViews.Single(v => v.Show == LibraryShow.Favorites), 1);
        (await DescribedAsync()).Should().Equal("In playlist");
        await library.ClearSelectedDescriptionsCommand.ExecuteAsync(null);
        library.ClearDescriptions.IsOpen.Should().BeFalse("nothing is selected");
        await ClearAsync(library.DescriptionsCommand, library.FolderTreeViewModel!.FindFolder(folderId), 3);
        (await DescribedAsync()).Should().BeEmpty();

        // Every one of them asks first, with the number of videos, and changes nothing until it is confirmed
        async Task ClearAsync(System.Windows.Input.ICommand command, object? source, int videos)
        {
            var before = await DescribedAsync();
            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)command).ExecuteAsync(new DescriptionsRequest(source, Clear: true));
            library.ClearDescriptions.IsOpen.Should().BeTrue();
            library.ClearDescriptions.Question.Should().Be(Loc.F("Descriptions.AskClear", videos));
            (await DescribedAsync()).Should().Equal(before);
            await library.ClearDescriptions.ConfirmCommand.ExecuteAsync(null);
            library.ClearDescriptions.IsOpen.Should().BeFalse();
        }
    }

    [Fact]
    public async Task ClearDescriptions_OfAView_ShouldClearTheVideosAskedAbout_OrNoneWhenCancelled()
    {
        await SeedAsync();
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Description, "text"));
        var library = await LibraryAsync();
        library.SelectedChannel = library.Channels.Single(c => c.Name == "Channel");
        await TestWait.ForIdleAsync(library);
        var request = new DescriptionsRequest(library.SystemViews.Single(v => v.Show == LibraryShow.All), Clear: true);

        await library.DescriptionsCommand.ExecuteAsync(request);
        library.ClearDescriptions.CancelCommand.Execute(null);
        await library.ClearDescriptions.ConfirmCommand.ExecuteAsync(null);
        (await DescribedAsync()).Should().HaveCount(4);

        // Another channel, or all of them, opened behind the question changes nothing about it
        await library.DescriptionsCommand.ExecuteAsync(request);
        library.SelectedChannel = null;
        await TestWait.ForIdleAsync(library);
        await library.ClearDescriptions.ConfirmCommand.ExecuteAsync(null);
        (await DescribedAsync()).Should().BeEquivalentTo(["In playlist", "Elsewhere"]);
    }

    [Fact]
    public async Task SystemView_ShouldShowItsDetails()
    {
        await SeedAsync();
        var library = await LibraryAsync();

        await library.ShowSystemViewDetailsCommand.ExecuteAsync(library.SystemViews.Single(v => v.Show == LibraryShow.All));

        library.FolderDetails.IsOpen.Should().BeTrue();
        library.FolderDetails.KindText.Should().Be(Loc.T("ContainerDetails.View"));
        library.FolderDetails.HasHistory.Should().BeFalse();
        library.FolderDetails.Details!.Statistics!.TotalVideos.Should().Be(4);
        library.FolderDetails.Details.Statistics.DownloadedCount.Should().Be(1);
        library.FolderDetails.Details.RecentVideos.Should().HaveCount(4);
    }

    // ===== Folder contents =====

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmptyFolder_ShouldRemoveEverythingInIt_AndKeepTheFolder(bool ask)
    {
        var (_, _, folderId) = await SeedAsync();
        await PutInFolderAsync("Elsewhere", folderId);
        var library = await LibraryAsync(new AppSettings { ConfirmBeforeRemoveChannel = ask });
        var folder = library.FolderTreeViewModel!.FindFolder(folderId)!;

        await library.RequestEmptyFolderAsync(folder);
        library.IsEmptyFolderOpen.Should().Be(ask);
        if (ask)
        {
            library.EmptyFolderText.Should().Be(Loc.F("FolderTree.EmptyFolderText", 4, 1, 1, 1));
            library.CancelEmptyFolderCommand.Execute(null);
            (await CountsAsync()).Should().Be((4, 1, 1, 2));
            await library.RequestEmptyFolderAsync(folder);
            await library.ConfirmEmptyFolderCommand.ExecuteAsync(null);
        }

        (await CountsAsync()).Should().Be((0, 0, 0, 1));
        library.ActionResult.Should().Be(Loc.F("FolderTree.Emptied", "Talks"));
        await library.RequestEmptyFolderAsync(folder);
        library.ActionResult.Should().Be(Loc.F("FolderTree.AlreadyEmpty", "Talks"));
    }

    [Fact]
    public async Task RemoveTheFoldersOwnVideos_ShouldAskAboutThoseOnly()
    {
        var (_, _, folderId) = await SeedAsync();
        var library = await LibraryAsync();
        var folder = library.FolderTreeViewModel!.FindFolder(folderId)!;
        await library.RemoveFolderVideosAsync(folder);
        library.IsDeleteConfirmOpen.Should().BeFalse("no video was put in the folder itself");

        await PutInFolderAsync("Elsewhere", folderId);
        await library.RemoveFolderVideosAsync(folder);

        library.VideosPendingDelete!.Select(v => v.Title).Should().Equal("Elsewhere");
        library.CancelDeleteVideoCommand.Execute(null);
    }

    [Fact]
    public async Task RemoveTheFoldersOwnVideos_WithAnotherChannelOpen_ShouldKeepItsCount_AndCountTheFolderAgain()
    {
        var (_, _, folderId) = await SeedAsync();
        await PutInFolderAsync("Elsewhere", folderId);
        var library = await LibraryAsync();
        library.SelectedChannel = library.Channels.Single(c => c.Name == "Channel");
        await TestWait.ForIdleAsync(library);
        library.TotalCount.Should().Be(2);
        var folder = library.FolderTreeViewModel!.FindFolder(folderId)!;
        var before = folder.VideoCount;

        await library.RemoveFolderVideosAsync(folder);
        await library.ConfirmDeleteVideoCommand.ExecuteAsync(null);

        (await CountsAsync()).Videos.Should().Be(3);
        library.TotalCount.Should().Be(2);
        library.Videos.Should().HaveCount(2);
        library.FolderTreeViewModel!.FindFolder(folderId)!.VideoCount.Should().Be(before - 1);
    }

    [Fact]
    public async Task MarkAll_FromSubscriptions_ShouldMarkAndSayIt()
    {
        var (_, playlistId, _) = await SeedAsync();
        var library = await LibraryAsync();
        var subscriptions = Attach(library);

        await subscriptions.LibraryActions!.MarkAllCommand.ExecuteAsync(
            Request(new Playlist { Id = playlistId, Name = "List", Url = "list" }, VideoMark.Favourite, true));

        (await MarkedAsync(VideoMark.Favourite)).Should().Equal("In playlist");
        subscriptions.CheckStatusMessage.Should().Contain("List").And.Contain("Favourite");
    }

    [Fact]
    public void MarkChoices_ShouldOfferEveryMarkAndItsOpposite_WithText()
    {
        VideoMarkChoice.All.Select(c => (c.Mark, c.On)).Should().BeEquivalentTo(
            Enum.GetValues<VideoMark>().SelectMany(m => new[] { (m, true), (m, false) }));
        VideoMarkChoice.All.Should().OnlyContain(c => Loc.T(c.TextKey) != c.TextKey);
        VideoRows.Of("something else", new LibraryFilter()).Should().BeNull();
    }

    // ===== Library folders =====

    [Fact]
    public async Task DownloadPending_OfALibraryFolder_ShouldQueueEachVideoOnce_WithoutDontDownload()
    {
        var (channelId, playlistId, folderId) = await SeedAsync();
        _service.Setup(s => s.GetPendingDownloadsAsync(channelId, null)).ReturnsAsync([new("https://y/shared", "West", 4)]);
        _service.Setup(s => s.GetPendingDownloadsAsync(null, playlistId)).ReturnsAsync([new("https://y/shared", null, null), new("https://y/own", null, null)]);
        _service.Setup(s => s.GetPendingDownloadsAsync(99, null)).ReturnsAsync([new("https://y/refused", null, null)]);
        await using var context = _factory.CreateDbContext();
        var channel = await context.Channels.AsNoTracking().SingleAsync(c => c.Id == channelId);
        var playlist = await context.Playlists.AsNoTracking().SingleAsync();
        var library = await LibraryAsync();
        var subscriptions = Attach(library);
        subscriptions.Channels.Add(channel);
        subscriptions.Channels.Add(new Channel { Id = 99, Name = "No download", Url = "x", LibraryFolderId = folderId, DontDownload = true });
        subscriptions.Playlists.Add(playlist);

        await library.SubscriptionActions!.RunFolderAsync(folderId, "Talks", LibraryFolderRun.DownloadPending);

        _queue.Verify(q => q.AddToQueueAsync("https://y/shared", DownloadPriority.Normal, "West", 4), Times.Once);
        _queue.Verify(q => q.AddToQueueAsync("https://y/own", DownloadPriority.Normal, null, null), Times.Once);
        _queue.Verify(q => q.AddToQueueAsync("https://y/refused", It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public async Task DownloadPending_OfAFolderWithOnlyVideosInIt_ShouldQueueThem()
    {
        var (_, _, folderId) = await SeedAsync();
        _service.Setup(s => s.GetPendingOfFoldersAsync(It.Is<IReadOnlyCollection<int>>(ids => ids.Contains(folderId))))
            .ReturnsAsync([new("https://y/filed", null, null)]);
        var subscriptions = Attach(await LibraryAsync());

        await subscriptions.RunLibraryFolderAsync(folderId, "Talks", LibraryFolderRun.DownloadPending);

        _queue.Verify(q => q.AddToQueueAsync("https://y/filed", DownloadPriority.Normal, null, null), Times.Once);
    }

    [Fact]
    public async Task Check_OfALibraryFolderWithNothingInIt_ShouldSaySo()
    {
        var (_, _, folderId) = await SeedAsync();
        var subscriptions = Attach(await LibraryAsync());

        await subscriptions.RunLibraryFolderAsync(folderId, "Talks", LibraryFolderRun.Check);

        subscriptions.CheckStatusMessage.Should().Contain("\"Talks\" has no channels or playlists");
    }

    // ===== The Library's routes to Subscriptions =====

    [Fact]
    public async Task LibraryMenu_ShouldReachTheActionsItWasMissing_OnTheRowOfSubscriptions()
    {
        var subscriptions = Subscriptions();
        var playlist = new Playlist { Id = 8, Name = "Playlist", Url = "playlist", IsSubscribed = true };
        subscriptions.Playlists.Add(playlist);
        (CustomDownloadTargets Targets, string Name)? custom = null;
        subscriptions.CustomDownloadRequested += (targets, name) => custom = (targets, name);
        var opened = 0;
        var actions = new LibrarySubscriptionActions(subscriptions, () => opened++, () => Task.CompletedTask, () => Task.CompletedTask);
        var entry = new LibrarySidebarItem(new Playlist { Id = 8, Name = "Detached", Url = "x" });

        await actions.CustomDownload.ExecuteAsync(entry);
        custom!.Value.Targets.PlaylistIds.Should().Equal(8);
        custom.Value.Name.Should().Be("Playlist");
        opened.Should().Be(0, "the chooser opens over the Library");

        await actions.PlaylistRange.ExecuteAsync(entry);
        opened.Should().Be(1, "the range dialog is in Subscriptions");
        subscriptions.SelectedTabIndex.Should().Be(SubscriptionsViewModel.PlaylistsTab);
    }

    // ===== Videos =====

    [Fact]
    public async Task DownloadSelected_ShouldQueueOnlyVideosNotDownloaded()
    {
        await SeedAsync();
        var library = await LibraryAsync();
        foreach (var video in library.Videos)
            library.SelectedVideos.Add(video);

        await library.DownloadSelectedCommand.ExecuteAsync(null);

        _queue.Verify(q => q.AddToQueueAsync("https://example.com/c2", DownloadPriority.Normal), Times.Once);
        _queue.Verify(q => q.AddToQueueAsync("https://example.com/c1", It.IsAny<DownloadPriority>()), Times.Never, "it is downloaded");
        library.SelectedVideos.Should().BeEmpty();
    }

    [Fact]
    public async Task ReDownloadSelected_ShouldAddTheVideosToTheDownloadQueue()
    {
        // It only marked them as not downloaded, so nothing was downloaded
        await SeedAsync();
        var library = await LibraryAsync();
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "In channel 1"));

        await library.ReDownloadSelectedCommand.ExecuteAsync(null);

        _queue.Verify(q => q.AddToQueueAsync("https://example.com/c1", DownloadPriority.Normal, null, null, null, false, null,
            It.Is<DownloadChoices>(c => c.IsRedownload)), Times.Once);
        library.ActionResult.Should().Be("Queued 1 of 1 video(s).");
    }

    [Theory]
    [InlineData("example.com/c1", true)]
    [InlineData("example.com/c2", false)]
    public async Task DownloadWithName_ShouldQueueTheVideoUnderTheNameTyped(string address, bool downloaded)
    {
        await SeedAsync();
        var library = await LibraryAsync();
        var url = "https://" + address;
        var video = library.Videos.Single(v => v.Url == url);
        video.IsDownloaded.Should().Be(downloaded);
        if (downloaded)
            video.FilePath = Path.Combine("folder", "Old name.mp4");

        library.DownloadWithNameCommand.Execute(video);
        var dialog = library.RenameDialog;
        dialog.Heading.Should().Be(downloaded ? "Download again with name" : "Download with name");
        dialog.SaveLabel.Should().Be(downloaded ? "Download again" : "Download video");
        dialog.NewName.Should().Be(downloaded ? "Old name" : "");

        foreach (var refused in new[] { " ", "a/b", "con" })
        {
            dialog.NewName = refused;
            await dialog.SaveCommand.ExecuteAsync(null);
            dialog.HasError.Should().BeTrue();
            dialog.IsOpen.Should().BeTrue();
        }

        _queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), null, null, null, false, null, It.IsAny<DownloadChoices>()), Times.Never);
        var expected = new DownloadChoices { FileName = "My talk", IsRedownload = downloaded };
        dialog.NewName = "My talk.mp4";
        await dialog.SaveCommand.ExecuteAsync(null);

        dialog.IsOpen.Should().BeFalse();
        _queue.Verify(q => q.AddToQueueAsync(url, DownloadPriority.Normal, null, null, null, false, null, expected), Times.Once);
    }

    [Fact]
    public async Task DownloadAgainWithName_ShouldDoNothingForTheNameTheFileHas()
    {
        await SeedAsync();
        var library = await LibraryAsync();
        var video = library.Videos.Single(v => v.Title == "In channel 1");
        video.FilePath = Path.Combine("folder", "Old name.mp4");

        library.DownloadWithNameCommand.Execute(video);
        await library.RenameDialog.SaveCommand.ExecuteAsync(null);

        library.RenameDialog.IsOpen.Should().BeFalse();
        _queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), null, null, null, false, null, It.IsAny<DownloadChoices>()), Times.Never);
    }

    [Theory]
    [InlineData(DownloadStatus.Complete, VideoLiveStatus.NotLive, true)]
    [InlineData(DownloadStatus.Queued, VideoLiveStatus.NotLive, true)]
    [InlineData(DownloadStatus.Downloading, VideoLiveStatus.NotLive, false)]
    [InlineData(DownloadStatus.Queued, VideoLiveStatus.Upcoming, false)]
    [InlineData(DownloadStatus.Queued, VideoLiveStatus.Live, false)]
    public void DownloadWithName_ShouldBeOfferedOnlyWhenTheVideoCanBeDownloaded(DownloadStatus status, VideoLiveStatus live, bool offered) =>
        new Video { Url = "https://example.com/v", Title = "V", Status = status, LiveStatus = live }.CanDownloadWithName.Should().Be(offered);

    [Fact]
    public async Task VideoMenu_ShouldCopyTheUrl_AndRunACustomDownload()
    {
        await SeedAsync();
        var library = await LibraryAsync();
        string? copied = null;
        library.CopyTextAsync = text =>
        {
            copied = text;
            return Task.FromResult(true);
        };
        (CustomDownloadTargets Targets, string Name)? custom = null;
        library.CustomDownloadRequested += (targets, name) => custom = (targets, name);
        var video = library.Videos.Single(v => v.Title == "In playlist");

        await library.CopyVideoUrlCommand.ExecuteAsync(video);
        library.StartCustomDownloadCommand.Execute(video);

        copied.Should().Be(video.Url);
        custom!.Value.Targets.Videos.Select(v => v.Url).Should().Equal(video.Url);
        custom.Value.Targets.IsEmpty.Should().BeFalse();
        custom.Value.Name.Should().Be("In playlist");
    }

    [Fact]
    public async Task CustomDownload_OfVideos_ShouldQueueThemWithTheSet()
    {
        var set = new CustomDownload { Name = "Mine", ProfileId = 3 };

        var outcome = await new CustomDownloadRunner(_service.Object, null, _queue.Object, null)
            .RunAsync(set, CustomDownloadTargets.ForVideos(new[] { "https://y/1", "https://y/1", "https://y/2" }.Select(url => new Video { Url = url, Title = url })));

        outcome.Should().Be(new CustomDownloadOutcome(0, 0, 2, 0, 0) { Videos = 2 });
        _queue.Verify(q => q.AddToQueueAsync("https://y/1", DownloadPriority.Normal, null, 3, null, false, null,
            It.Is<DownloadChoices>(c => c.CustomDownloadId == set.Id)), Times.Once);
    }

    // ===== Helpers =====

    private static VideoMarkRequest Request(object source, VideoMark mark, bool on) =>
        new(source, VideoMarkChoice.All.Single(c => c.Mark == mark && c.On == on));

    private SubscriptionsViewModel Subscriptions()
    {
        var settings = new AppSettings();
        return new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, settings), settings,
            folderRepository: new FolderRepository(_factory), queue: _queue.Object);
    }

    private SubscriptionsViewModel Attach(LibraryViewModel library)
    {
        var subscriptions = Subscriptions();
        library.AttachSubscriptions(subscriptions, () => { });
        return subscriptions;
    }

    private async Task PutInFolderAsync(string title, int folderId)
    {
        await using var context = _factory.CreateDbContext();
        await context.Videos.Where(v => v.Title == title).ExecuteUpdateAsync(s => s.SetProperty(v => v.FolderId, folderId));
    }

    private async Task<List<string>> DescribedAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Where(v => v.Description != null).Select(v => v.Title).ToListAsync();
    }

    private async Task<(int Videos, int Channels, int Playlists, int Folders)> CountsAsync()
    {
        await using var context = _factory.CreateDbContext();
        return (await context.Videos.CountAsync(), await context.Channels.CountAsync(), await context.Playlists.CountAsync(), await context.Folders.CountAsync());
    }

    private async Task<LibraryViewModel> LibraryAsync(AppSettings? settings = null)
    {
        var library = new LibraryViewModel(new VideoRepository(_factory), _factory, folderRepository: new FolderRepository(_factory),
            videoStateService: new VideoStateService(_factory), settings: settings)
        { WatchQueue = () => _queue.Object };
        await TestWait.ForIdleAsync(library);
        await library.FolderTreeViewModel!.LoadFoldersCommand.ExecuteAsync(null);
        return library;
    }

    private async Task<List<string>> MarkedAsync(VideoMark mark)
    {
        await using var context = _factory.CreateDbContext();
        var watched = await context.WatchHistories.Where(w => w.IsWatched).Select(w => w.VideoId).ToListAsync();
        return (await context.Videos.AsNoTracking().ToListAsync()).Where(v => mark switch
        {
            VideoMark.Downloaded => v.Status == DownloadStatus.Complete,
            VideoMark.Watched => watched.Contains(v.Id),
            VideoMark.New => v.IsNew,
            VideoMark.Favourite => v.IsFavorite,
            VideoMark.WatchLater => v.IsWatchLater,
            VideoMark.Bookmarked => v.IsBookmarked,
            VideoMark.Archived => v.IsArchived,
            _ => v.IsMissing
        }).Select(v => v.Title).ToList();
    }

    /// <summary>A library folder with a channel of two videos, and a subfolder with a playlist of one; one video is elsewhere.</summary>
    private async Task<(int ChannelId, int PlaylistId, int FolderId)> SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        var folder = new Folder { Name = "Talks", CreatedAt = DateTime.UtcNow };
        context.Folders.Add(folder);
        await context.SaveChangesAsync();
        var subfolder = new Folder { Name = "Old", ParentFolderId = folder.Id, CreatedAt = DateTime.UtcNow };
        context.Folders.Add(subfolder);
        await context.SaveChangesAsync();
        var channel = new Channel { Name = "Channel", Url = "channel", LibraryFolderId = folder.Id, CreatedAt = DateTime.UtcNow };
        var playlist = new Playlist { Name = "List", Url = "list", LibraryFolderId = subfolder.Id, CreatedAt = DateTime.UtcNow };
        context.AddRange(channel, playlist);
        await context.SaveChangesAsync();
        var inPlaylist = Video("In playlist", "p1", null);
        context.Videos.AddRange(Video("In channel 1", "c1", channel.Id, DownloadStatus.Complete), Video("In channel 2", "c2", channel.Id),
            inPlaylist, Video("Elsewhere", "e1", null));
        await context.SaveChangesAsync();
        context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = inPlaylist });
        await context.SaveChangesAsync();
        return (channel.Id, playlist.Id, folder.Id);

        static Video Video(string title, string id, int? channelId, DownloadStatus status = DownloadStatus.Queued) => new()
        {
            Title = title,
            Url = $"https://example.com/{id}",
            ChannelId = channelId,
            Status = status,
            CreatedAt = DateTime.UtcNow
        };
    }
}
