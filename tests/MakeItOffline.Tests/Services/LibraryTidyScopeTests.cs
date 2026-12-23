using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Tidy files of one channel, playlist or library folder (LI24): only its own videos are looked at, and a file another
/// video of a shared folder uses is never changed. And "Remove videos without a web address".
/// </summary>
public sealed class LibraryTidyScopeTests : IDisposable
{
    private static readonly TidyOptions DeleteDescriptions = new()
    {
        CheckMissingFiles = false,
        CheckThumbnails = false,
        CheckMetadata = false,
        Descriptions = TidyFileAction.Delete,
        Thumbnails = TidyFileAction.Delete
    };

    private static readonly TidyOptions RemoveOnly = DeleteDescriptions with
    {
        Descriptions = TidyFileAction.Keep,
        Thumbnails = TidyFileAction.Keep,
        RemoveWithoutAddress = true
    };

    private readonly string _library = Path.Combine(Path.GetTempPath(), $"tidy-scope-{Guid.NewGuid():N}");
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly PermanentDelete _trash = new();

    public LibraryTidyScopeTests()
    {
        Directory.CreateDirectory(_library);
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_library, recursive: true);
    }

    private LibraryTidyService Service() => new(_factory, () => _library, null, null, _trash, null, () => Path.Combine(_library, "archive.txt"));

    private string Write(string name, string text = "x")
    {
        var path = Path.Combine(_library, name);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<T> AddAsync<T>(T row) where T : class
    {
        await using var context = _factory.CreateDbContext();
        context.Add(row);
        await context.SaveChangesAsync();
        return row;
    }

    private Task<Channel> AddChannelAsync(string name, int? folderId = null) =>
        AddAsync(new Channel { Name = name, Url = $"https://www.youtube.com/@{name}", LibraryFolderId = folderId, CreatedAt = DateTime.UtcNow });

    /// <summary>A downloaded video with a description beside it, all in the one shared folder.</summary>
    private async Task<Video> AddVideoAsync(string title, int? channelId = null, int? folderId = null, string extension = ".mp4", string? url = null,
        string? thumbnail = null, bool onDisk = true)
    {
        var file = Path.Combine(_library, title + extension);
        if (onDisk)
        {
            Write(title + extension);
            Write(title + ".description");
        }

        return await AddAsync(new Video
        {
            Url = url ?? $"https://www.youtube.com/watch?v={Guid.NewGuid():N}",
            Title = title,
            FilePath = file,
            ThumbnailFilePath = thumbnail,
            ChannelId = channelId,
            FolderId = folderId,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
    }

    private bool Exists(string name) => File.Exists(Path.Combine(_library, name));

    private static IEnumerable<string> Changed(TidyPlan plan) => plan.Items.Where(i => i.IsChange).Select(i => Path.GetFileName(i.Path));

    [Fact]
    public async Task AChannel_ShouldChangeOnlyItsOwnFiles_InASharedFolder()
    {
        var talks = await AddChannelAsync("talks");
        var music = await AddChannelAsync("music");
        await AddVideoAsync("Talk", talks.Id);
        await AddVideoAsync("Song", music.Id);
        await AddVideoAsync("Loose");
        Write("Unknown.mp4");
        Write("Unknown.description");
        var scope = new TidyScope(TidyScopeKind.Channel, talks.Id, "talks");

        var plan = await Service().ScanAsync(DeleteDescriptions, scope: scope);

        plan.Videos.Should().Be(1);
        Changed(plan).Should().Equal("Talk.description");
        (await Service().ApplyAsync(plan.Items, scope: scope)).Deleted.Should().Be(1);
        Exists("Talk.description").Should().BeFalse();
        Exists("Talk.mp4").Should().BeTrue();
        Exists("Song.description").Should().BeTrue();
        Exists("Loose.description").Should().BeTrue();
        Exists("Unknown.description").Should().BeTrue();
    }

    [Fact]
    public async Task APlaylist_ShouldTidyTheVideosInIt()
    {
        var playlist = await AddAsync(new Playlist { Name = "Mix", Url = "https://www.youtube.com/playlist?list=PL1", CreatedAt = DateTime.UtcNow });
        var inside = await AddVideoAsync("Inside");
        await AddVideoAsync("Outside");
        await AddAsync(new PlaylistVideo { PlaylistId = playlist.Id, VideoId = inside.Id, Playlist = null!, Video = null! });

        var plan = await Service().ScanAsync(DeleteDescriptions, scope: new TidyScope(TidyScopeKind.Playlist, playlist.Id, "Mix"));

        Changed(plan).Should().Equal("Inside.description");
    }

    [Fact]
    public async Task ALibraryFolder_ShouldTidyItsSubfoldersAndTheirChannelsAndPlaylists()
    {
        var top = await AddAsync(new Folder { Name = "Top" });
        var sub = await AddAsync(new Folder { Name = "Sub", ParentFolderId = top.Id });
        var other = await AddAsync(new Folder { Name = "Other" });
        var channel = await AddChannelAsync("talks", sub.Id);
        var playlist = await AddAsync(new Playlist { Name = "Mix", Url = "https://www.youtube.com/playlist?list=PL1", LibraryFolderId = top.Id, CreatedAt = DateTime.UtcNow });
        await AddVideoAsync("Direct", folderId: top.Id);
        await AddVideoAsync("Channel", channel.Id);
        var listed = await AddVideoAsync("Listed");
        await AddAsync(new PlaylistVideo { PlaylistId = playlist.Id, VideoId = listed.Id, Playlist = null!, Video = null! });
        await AddVideoAsync("Elsewhere", folderId: other.Id);

        var plan = await Service().ScanAsync(DeleteDescriptions, scope: new TidyScope(TidyScopeKind.Folder, top.Id, "Top"));

        Changed(plan).Should().BeEquivalentTo("Direct.description", "Channel.description", "Listed.description");
    }

    [Fact]
    public async Task AFileOfAnotherVideoToo_ShouldBeLeftAlone()
    {
        var talks = await AddChannelAsync("talks");
        var music = await AddChannelAsync("music");
        // The same name in another format, so the description can be either's
        await AddVideoAsync("Shared", talks.Id);
        await AddVideoAsync("Shared", music.Id, extension: ".webm");
        // A picture named after the one video, recorded as the other's
        await AddVideoAsync("Mine", talks.Id);
        await AddVideoAsync("Theirs", music.Id, thumbnail: Write("Mine.jpg"));
        // The other video's file is gone, its description is still there and also reads as "Part" of the own video
        await AddVideoAsync("Part", talks.Id);
        await AddVideoAsync("Part.en", music.Id, onDisk: false);
        Write("Part.en.description");

        var plan = await Service().ScanAsync(DeleteDescriptions, scope: new TidyScope(TidyScopeKind.Channel, talks.Id, "talks"));

        Changed(plan).Should().BeEquivalentTo("Mine.description", "Part.description");
    }

    [Fact]
    public async Task Apply_ShouldLeaveAFileAlone_ThatBecameAnotherVideosSinceTheScan()
    {
        var talks = await AddChannelAsync("talks");
        await AddVideoAsync("Talk", talks.Id);
        var moved = await AddVideoAsync("Moved", talks.Id);
        var scope = new TidyScope(TidyScopeKind.Channel, talks.Id, "talks");
        var plan = await Service().ScanAsync(DeleteDescriptions, scope: scope);
        await AddVideoAsync("Talk", extension: ".webm");
        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Id == moved.Id).ExecuteUpdateAsync(u => u.SetProperty(v => v.ChannelId, (int?)null));

        var result = await Service().ApplyAsync(plan.Items, scope: scope);

        result.Deleted.Should().Be(0);
        result.Problems.Should().HaveCount(2);
        Exists("Talk.description").Should().BeTrue();
        Exists("Moved.description").Should().BeTrue();
    }

    [Fact]
    public async Task TheDownloadArchive_ShouldNotBeOffered_ForOneSource()
    {
        var talks = await AddChannelAsync("talks");
        Write("archive.txt", "youtube dQw4w9WgXcQ\n");
        var options = new TidyOptions { DeleteDownloadArchive = true };

        (await Service().ScanAsync(options)).Items.Should().Contain(i => i.Kind == TidyItemKind.DeleteArchive);
        (await Service().ScanAsync(options, scope: new TidyScope(TidyScopeKind.Channel, talks.Id, "talks"))).Items
            .Should().NotContain(i => i.Kind == TidyItemKind.DeleteArchive);
        new TidyViewModel(Service(), new TidyScope(TidyScopeKind.Channel, talks.Id, "talks")).IsWholeLibrary.Should().BeFalse();
    }

    [Fact]
    public async Task RemoveWithoutAddress_ShouldTakeOnlyThoseVideosOut_AndKeepTheirFiles()
    {
        var talks = await AddChannelAsync("talks");
        var noAddress = await AddVideoAsync("No address", talks.Id, url: "");
        var blank = await AddAsync(new Video { Url = "  ", Title = "Blank", ChannelId = talks.Id, CreatedAt = DateTime.UtcNow });
        var elsewhere = await AddVideoAsync("Elsewhere", url: "");
        var normal = await AddVideoAsync("Normal", talks.Id);
        var scope = new TidyScope(TidyScopeKind.Channel, talks.Id, "talks");

        (await Service().ScanAsync(RemoveOnly with { RemoveWithoutAddress = false }, scope: scope)).Items.Should().BeEmpty();
        var plan = await Service().ScanAsync(RemoveOnly, scope: scope);
        plan.Items.Select(i => i.VideoId).Should().Equal(noAddress.Id, blank.Id);
        plan.Items.Should().OnlyContain(i => i.Kind == TidyItemKind.RemoveVideo && i.IsChange);

        // One got its address after the scan
        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Id == blank.Id).ExecuteUpdateAsync(u => u.SetProperty(v => v.Url, "https://example.com/v"));
        var result = await Service().ApplyAsync(plan.Items, scope: scope);

        result.Removed.Should().Be(1);
        result.Deleted.Should().Be(0);
        Exists("No address.mp4").Should().BeTrue();
        Exists("No address.description").Should().BeTrue();
        await using (var context = _factory.CreateDbContext())
            (await context.Videos.Select(v => v.Id).ToListAsync()).Should().BeEquivalentTo([blank.Id, elsewhere.Id, normal.Id]);

        (await Service().ScanAsync(RemoveOnly)).Items.Select(i => i.VideoId).Should().Equal([elsewhere.Id], "the whole library is looked at without a scope");
    }

    [Fact]
    public async Task ViewModel_ShouldNameItsSource_AndAskBeforeRemoving()
    {
        var talks = await AddChannelAsync("talks");
        await AddVideoAsync("No address", talks.Id, url: "");
        await AddVideoAsync("Loose", url: "");
        var dialog = new TidyViewModel(Service(), new TidyScope(TidyScopeKind.Channel, talks.Id, "talks"))
        {
            CheckMissingFiles = false,
            CheckThumbnails = false,
            CheckMetadata = false,
            RemoveWithoutAddress = true
        };
        dialog.Heading.Should().Be(Loc.F("Tidy.HeadingChannel", "talks"));
        dialog.WindowTitle.Should().Contain("talks");

        await dialog.ScanCommand.ExecuteAsync(null);
        dialog.Rows.Should().ContainSingle().Which.What.Should().Be(Loc.T("Tidy.KindRemove"));
        dialog.ApplyCommand.Execute(null);
        dialog.ConfirmText.Should().Be(Loc.F("Tidy.ConfirmRemove", 1), "no file is deleted or moved");
        await using (var context = _factory.CreateDbContext())
            (await context.Videos.CountAsync()).Should().Be(2, "nothing changes before the question is answered");
        await dialog.ConfirmApplyCommand.ExecuteAsync(null);

        dialog.StatusText.Should().Contain(Loc.F("Tidy.Removed", 1));
        await using (var context = _factory.CreateDbContext())
            (await context.Videos.SingleAsync()).Title.Should().Be("Loose");
    }

    [Fact]
    public void TheFolderTree_ShouldAskForTheRowsOwnScope()
    {
        var tree = new FolderTreeViewModel(new MakeItOffline.Avalonia.Data.Repositories.FolderRepository(_factory));
        var asked = new List<TidyScope>();
        tree.TidyRequested += asked.Add;
        var folder = new FolderViewModel(new Folder { Id = 4, Name = "Top" });

        tree.TidyCommand.Execute(folder);
        tree.TidyCommand.Execute(new LibraryFolderSourceViewModel(new LibraryFolderSource(LibraryFolderSourceKind.Playlist, 7, "Mix", 4), folder));

        asked.Should().Equal(new TidyScope(TidyScopeKind.Folder, 4, "Top"), new TidyScope(TidyScopeKind.Playlist, 7, "Mix"));
    }

    private Task<Video> AddRecordAsync(string title, int? channelId, Action<Video> change)
    {
        var video = new Video { Url = $"https://www.youtube.com/watch?v={Guid.NewGuid():N}", Title = title, ChannelId = channelId, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        change(video);
        return AddAsync(video);
    }

    [Theory]
    [InlineData("separate file")]
    [InlineData("separate file with a relative path")]
    [InlineData("subtitle file")]
    [InlineData("relative thumbnail")]
    [InlineData("relative video")]
    public async Task AFileAnotherVideoRecorded_ShouldBeLeftAlone(string how)
    {
        var talks = await AddChannelAsync("talks");
        var music = await AddChannelAsync("music");
        await AddVideoAsync("Mine", talks.Id);
        var cover = Write("cover.jpg");
        var own = await AddVideoAsync("Talk", talks.Id);
        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Id == own.Id).ExecuteUpdateAsync(u => u.SetProperty(v => v.SeparateFiles, cover));
        var scope = new TidyScope(TidyScopeKind.Channel, talks.Id, "talks");
        var before = await Service().ScanAsync(DeleteDescriptions, scope: scope);
        Changed(before).Should().BeEquivalentTo("Mine.description", "Talk.description", "cover.jpg");

        await AddRecordAsync("Song", music.Id, v =>
        {
            v.FilePath = how == "relative video" ? "Talk.webm" : Path.Combine(_library, "Song.mp4");
            v.SeparateFiles = how switch { "separate file" => cover, "separate file with a relative path" => "cover.jpg", _ => null };
            v.ThumbnailFilePath = how == "relative thumbnail" ? "cover.jpg" : null;
            if (how == "subtitle file")
                v.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "en", Format = "vtt", FilePath = cover, Source = "Downloaded" });
        });

        var after = await Service().ScanAsync(DeleteDescriptions, scope: scope);
        var applied = await Service().ApplyAsync(before.Items, scope: scope);

        Changed(after).Should().BeEquivalentTo(how == "relative video" ? ["Mine.description"] : ["Mine.description", "Talk.description"]);
        applied.Problems.Should().NotBeEmpty("the library changed since the scan");
        Exists("cover.jpg").Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WholeLibrary_ShouldKeepASharedFile_AlsoWhenTheOtherVideosPathIsRelative(bool otherHasAFile)
    {
        var cover = Write("cover.jpg");
        Write("One.mp4");
        await AddRecordAsync("One", null, v => (v.FilePath, v.SeparateFiles) = (Path.Combine(_library, "One.mp4"), cover));
        Changed(await Service().ScanAsync(DeleteDescriptions)).Should().Equal("cover.jpg");
        await AddRecordAsync("Two", null, v => (v.FilePath, v.SeparateFiles) = (otherHasAFile ? "Two.mp4" : null, "cover.jpg"));

        Changed(await Service().ScanAsync(DeleteDescriptions)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AVideoWithARelativePath_ShouldBeTidiedInTheDownloadFolder_AndItsRecordFollow(bool scoped)
    {
        var talks = await AddChannelAsync("talks");
        Write("Talk.mp4");
        Write("Talk.jpg");
        var video = await AddRecordAsync("Talk", talks.Id, v => (v.FilePath, v.ThumbnailFilePath) = ("Talk.mp4", "Talk.jpg"));
        var scope = scoped ? new TidyScope(TidyScopeKind.Channel, talks.Id, "talks") : null;

        var plan = await Service().ScanAsync(DeleteDescriptions with { Thumbnails = TidyFileAction.MoveToSubFolder }, scope: scope);
        var result = await Service().ApplyAsync(plan.Items, scope: scope);

        plan.Outside.Should().Be(0);
        result.Moved.Should().Be(1);
        await using var context = _factory.CreateDbContext();
        (await context.Videos.AsNoTracking().SingleAsync(v => v.Id == video.Id)).ThumbnailFilePath.Should().Be(Path.Combine(_library, ".thumbs", "Talk.jpg"));
    }

    [Fact]
    public void NamesOfOtherVideos_ShouldBeFoundByFolder_WithoutReadingAllOfThem()
    {
        var files = Enumerable.Range(0, 50_000).Select(i => Path.Combine(_library, $"folder {i % 5_000}", $"Video {i}.mp4")).ToHashSet();
        var others = new LibraryTidyService.OtherVideos(files, files);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var found = Enumerable.Range(0, 5_000).Sum(i => others.NamesIn(Path.Combine(_library, $"folder {i}")).Count());

        found.Should().Be(50_000);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "walking all names for each folder takes far longer");
    }

    [Fact]
    public async Task WhatIsSavedWithAMarkedVideosFile_ShouldStay()
    {
        var talks = await AddChannelAsync("talks");
        await AddVideoAsync("Shared", talks.Id);
        // Marked as not downloaded: its file stays on disk, and with it what was saved with it
        var marked = await AddVideoAsync("Shared", extension: ".webm");
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync(v => v.Id == marked.Id);
            (video.UnlinkedFilePath, video.FilePath, video.Status) = (video.FilePath, null, DownloadStatus.Queued);
            await context.SaveChangesAsync();
        }

        // On its own its file has no video, so only the library says that the description can be its
        File.Delete(Path.Combine(_library, "Shared.webm"));

        var plan = await Service().ScanAsync(DeleteDescriptions, scope: new TidyScope(TidyScopeKind.Channel, talks.Id, "talks"));

        Changed(plan).Should().BeEmpty();
    }

    [Fact]
    public async Task ARelativePath_ShouldBeLookedForInTheDownloadFolder()
    {
        var talks = await AddChannelAsync("talks");
        var video = await AddVideoAsync("Talk", talks.Id);
        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Id == video.Id).ExecuteUpdateAsync(set => set.SetProperty(v => v.FilePath, "Talk.mp4"));

        var plan = await Service().ScanAsync(DeleteDescriptions with { CheckMissingFiles = true });

        plan.Items.Should().NotContain(i => i.Kind == TidyItemKind.FileMissing);
        Changed(plan).Should().Equal("Talk.description");
    }
}
