using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

[Collection(SqlitePoolCollection.Name)]
public class LibrarySidebarNavigationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _appDownloadDir;
    private readonly string _externalLibraryRoot;
    private readonly IsolatedDbFactory _contextFactory;
    private readonly VideoRepository _videoRepository;
    private readonly AppSettings _settings;

    public LibrarySidebarNavigationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "LibrarySidebarNav", Guid.NewGuid().ToString("N"));
        _appDownloadDir = Path.Combine(_tempDir, "app-downloads");
        _externalLibraryRoot = Path.Combine(_tempDir, "tartube-library");
        Directory.CreateDirectory(_appDownloadDir);
        Directory.CreateDirectory(_externalLibraryRoot);

        _contextFactory = new IsolatedDbFactory(Path.Combine(_tempDir, "test.db"));
        using var db = _contextFactory.CreateDbContext();
        db.Database.EnsureCreated();

        _videoRepository = new VideoRepository(_contextFactory);
        _settings = new AppSettings { DownloadFolder = _appDownloadDir };
    }

    private LibraryViewModel CreateViewModel() => new(_videoRepository, _contextFactory, settings: _settings);

    private static Task WaitUntilLoadedAsync(LibraryViewModel vm) => TestWait.ForIdleAsync(vm);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task ResolveLibraryFolder_ShouldPreferChannelsLibraryRootOverAppFolder()
    {
        var ch1Folder = Path.Combine(_externalLibraryRoot, "Channel One");
        var ch2Folder = Path.Combine(_externalLibraryRoot, "Channel Two");
        Directory.CreateDirectory(ch1Folder);
        Directory.CreateDirectory(ch2Folder);

        await using (var db = _contextFactory.CreateDbContext())
        {
            db.Channels.AddRange(
                new Channel { Name = "Channel One", Url = "https://example.com/@one", DownloadFolder = ch1Folder, CreatedAt = DateTime.UtcNow },
                new Channel { Name = "Channel Two", Url = "https://example.com/@two", DownloadFolder = ch2Folder, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var vm = CreateViewModel();
        await WaitUntilLoadedAsync(vm);

        // Even if the host shell didn't wire a custom provider, Library resolves the real library root
        // (matching SubscriptionsViewModel.LibraryFolder) rather than the app's own default folder.
        var resolved = vm.ResolveLibraryFolder(tartubeFolderOverride: null);
        resolved.Should().Be(_externalLibraryRoot);
        resolved.Should().NotBe(_appDownloadDir);
    }

    [Fact]
    public async Task LibrariesSidebar_ShouldListChannelsAndStandalonePlaylistsOnly()
    {
        await using (var db = _contextFactory.CreateDbContext())
        {
            var channel = new Channel
            {
                Name = "Alpha Channel",
                Url = "https://example.com/@alpha",
                CreatedAt = DateTime.UtcNow
            };
            db.Channels.Add(channel);
            await db.SaveChangesAsync();

            var standalonePlaylist = new Playlist
            {
                Name = "Standalone Favorites",
                Url = "https://example.com/playlist?list=PL1",
                ChannelId = null,
                IsSubscribed = true,
                CreatedAt = DateTime.UtcNow
            };
            var channelPlaylist = new Playlist
            {
                Name = "Channel Nested Playlist",
                Url = "https://example.com/playlist?list=PL2",
                ChannelId = channel.Id,
                IsSubscribed = true,
                CreatedAt = DateTime.UtcNow
            };
            db.Playlists.AddRange(standalonePlaylist, channelPlaylist);
            await db.SaveChangesAsync();
        }

        var vm = CreateViewModel();
        await WaitUntilLoadedAsync(vm);

        vm.FilteredLibraries.Select(i => i.Name).Should().BeEquivalentTo(["Alpha Channel", "Standalone Favorites"]);
        vm.FilteredLibraries.Should().NotContain(i => i.Name == "Channel Nested Playlist");
        vm.TotalLibrariesCount.Should().Be(2);
    }

    [Fact]
    public async Task LibrarySidebarSearchQuery_ShouldFilterChannelsAndPlaylistsCaseInsensitively()
    {
        await using (var db = _contextFactory.CreateDbContext())
        {
            db.Channels.AddRange(
                new Channel { Name = "History Archive", Url = "https://example.com/@hist", CreatedAt = DateTime.UtcNow },
                new Channel { Name = "Science Weekly", Url = "https://example.com/@sci", CreatedAt = DateTime.UtcNow });
            db.Playlists.Add(new Playlist
            {
                Name = "Ancient History Lectures",
                Url = "https://example.com/playlist?list=PLHIST",
                ChannelId = null,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var vm = CreateViewModel();
        await WaitUntilLoadedAsync(vm);

        vm.LibrarySidebarSearchQuery = "history";
        vm.HasLibrarySidebarSearchQuery.Should().BeTrue();
        vm.FilteredLibraries.Select(i => i.Name).Should().BeEquivalentTo(["History Archive", "Ancient History Lectures"]);
        vm.HasNoMatchingLibraries.Should().BeFalse();

        vm.LibrarySidebarSearchQuery = "nonexistent-xyz";
        vm.FilteredLibraries.Should().BeEmpty();
        vm.HasNoMatchingLibraries.Should().BeTrue();

        vm.ClearLibrarySidebarSearchCommand.Execute(null);
        vm.FilteredLibraries.Should().HaveCount(3);
    }

    [Fact]
    public async Task SwitchingLibrariesDuringSearch_ReplacesResultsAndClearsThePreviousInspector()
    {
        await using var db = _contextFactory.CreateDbContext();
        var channel = new Channel { Name = "Channel", Url = "channel" };
        var playlist = new Playlist { Name = "Playlist", Url = "playlist" };
        var first = new Video { Title = "Lesson one", Url = "one", Channel = channel };
        var second = new Video { Title = "Lesson two", Url = "two" };
        db.AddRange(first, new PlaylistVideo { Playlist = playlist, Video = second });
        await db.SaveChangesAsync();

        var vm = CreateViewModel();
        await WaitUntilLoadedAsync(vm);
        vm.SelectedLibraryEntry = vm.FilteredLibraries.Single(i => i.IsChannel);
        vm.SearchQuery = "lesson";
        await vm.SearchCommand.ExecuteAsync(null);
        await WaitUntilLoadedAsync(vm);
        vm.Videos.Should().ContainSingle().Which.Id.Should().Be(first.Id);
        vm.SelectedVideo = vm.Videos.Single();

        vm.SelectedLibraryEntry = vm.FilteredLibraries.Single(i => i.IsPlaylist);
        await WaitUntilLoadedAsync(vm);
        vm.SearchQuery.Should().Be("lesson");
        vm.Videos.Should().ContainSingle().Which.Id.Should().Be(second.Id);
        vm.TotalCount.Should().Be(1);
        vm.InspectorVideo.Should().BeNull();
    }

    [Fact]
    public async Task SelectingSidebarPlaylist_ShouldFilterLibraryByPlaylist()
    {
        int playlistId;
        await using (var db = _contextFactory.CreateDbContext())
        {
            var playlist = new Playlist
            {
                Name = "Mixtape Playlist",
                Url = "https://example.com/playlist?list=PLMIX",
                ChannelId = null,
                CreatedAt = DateTime.UtcNow
            };
            db.Playlists.Add(playlist);

            var v1 = new Video { Title = "Inside Playlist", Url = "https://example.com/1", CreatedAt = DateTime.UtcNow };
            var v2 = new Video { Title = "Outside Playlist", Url = "https://example.com/2", CreatedAt = DateTime.UtcNow };
            db.Videos.AddRange(v1, v2);
            await db.SaveChangesAsync();

            playlistId = playlist.Id;
            db.PlaylistVideos.Add(new PlaylistVideo { PlaylistId = playlist.Id, VideoId = v1.Id, Playlist = playlist, Video = v1, Position = 1 });
            await db.SaveChangesAsync();
        }

        var vm = CreateViewModel();
        await WaitUntilLoadedAsync(vm);

        var entry = vm.FilteredLibraries.Single(i => i.IsPlaylist && i.Playlist?.Id == playlistId);
        entry.PlaylistVideoCount.Should().Be(1);

        vm.SelectedLibraryEntry = entry;

        await WaitUntilLoadedAsync(vm);

        vm.PlaylistFilter.Should().NotBeNull();
        vm.PlaylistFilter!.Id.Should().Be(playlistId);
        vm.SelectedChannel.Should().BeNull();
        vm.Videos.Select(v => v.Title).Should().Equal("Inside Playlist");
    }

    [Fact]
    public async Task ChannelPage_ShouldListItsPlaylistsAndOpenThem()
    {
        await using var db = _contextFactory.CreateDbContext();
        var channel = new Channel { Name = "Parent", Url = "channel" };
        var other = new Channel { Name = "Other", Url = "other" };
        var inBoth = new Video { Title = "In the playlist", Url = "one", Channel = channel };
        db.AddRange(other, inBoth, new Video { Title = "Only the channel", Url = "two", Channel = channel },
            new PlaylistVideo { Playlist = new Playlist { Name = "Its playlist", Url = "p1", Channel = channel }, Video = inBoth },
            new Playlist { Name = "Empty playlist", Url = "p2", Channel = channel },
            new Playlist { Name = "Not its playlist", Url = "p3" });
        await db.SaveChangesAsync();
        var vm = CreateViewModel();
        await WaitUntilLoadedAsync(vm);
        vm.HasChannelPlaylists.Should().BeFalse("all videos are shown, not a channel");

        vm.SelectedLibraryEntry = vm.FilteredLibraries.Single(i => i.Name == "Parent");
        await TestWait.UntilAsync(() => vm.HasChannelPlaylists);
        vm.ChannelPlaylists.Select(p => (p.Name, p.Count, p.IsShown)).Should().Equal(("Empty playlist", 0, false), ("Its playlist", 1, false));

        vm.ShowChannelPlaylistCommand.Execute(vm.ChannelPlaylists[1]);
        await TestWait.UntilAsync(() => vm.ChannelPlaylists.Any(p => p.IsShown));
        await WaitUntilLoadedAsync(vm);
        vm.Videos.Select(v => v.Title).Should().Equal("In the playlist");
        vm.ChannelPlaylists.Should().HaveCount(2, "the channel's other playlists stay at hand");

        vm.ShowChannelPlaylistCommand.Execute(vm.ChannelPlaylists[1]);
        await TestWait.UntilAsync(() => vm.ChannelPlaylists.All(p => !p.IsShown));
        await WaitUntilLoadedAsync(vm);
        vm.SelectedChannel!.Name.Should().Be("Parent");
        vm.TotalCount.Should().Be(2);

        vm.SelectedLibraryEntry = vm.FilteredLibraries.Single(i => i.Name == "Other");
        await TestWait.UntilAsync(() => !vm.HasChannelPlaylists);
    }

    [Fact]
    public void OrganizerDrawer_ShouldStartClosedAndSwitchTabsCleanly()
    {
        var vm = CreateViewModel();

        vm.IsOrganizerOpen.Should().BeFalse();
        vm.ActiveOrganizerTab.Should().Be(LibraryOrganizerTab.Folders);

        vm.SelectOrganizerTabCommand.Execute("Tags");
        vm.IsOrganizerOpen.Should().BeTrue();
        vm.IsOrganizerTagsActive.Should().BeTrue();
        vm.IsOrganizerFoldersActive.Should().BeFalse();

        vm.CloseOrganizerCommand.Execute(null);
        vm.IsOrganizerOpen.Should().BeFalse();

        // Setting legacy section properties opens the Organizer on the corresponding tab
        vm.IsCollectionsSectionOpen = true;
        vm.IsOrganizerOpen.Should().BeTrue();
        vm.IsOrganizerCollectionsActive.Should().BeTrue();

        vm.IsSavedSearchesSectionOpen = true;
        vm.IsOrganizerOpen.Should().BeTrue();
        vm.IsOrganizerSavedSearchesActive.Should().BeTrue();
    }

    [Fact]
    public async Task RepairSplitDownloads_ShouldPreselectActiveChannelOrPlaylistFolderAndResetForAllVideos()
    {
        var channelDir = Path.Combine(_externalLibraryRoot, "Tech Talks");
        var playlistDir = Path.Combine(_externalLibraryRoot, "Standup Playlist");
        Directory.CreateDirectory(channelDir);
        Directory.CreateDirectory(playlistDir);

        await using (var db = _contextFactory.CreateDbContext())
        {
            db.Channels.Add(new Channel
            {
                Name = "Tech Talks",
                Url = "https://example.com/@techtalks",
                DownloadFolder = channelDir,
                CreatedAt = DateTime.UtcNow
            });
            db.Playlists.Add(new Playlist
            {
                Name = "Standup Playlist",
                Url = "https://example.com/playlist?list=PLSTAND",
                ChannelId = null,
                DownloadFolder = playlistDir,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var vm = CreateViewModel();
        await WaitUntilLoadedAsync(vm);
        vm.ShowRepairSplitOverride = _ => Task.CompletedTask;

        // 1. Selecting a channel and opening Repair Split pre-selects that channel's folder
        vm.SelectedChannel = vm.Channels.Single(c => c.Name == "Tech Talks");
        await vm.RepairSplitDownloadsCommand.ExecuteAsync(null);
        vm.SplitDownloadRepair.Should().NotBeNull();
        vm.SplitDownloadRepair!.UseCustomFolder.Should().BeTrue();
        vm.SplitDownloadRepair.CustomFolderPath.Should().Be(channelDir);

        // 2. Switching to a standalone playlist and opening Repair Split pre-selects that playlist's folder
        var playlistEntry = vm.FilteredLibraries.Single(i => i.IsPlaylist && i.Name == "Standup Playlist");
        vm.SelectedLibraryEntry = playlistEntry;
        await vm.RepairSplitDownloadsCommand.ExecuteAsync(null);
        vm.SplitDownloadRepair.UseCustomFolder.Should().BeTrue();
        vm.SplitDownloadRepair.CustomFolderPath.Should().Be(playlistDir);

        // 3. Returning to All Videos resets Repair Split to scan all library folders
        vm.ClearChannelFilterCommand.Execute(null);
        await vm.RepairSplitDownloadsCommand.ExecuteAsync(null);
        vm.SplitDownloadRepair.UseCustomFolder.Should().BeFalse();
        vm.SplitDownloadRepair.CustomFolderPath.Should().BeEmpty();

        // 4. Right-clicking a sidebar channel directly pre-selects its folder
        var channelEntry = vm.FilteredLibraries.Single(i => i.IsChannel && i.Name == "Tech Talks");
        await vm.RepairSplitForSidebarItemCommand.ExecuteAsync(channelEntry);
        vm.SplitDownloadRepair.UseCustomFolder.Should().BeTrue();
        vm.SplitDownloadRepair.CustomFolderPath.Should().Be(channelDir);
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
