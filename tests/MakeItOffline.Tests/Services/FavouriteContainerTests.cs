using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Favourite playlists and library folders (SU9): saved, shown, and found by the checks of their videos.</summary>
public sealed class FavouriteContainerTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;

    public FavouriteContainerTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task SetAsync_ShouldSaveAPlaylistOrFolderFavourite_AndSayWhenItIsGone()
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.Playlists.Add(new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures", CreatedAt = DateTime.UtcNow });
            context.Folders.Add(new Folder { Name = "Talks" });
            await context.SaveChangesAsync();
        }

        var favorites = new FavoriteContainers(_factory);

        (await favorites.SetAsync(FavoriteContainerKind.Playlist, 1, true)).Should().BeTrue();
        (await favorites.SetAsync(FavoriteContainerKind.Folder, 1, true)).Should().BeTrue();
        (await favorites.SetAsync(FavoriteContainerKind.Folder, 99, true)).Should().BeFalse("there is no such folder");

        await using var check = _factory.CreateDbContext();
        (await check.Playlists.SingleAsync()).IsFavorite.Should().BeTrue();
        (await check.Folders.SingleAsync()).IsFavorite.Should().BeTrue();
    }

    [Fact]
    public async Task IsInFavoriteFolder_ShouldBeTrueForAFavouriteFolderAndTheFoldersInIt()
    {
        int outer, inner, plain;
        await using (var context = _factory.CreateDbContext())
        {
            var favourite = new Folder { Name = "Favourite", IsFavorite = true };
            var child = new Folder { Name = "Child", ParentFolder = favourite };
            var other = new Folder { Name = "Other" };
            context.Folders.AddRange(favourite, child, other);
            await context.SaveChangesAsync();
            (outer, inner, plain) = (favourite.Id, child.Id, other.Id);
        }

        var videos = new VideoRepository(_factory);

        (await videos.IsInFavoriteFolderAsync(outer)).Should().BeTrue();
        (await videos.IsInFavoriteFolderAsync(inner)).Should().BeTrue("a folder inside a favourite one counts");
        (await videos.IsInFavoriteFolderAsync(plain)).Should().BeFalse();
        (await videos.IsInFavoriteFolderAsync(null)).Should().BeFalse();
    }

    [Fact]
    public void Playlist_FavoriteMenuHeader_ShouldFollowTheFlag()
    {
        var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures" };
        playlist.FavoriteMenuHeader.Should().Be("Mark as favourite");
        playlist.IsFavorite = true;
        playlist.FavoriteMenuHeader.Should().Be("Remove from favourites");
    }

    [Fact]
    public async Task FolderViewModel_ToggleFavorite_ShouldSaveAndShowIt()
    {
        var folder = new Folder { Name = "Talks" };
        await using (var context = _factory.CreateDbContext())
        {
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
        }

        var viewModel = new FolderViewModel(folder) { Favorites = () => new FavoriteContainers(_factory) };
        viewModel.FavoriteMenuHeader.Should().Be("Mark as favourite");

        await viewModel.ToggleFavoriteCommand.ExecuteAsync(null);

        viewModel.IsFavorite.Should().BeTrue();
        viewModel.FavoriteMenuHeader.Should().Be("Remove from favourites");
        await using var check = _factory.CreateDbContext();
        (await check.Folders.SingleAsync()).IsFavorite.Should().BeTrue();
    }

    [Fact]
    public async Task LibraryViewModel_TogglePlaylistFavorite_ShouldSaveIt()
    {
        var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures", CreatedAt = DateTime.UtcNow };
        await using (var context = _factory.CreateDbContext())
        {
            context.Playlists.Add(playlist);
            await context.SaveChangesAsync();
        }

        var vm = new LibraryViewModel(new VideoRepository(_factory), _factory);
        await vm.RefreshCurrentPageAsync();
        await TestWait.ForIdleAsync(vm);

        await vm.TogglePlaylistFavoriteCommand.ExecuteAsync(playlist);

        playlist.IsFavorite.Should().BeTrue();
        await using var check = _factory.CreateDbContext();
        (await check.Playlists.SingleAsync()).IsFavorite.Should().BeTrue();
    }

    /// <summary>
    /// A favourite folder with a subfolder, a channel in the subfolder and a playlist in the folder, each with a video,
    /// and a channel and a video outside it.
    /// </summary>
    private async Task<(int Folder, int Channel, int Playlist)> SeedVideosAsync()
    {
        await using var context = _factory.CreateDbContext();
        var folder = new Folder { Name = "Talks" };
        var inner = new Folder { Name = "2024", ParentFolder = folder };
        context.Folders.AddRange(folder, inner);
        await context.SaveChangesAsync();
        var channel = new Channel { Url = "https://www.youtube.com/@in", Name = "In", CreatedAt = DateTime.UtcNow, LibraryFolderId = inner.Id };
        var other = new Channel { Url = "https://www.youtube.com/@out", Name = "Out", CreatedAt = DateTime.UtcNow };
        var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures", CreatedAt = DateTime.UtcNow, LibraryFolderId = folder.Id };
        Video Video(string name) => new() { Url = $"https://www.youtube.com/watch?v={name}", Title = name, CreatedAt = DateTime.UtcNow };
        var (filed, ofChannel, ofPlaylist, outside) = (Video("filed"), Video("channel"), Video("playlist"), Video("outside"));
        filed.Folder = folder;
        ofChannel.Channel = channel;
        outside.Channel = other;
        context.Videos.AddRange(filed, ofChannel, ofPlaylist, outside);
        context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = ofPlaylist });
        await context.SaveChangesAsync();
        return (folder.Id, channel.Id, playlist.Id);
    }

    private async Task<string[]> FavouriteTitlesAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Where(v => v.IsFavorite).OrderBy(v => v.Title).Select(v => v.Title).ToArrayAsync();
    }

    [Theory]
    [InlineData(FavoriteContainerKind.Channel, new[] { "channel" })]
    [InlineData(FavoriteContainerKind.Playlist, new[] { "playlist" })]
    [InlineData(FavoriteContainerKind.Folder, new[] { "channel", "filed", "playlist" })]
    public async Task SetAsync_ShouldAlsoMarkAndUnmarkTheVideosInIt(FavoriteContainerKind kind, string[] expected)
    {
        var ids = await SeedVideosAsync();
        var id = kind switch { FavoriteContainerKind.Channel => ids.Channel, FavoriteContainerKind.Playlist => ids.Playlist, _ => ids.Folder };
        var favorites = new FavoriteContainers(_factory);

        (await favorites.SetAsync(kind, id, true)).Should().BeTrue();
        (await FavouriteTitlesAsync()).Should().Equal(expected);
        await using (var context = _factory.CreateDbContext())
        {
            (await context.Channels.CountAsync(c => c.IsFavorite)).Should().Be(kind == FavoriteContainerKind.Channel ? 1 : 0,
                "only the videos in a folder follow it, not its channels");
        }

        (await favorites.SetAsync(kind, id, false)).Should().BeTrue();
        (await FavouriteTitlesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task LibraryViewModel_MarkingAChannel_ShouldShowItsVideosAsFavourites()
    {
        var ids = await SeedVideosAsync();
        var vm = new LibraryViewModel(new VideoRepository(_factory), _factory);
        await vm.RefreshCurrentPageAsync();
        await TestWait.ForIdleAsync(vm);
        Channel channel;
        await using (var context = _factory.CreateDbContext())
            channel = await context.Channels.AsNoTracking().SingleAsync(c => c.Id == ids.Channel);

        await vm.ToggleChannelFavoriteCommand.ExecuteAsync(channel);

        vm.Videos.Should().ContainSingle(v => v.IsFavorite).Which.Title.Should().Be("channel");
    }
}
