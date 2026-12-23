using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DataDownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// The Details of playlists and library folders (SU12), hidden library folders (SU16), names from metadata (SU23) and
/// search and replace in addresses (SU24), on a real database.
/// </summary>
public sealed class ContainerToolsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<MakeItOfflineDbContext> _options;
    private readonly TestDbContextFactory _factory;

    public ContainerToolsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using var context = new MakeItOfflineDbContext(_options);
        context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(_options);
    }

    public void Dispose() => _connection.Dispose();

    private MakeItOfflineDbContext Open() => new(_options);

    private static Video NewVideo(string id, DataDownloadStatus status = DataDownloadStatus.Complete, int? channelId = null,
        int? folderId = null, string? uploader = null, string? infoJson = null) => new()
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = $"Video {id}",
            Status = status,
            ChannelId = channelId,
            FolderId = folderId,
            Uploader = uploader,
            InfoJsonPath = infoJson,
            FileSizeBytes = status == DataDownloadStatus.Complete ? 1000 : null,
            CreatedAt = DateTime.UtcNow
        };

    // ---- SU12: Details of a playlist and of a library folder ----

    [Fact]
    public async Task GetPlaylistAsync_ShouldCountItsVideosAndListItsProblems()
    {
        await using (var db = Open())
        {
            var playlist = new Playlist
            {
                Name = "Talks",
                Url = "https://www.youtube.com/playlist?list=talks",
                CreatedAt = DateTime.UtcNow,
                LastCheckError = "HTTP Error 404",
                LastCheckWarnings = "Two videos are private"
            };
            db.Playlists.Add(playlist);
            var inIt = NewVideo("p1");
            var pending = NewVideo("p2", DataDownloadStatus.Queued);
            var outside = NewVideo("p3");
            db.Videos.AddRange(inIt, pending, outside);
            await db.SaveChangesAsync();
            db.PlaylistVideos.Add(new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = inIt.Id, Video = inIt, Position = 1 });
            db.PlaylistVideos.Add(new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = pending.Id, Video = pending, Position = 2 });
            await db.SaveChangesAsync();
        }

        var details = await new ContainerDetailsService(_factory).GetPlaylistAsync(1);

        details.Should().NotBeNull();
        details!.Kind.Should().Be(ContainerKind.Playlist);
        details.Name.Should().Be("Talks");
        details.Statistics.TotalVideos.Should().Be(2);
        details.Statistics.DownloadedCount.Should().Be(1);
        details.Statistics.PendingCount.Should().Be(1);
        details.Problems.Select(p => p.Text).Should().Equal("HTTP Error 404", "Two videos are private");
        details.RecentVideos.Should().HaveCount(2);
        (await new ContainerDetailsService(_factory).GetPlaylistAsync(99)).Should().BeNull();
    }

    [Fact]
    public async Task GetFolderAsync_ShouldCountItsSubfoldersChannelsAndPlaylists()
    {
        await using (var db = Open())
        {
            var music = new Folder { Name = "Music", CreatedAt = DateTime.UtcNow };
            db.Folders.Add(music);
            await db.SaveChangesAsync();
            var rock = new Folder { Name = "Rock", ParentFolderId = music.Id, CreatedAt = DateTime.UtcNow };
            var other = new Folder { Name = "Other", CreatedAt = DateTime.UtcNow };
            db.Folders.AddRange(rock, other);
            await db.SaveChangesAsync();

            var channel = new Channel
            {
                Name = "Band",
                Url = "https://www.youtube.com/@band",
                LibraryFolderId = rock.Id,
                CreatedAt = DateTime.UtcNow,
                LastCheckError = "Sign in to confirm"
            };
            var outsideChannel = new Channel { Name = "Elsewhere", Url = "https://www.youtube.com/@elsewhere", LibraryFolderId = other.Id, CreatedAt = DateTime.UtcNow };
            db.Channels.AddRange(channel, outsideChannel);
            await db.SaveChangesAsync();

            db.Videos.AddRange(
                NewVideo("f1", folderId: music.Id),
                NewVideo("f2", DataDownloadStatus.Queued, channelId: channel.Id),
                NewVideo("f3", channelId: outsideChannel.Id),
                NewVideo("f4", folderId: other.Id));
            await db.SaveChangesAsync();
        }

        var details = await new ContainerDetailsService(_factory).GetFolderAsync(1);

        details.Should().NotBeNull();
        details!.Kind.Should().Be(ContainerKind.Folder);
        details.Path.Should().Be("Music");
        details.Subfolders.Should().Be(1);
        details.Channels.Should().Be(1);
        details.Playlists.Should().Be(0);
        details.Statistics.TotalVideos.Should().Be(2);
        details.Statistics.DownloadedCount.Should().Be(1);
        details.Problems.Should().ContainSingle().Which.Should().Be(new ContainerProblem("Band", "Sign in to confirm"));

        var rockDetails = await new ContainerDetailsService(_factory).GetFolderAsync(2);
        rockDetails!.Path.Should().Be("Music/Rock");
        rockDetails.Statistics.TotalVideos.Should().Be(1);
    }

    [Fact]
    public async Task ContainerDetailsViewModel_ShouldOpenAndSayWhenItIsGone()
    {
        await using (var db = Open())
        {
            db.Folders.Add(new Folder { Name = "Shows", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var vm = new ContainerDetailsViewModel(() => new ContainerDetailsService(_factory), () => null);
        await vm.OpenFolderAsync(1);

        vm.IsOpen.Should().BeTrue();
        vm.IsFolder.Should().BeTrue();
        vm.Title.Should().Be("Shows");
        vm.HasError.Should().BeFalse();

        await vm.OpenPlaylistAsync(42);
        vm.HasError.Should().BeTrue();
        vm.CloseDetailsCommand.Execute(null);
        vm.IsOpen.Should().BeFalse();
    }

    // ---- SU16: hidden library folders ----

    [Fact]
    public async Task HiddenFolders_ShouldLeaveTheTreeWithTheirSubfolders_AndComeBackAllAtOnce()
    {
        var repository = new FolderRepository(_factory);
        var music = await repository.AddAsync(new Folder { Name = "Music", CreatedAt = DateTime.UtcNow });
        var rock = await repository.AddAsync(new Folder { Name = "Rock", ParentFolderId = music.Id, CreatedAt = DateTime.UtcNow });
        await repository.AddAsync(new Folder { Name = "Talks", CreatedAt = DateTime.UtcNow });

        await repository.SetHiddenAsync(rock.Id, true);
        var shown = FolderTreeViewModel.WithoutHidden(await repository.GetFolderTreeAsync(), out var hidden);
        hidden.Should().Be(1);
        shown.Select(f => f.Name).Should().BeEquivalentTo(["Music", "Talks"]);
        shown.Single(f => f.Name == "Music").ChildFolders.Should().BeEmpty();

        await repository.SetHiddenAsync(music.Id, true);
        FolderTreeViewModel.WithoutHidden(await repository.GetFolderTreeAsync(), out hidden).Select(f => f.Name).Should().Equal("Talks");
        hidden.Should().Be(1, "the hidden subfolder of a hidden folder is not counted again");

        (await repository.ShowAllHiddenAsync()).Should().Be(2);
        FolderTreeViewModel.WithoutHidden(await repository.GetFolderTreeAsync(), out hidden).Should().HaveCount(2);
        hidden.Should().Be(0);
    }

    // ---- SU23: names from metadata ----

    [Theory]
    [InlineData("{\"channel\": \"Real Channel\", \"uploader\": \"Uploader\"}", SourceKind.Channel, "Real Channel")]
    [InlineData("{\"uploader\": \"Uploader\"}", SourceKind.Channel, "Uploader")]
    [InlineData("{\"playlist_title\": \"Best of\", \"playlist\": \"PL1\"}", SourceKind.Playlist, "Best of")]
    [InlineData("{\"playlist\": \"Mixes\"}", SourceKind.Playlist, "Mixes")]
    [InlineData("{\"channel\": \"  \"}", SourceKind.Channel, null)]
    [InlineData("not json", SourceKind.Channel, null)]
    [InlineData("[1, 2]", SourceKind.Playlist, null)]
    public void NameIn_ShouldReadTheNameOfTheChannelOrPlaylist(string json, SourceKind kind, string? name)
    {
        ContainerNameReset.NameIn(json, kind).Should().Be(name);
    }

    [Fact]
    public void MostCommon_ShouldTakeTheNameMostGive_AndTheFirstOnATie()
    {
        ContainerNameReset.MostCommon(["A", "B", "B", null, " "]).Should().Be(("B", 2));
        ContainerNameReset.MostCommon(["A", "B"]).Should().Be(("A", 1));
        ContainerNameReset.MostCommon([null, ""]).Should().BeNull();
    }

    [Fact]
    public async Task NameReset_ShouldProposeTheMetadataNames_AndRenameOnlyTheChosen()
    {
        await using (var db = Open())
        {
            var renamed = new Channel { Name = "@oldhandle", Url = "https://www.youtube.com/@oldhandle", CreatedAt = DateTime.UtcNow };
            var right = new Channel { Name = "Right Name", Url = "https://www.youtube.com/@right", CreatedAt = DateTime.UtcNow };
            var byUploader = new Channel { Name = "Imported", Url = "https://www.youtube.com/@imported", CreatedAt = DateTime.UtcNow };
            db.Channels.AddRange(renamed, right, byUploader);
            var playlist = new Playlist { Name = "PL123", Url = "https://www.youtube.com/playlist?list=PL123", CreatedAt = DateTime.UtcNow };
            db.Playlists.Add(playlist);
            await db.SaveChangesAsync();

            var a = NewVideo("n1", channelId: renamed.Id, infoJson: "a.info.json");
            var b = NewVideo("n2", channelId: right.Id, infoJson: "b.info.json");
            db.Videos.AddRange(a, b,
                NewVideo("n3", channelId: byUploader.Id, uploader: "Uploader Name"),
                NewVideo("n4", channelId: byUploader.Id, uploader: "Uploader Name"));
            await db.SaveChangesAsync();
            db.PlaylistVideos.Add(new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = a.Id, Video = a, Position = 1 });
            await db.SaveChangesAsync();
        }

        var files = new Dictionary<string, string>
        {
            ["a.info.json"] = "{\"channel\": \"New Name\", \"playlist_title\": \"Favourite talks\"}",
            ["b.info.json"] = "{\"channel\": \"Right Name\"}"
        };
        var reset = new ContainerNameReset(_factory);
        var proposals = await reset.ProposeAsync((path, kind) => path != null && files.TryGetValue(path, out var json)
            ? ContainerNameReset.NameIn(json, kind)
            : null);

        proposals.Select(p => (p.Kind, p.CurrentName, p.MetadataName)).Should().BeEquivalentTo([
            (SourceKind.Channel, "@oldhandle", "New Name"),
            (SourceKind.Channel, "Imported", "Uploader Name"),
            (SourceKind.Playlist, "PL123", "Favourite talks")
        ]);

        var chosen = proposals.Where(p => p.Kind == SourceKind.Channel)
            .Select(p => (p, p.CurrentName == "Imported" ? "My own name" : p.MetadataName));
        (await reset.ApplyAsync(chosen)).Should().Be(2);

        await using var check = Open();
        var channels = await check.Channels.OrderBy(c => c.Id).ToListAsync();
        channels[0].Name.Should().Be("New Name");
        channels[0].CustomName.Should().BeNull();
        channels[2].Name.Should().Be("Uploader Name");
        channels[2].CustomName.Should().Be("My own name");
        (await check.Playlists.SingleAsync()).Name.Should().Be("PL123", "it was not chosen");
    }

    // ---- SU24: search and replace in addresses ----

    private static readonly SourceUrls[] Sources =
    [
        new(SourceKind.Channel, 1, "One", ["https://www.youtube.com/@one", "https://www.youtube.com/channel/UC1"]),
        new(SourceKind.Playlist, 2, "Two", ["https://www.youtube.com/playlist?list=PL2"]),
        new(SourceKind.Channel, 3, "Three", ["https://vimeo.com/three"])
    ];

    [Fact]
    public void Preview_ShouldListOnlyWhatChanges()
    {
        var changes = SourceUrlReplace.Preview(Sources, "www.youtube.com", "m.youtube.com", regex: false, matchCase: false);

        changes.Should().HaveCount(2);
        changes[0].After.Should().Equal("https://m.youtube.com/@one", "https://m.youtube.com/channel/UC1");
        changes[1].After.Should().Equal("https://m.youtube.com/playlist?list=PL2");
        changes.Should().OnlyContain(c => c.CanApply);
    }

    [Fact]
    public void Preview_ShouldUseGroupsOfARegularExpression_AndTakeDollarsAsTextOtherwise()
    {
        var regex = SourceUrlReplace.Preview(Sources, @"youtube\.com/@(\w+)", "youtube.com/c/$1", regex: true, matchCase: true);
        regex.Should().ContainSingle().Which.After[0].Should().Be("https://www.youtube.com/c/one");

        var plain = SourceUrlReplace.Preview(Sources, "vimeo.com/three", "vimeo.com/$1", regex: false, matchCase: true);
        plain.Should().ContainSingle().Which.After[0].Should().Be("https://vimeo.com/$1");
    }

    [Fact]
    public void Preview_ShouldRefuseWhatWouldNotBeAWebAddress()
    {
        var changes = SourceUrlReplace.Preview(Sources, "https://", "", regex: false, matchCase: false);

        changes.Should().HaveCount(3).And.OnlyContain(c => !c.CanApply && c.Problem != null);
    }

    [Fact]
    public void Preview_ShouldMatchCaseOnlyWhenAsked()
    {
        SourceUrlReplace.Preview(Sources, "VIMEO", "player.vimeo", regex: false, matchCase: true).Should().BeEmpty();
        SourceUrlReplace.Preview(Sources, "VIMEO", "player.vimeo", regex: false, matchCase: false).Should().ContainSingle();
    }

    [Theory]
    [InlineData("", false, true)]
    [InlineData("youtube", false, false)]
    [InlineData("(unclosed", true, true)]
    [InlineData("(closed)", true, false)]
    public void WhyCannotSearch_ShouldRefuseAnEmptySearchAndAWrongExpression(string find, bool regex, bool refused)
    {
        (SourceUrlReplace.WhyCannotSearch(find, regex) != null).Should().Be(refused);
    }

    [Fact]
    public async Task ApplyAndUndo_ShouldSaveTheAddressesAndPutThemBack()
    {
        await using (var db = Open())
        {
            db.Channels.Add(new Channel
            {
                Name = "One",
                Url = "https://www.youtube.com/@one",
                ExtraUrls = "https://www.youtube.com/channel/UC1",
                CreatedAt = DateTime.UtcNow
            });
            db.Playlists.Add(new Playlist { Name = "Two", Url = "https://www.youtube.com/playlist?list=PL2", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var replace = new SourceUrlReplace(_factory);
        var sources = await replace.ReadAllAsync();
        var changes = SourceUrlReplace.Preview(sources, "www.", "", regex: false, matchCase: true);
        var before = await replace.ApplyAsync(changes);

        await using (var check = Open())
        {
            var channel = await check.Channels.SingleAsync();
            channel.Url.Should().Be("https://youtube.com/@one");
            channel.ExtraUrls.Should().Be("https://youtube.com/channel/UC1");
            (await check.Playlists.SingleAsync()).Url.Should().Be("https://youtube.com/playlist?list=PL2");
        }

        await replace.UndoAsync(before);

        await using (var check = Open())
        {
            var channel = await check.Channels.SingleAsync();
            channel.Url.Should().Be("https://www.youtube.com/@one");
            channel.ExtraUrls.Should().Be("https://www.youtube.com/channel/UC1");
            (await check.Playlists.SingleAsync()).Url.Should().Be("https://www.youtube.com/playlist?list=PL2");
        }
    }

    [Fact]
    public async Task Apply_ShouldForgetTheIdOfAChannelThatBecomesAnotherOne()
    {
        const string id = "UC1234567890123456789012";
        await using (var db = Open())
        {
            db.Channels.Add(new Channel { Name = "Old", Url = "https://www.youtube.com/@old/videos", ChannelId = id, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        async Task<string?> IdAfterAsync(string find, string with)
        {
            var replace = new SourceUrlReplace(_factory);
            await replace.ApplyAsync(SourceUrlReplace.Preview(await replace.ReadAllAsync(), find, with, regex: false, matchCase: true));
            await using var check = Open();
            return (await check.Channels.SingleAsync()).ChannelId;
        }

        (await IdAfterAsync("/videos", "/streams")).Should().Be(id, "another tab is the same channel");
        (await IdAfterAsync("@old", "@new")).Should().BeNull("its feed would be the old channel's");
    }

    [Fact]
    public async Task Apply_ShouldRefuseAChangeWithAProblem()
    {
        var replace = new SourceUrlReplace(_factory);
        var bad = new SourceUrlChange(SourceKind.Playlist, 1, "Bad", ["https://a.example"], ["a.example"], "Not a web address: a.example");

        var act = () => replace.ApplyAsync([bad]);

        await act.Should().ThrowAsync<ArgumentException>();
    }
}
