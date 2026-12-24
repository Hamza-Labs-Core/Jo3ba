using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>What an import does to a library that has videos already: files, dates, marks and paths.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubeSecondImportTests : IDisposable
{
    private static readonly DateTime Received = DateTimeOffset.FromUnixTimeSeconds(1500000000).UtcDateTime;

    private static readonly string Library = TartubeScript.Of("""
        talks = container(Channel, 10, 'Talks', source='https://www.youtube.com/@talks')
        video(11, 'One', talks, 'aBvideo_001', receive_time=1500000000, fav_flag=True, bookmark_flag=True, waiting_flag=True, archive_flag=True)
        video(12, 'Two', talks, 'aBvideo_002', receive_time=1500000000)
        """);

    private readonly TartubeTestDatabase _tartube = new(Library);

    public void Dispose() => _tartube.Dispose();

    private string InTalks(string name) => Path.Combine(_tartube.Downloads, "Talks", name);

    private async Task<Dictionary<string, Video>> VideosAsync()
    {
        await using var context = _tartube.Factory.CreateDbContext();
        return await context.Videos.AsNoTracking().ToDictionaryAsync(v => v.Title);
    }

    private async Task ChangeAsync(string title, Action<Video> change)
    {
        await using var context = _tartube.Factory.CreateDbContext();
        change(await context.Videos.SingleAsync(v => v.Title == title));
        await context.SaveChangesAsync();
    }

    private async Task AddAsync(params Video[] videos)
    {
        await using var context = _tartube.Factory.CreateDbContext();
        context.Videos.AddRange(videos);
        await context.SaveChangesAsync();
    }

    /// <summary>The titles auto-delete would take after some days, with 30 days for the channel.</summary>
    private async Task<IEnumerable<string>> DeletedAfterAsync(int days, bool fromUpload = false)
    {
        await using (var context = _tartube.Factory.CreateDbContext())
            await context.Channels.ExecuteUpdateAsync(set => set.SetProperty(c => c.AutoDelete, true));
        await ChangeAsync("One", v => v.IsArchived = false);
        var settings = new AppSettings
        {
            AutoDeleteEnabled = true,
            AutoDeleteOlderThanDays = 30,
            AutoDeleteKeepFavorites = false,
            AutoDeleteCountFromUploadDate = fromUpload
        };
        return (await new AutoDeleteService(_tartube.Factory, () => settings, () => DateTime.UtcNow.AddDays(days)).PreviewAsync())
            .Select(c => c.Title).Order();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoDelete_ShouldCountFromTheImport_NotFromTartubesDate(bool fromUpload)
    {
        _tartube.Put("Talks", "One.mp4");
        _tartube.Put("Talks", "Two.mp4");

        await _tartube.ImportAsync();

        (await VideosAsync())["One"].DownloadedAt.Should().Be(Received, "the library shows when Tartube got it");
        (await DeletedAfterAsync(0, fromUpload)).Should().BeEmpty();
        (await DeletedAfterAsync(29, fromUpload)).Should().BeEmpty();
        (await DeletedAfterAsync(31, fromUpload)).Should().Equal("One", "Two");
    }

    [Fact]
    public async Task AutoDelete_ShouldCountFromTheImportThatFoundTheFile()
    {
        await _tartube.ImportAsync();
        _tartube.Put("Talks", "One.mp4");
        await _tartube.ImportAsync();
        _tartube.Put("Talks", "Two.mp4");
        await new VideoPropertiesService(_tartube.Factory).SetFileAsync((await VideosAsync())["Two"].Id, InTalks("Two.mp4"));

        (await VideosAsync()).Values.Should().OnlyContain(v => v.FilePath != null);
        (await DeletedAfterAsync(0)).Should().BeEmpty();
        (await DeletedAfterAsync(31)).Should().Equal("One", "Two");
    }

    [Fact]
    public async Task WhatAnEarlierVersionImported_ShouldCountFromTheNextImport_AndKeepItsMarksOff()
    {
        _tartube.Put("Talks", "One.mp4");
        _tartube.Put("Talks", "Two.mp4");
        await _tartube.ImportAsync();
        foreach (var title in new[] { "One", "Two" })
            await ChangeAsync(title, v => (v.FileAddedAt, v.TartubeMarksAt, v.IsFavorite, v.IsBookmarked, v.IsWatchLater, v.IsArchived) = (null, null, false, false, false, false));
        (await DeletedAfterAsync(0)).Should().Equal(new[] { "One", "Two" }, "only Tartube's date is known");

        await _tartube.ImportAsync();

        (await DeletedAfterAsync(0)).Should().BeEmpty();
        (await DeletedAfterAsync(31)).Should().Equal("One", "Two");
        (await VideosAsync())["One"].Should().BeEquivalentTo(new { IsFavorite = false, IsBookmarked = false, IsWatchLater = false });
    }

    [Fact]
    public async Task AFileOfAnotherVideo_ShouldBeTakenAwayFromAnOldWrongLink()
    {
        _tartube.Put("Talks", "One.mp4");
        await _tartube.ImportAsync();
        await ChangeAsync("One", v => (v.FilePath, v.Status) = (null, DownloadStatus.Queued));
        await ChangeAsync("Two", v =>
        {
            (v.FilePath, v.Status, v.FileSizeBytes) = (InTalks("One.mp4"), DownloadStatus.Complete, 5);
            v.ThumbnailFilePath = InTalks("One.jpg");
        });

        await _tartube.ImportAsync();

        var videos = await VideosAsync();
        videos["One"].Should().BeEquivalentTo(new { FilePath = InTalks("One.mp4"), Status = DownloadStatus.Complete });
        videos["Two"].Should().BeEquivalentTo(new { FilePath = (string?)null, ThumbnailFilePath = (string?)null, Status = DownloadStatus.Queued });
    }

    [Fact]
    public async Task ImportingAgain_ShouldNotBringBackMarksThatWereTakenOff()
    {
        _tartube.Put("Talks", "One.mp4");
        await _tartube.ImportAsync();
        var one = (await VideosAsync())["One"];
        (one.IsFavorite, one.IsBookmarked, one.IsWatchLater, one.IsArchived).Should().Be((true, true, true, true));
        await ChangeAsync("One", v => (v.IsFavorite, v.IsBookmarked, v.IsWatchLater, v.IsArchived) = (false, false, false, false));

        await _tartube.ImportAsync();

        one = (await VideosAsync())["One"];
        (one.IsFavorite, one.IsBookmarked, one.IsWatchLater, one.IsArchived).Should().Be((false, false, false, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Marks_ShouldArriveForAVideoJo3baOnlyKnewFromItsOwnCheck(bool firstWithoutMarks)
    {
        await AddAsync(new Video { Title = "One", Url = "https://www.youtube.com/watch?v=aBvideo_001", CreatedAt = DateTime.UtcNow });
        if (firstWithoutMarks)
            await _tartube.ImportAsync(o => o.ImportUserMarks = false);

        await _tartube.ImportAsync();

        var one = (await VideosAsync())["One"];
        (one.IsFavorite, one.IsBookmarked, one.IsWatchLater, one.IsArchived).Should().Be((true, true, true, true));
    }

    [Theory]
    [InlineData("https://youtu.be/aBvideo_001")]
    [InlineData("http://youtube.com/watch?v=aBvideo_001&t=5")]
    public async Task AVideoKnownByAnotherFormOfItsAddress_ShouldNotComeTwice(string url)
    {
        _tartube.Put("Talks", "One.mp4");
        await AddAsync(new Video { Title = "One", Url = url, CreatedAt = DateTime.UtcNow });

        await _tartube.ImportAsync();

        var videos = await VideosAsync();
        videos.Keys.Should().BeEquivalentTo("One", "Two");
        videos["One"].FilePath.Should().Be(InTalks("One.mp4"));
    }

    [Fact]
    public async Task APathThatIsGone_ShouldGiveWayToTheFileTartubeHas_ButNotOnADriveThatIsAway()
    {
        _tartube.Put("Talks", "One.mp4");
        _tartube.Put("Talks", "Two.mp4");
        var away = OperatingSystem.IsWindows() ? @"\\jo3ba-no-such-host\share\Two.mp4" : "/media/jo3ba-no-such-disk/Two.mp4";
        await _tartube.ImportAsync();
        await ChangeAsync("One", v => v.FilePath = InTalks("Moved away.mp4"));
        await ChangeAsync("Two", v => v.FilePath = away);

        await _tartube.ImportAsync();

        var videos = await VideosAsync();
        videos["One"].FilePath.Should().Be(InTalks("One.mp4"));
        videos["Two"].FilePath.Should().Be(away);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APathThatIsGone_ShouldStayWhenTartubeHasNoFileEither(bool rescan)
    {
        _tartube.Put("Talks", "One.mp4");
        await _tartube.ImportAsync();
        var elsewhere = Path.Combine(_tartube.Downloads, "Elsewhere", "Mine.mp4");
        _tartube.Put("Elsewhere", "Mine.mp4");
        File.Delete(InTalks("One.mp4"));
        await ChangeAsync("Two", v => (v.FilePath, v.Status) = (elsewhere, DownloadStatus.Complete));

        await _tartube.ImportAsync(o => o.RescanFilePaths = rescan);

        var videos = await VideosAsync();
        videos["Two"].Should().BeEquivalentTo(new { FilePath = elsewhere, Status = DownloadStatus.Complete }, "that file is there");
        if (!rescan)
            videos["One"].FilePath.Should().Be(InTalks("One.mp4"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierRelativePaths_ShouldKeepPointingAtTheirFile(bool importStopped)
    {
        // As earlier versions stored it: relative to the download folder, which an import changes at its end
        var first = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(_tartube.DatabasePath)!, "first library")).FullName;
        File.WriteAllText(Path.Combine(first, "Mine.mp4"), "media");
        _tartube.Put("Talks", "One.mp4");
        await AddAsync(
            new Video { Title = "Mine", Url = "https://example.com/mine", FilePath = "Mine.mp4", Status = DownloadStatus.Complete },
            new Video { Title = "Marked", Url = "https://example.com/marked", UnlinkedFilePath = "Mine too.mp4" });
        if (importStopped)
            await AddAsync(new Video { Title = "One", Url = "https://www.youtube.com/watch?v=aBvideo_001", FilePath = Path.Combine("Talks", "One.mp4"), Status = DownloadStatus.Complete });
        var settings = new AppSettings { DownloadFolder = first };
        var service = new Mock<ISettingsService>();
        service.Setup(s => s.LoadSettingsAsync()).ReturnsAsync(settings);
        _tartube.Settings = service.Object;

        await _tartube.ImportAsync();

        settings.DownloadFolder.Should().Be(_tartube.Downloads);
        var videos = await VideosAsync();
        VideoPlayerService.ResolveVideoFilePath(videos["Mine"].FilePath, settings.DownloadFolder).Should().Be(Path.Combine(first, "Mine.mp4"));
        VideoPlayerService.ResolveVideoFilePath(videos["Marked"].UnlinkedFilePath, settings.DownloadFolder).Should().Be(Path.Combine(first, "Mine too.mp4"));
        videos["One"].FilePath.Should().Be(InTalks("One.mp4"), "a full path stays right whatever the download folder is");
    }
}
