using System;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services.Import;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// Tartube's favourite, bookmark, waiting (watch later), archive and new marks, mapped onto a video.
/// </summary>
public sealed class TartubeDataMapperTests
{
    private static readonly DateTime ImportTime = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private static TartubeMediaObject Source(Action<TartubeMediaObject>? flags = null)
    {
        var source = new TartubeMediaObject
        {
            Type = "video",
            DbId = 7,
            Name = "A video",
            Source = "https://www.youtube.com/watch?v=abcdefghijk"
        };
        flags?.Invoke(source);
        return source;
    }

    private static Video Target() => new() { Url = "https://www.youtube.com/watch?v=abcdefghijk", Title = "A video" };

    [Theory]
    [InlineData(null, null, false, false)]
    [InlineData(true, null, false, true)]
    [InlineData(null, true, true, true)]
    [InlineData(true, true, true, true)]
    public void LibraryItems_ShouldKeepTartubesCheckAndDownloadSwitches(bool? simulate, bool? disabled, bool dontCheck, bool dontDownload)
    {
        TartubeMediaObject Container(string type) => new()
        {
            Type = type,
            DbId = 9,
            Name = "A " + type,
            Source = "https://www.youtube.com/@switches",
            AutoDownload = true,
            DlSimFlag = simulate,
            DownloadDisabled = disabled
        };
        var mapper = new TartubeDataMapper();

        var channel = mapper.MapChannel(Container("channel"));
        var playlist = mapper.MapPlaylist(Container("playlist"));
        var video = mapper.MapVideo(Container("video"), null);
        var folder = TartubeFolderTree.Build(new() { ["9"] = Container("folder") }).Folders.Single();

        video.Should().BeEquivalentTo(new { DontCheck = dontCheck, DontDownload = dontDownload, AlwaysSimulate = simulate == true });
        folder.Should().BeEquivalentTo(new { DontCheck = dontCheck, DontDownload = dontDownload, AlwaysSimulate = simulate == true });

        channel.Should().BeEquivalentTo(new { DontCheck = dontCheck, DontDownload = dontDownload, AlwaysSimulate = simulate == true, IsSubscribed = true });
        playlist.Should().BeEquivalentTo(new { DontCheck = dontCheck, DontDownload = dontDownload, AlwaysSimulate = simulate == true, IsSubscribed = true });
    }

    [Fact]
    public void DontAddVideosToTheDatabase_ShouldBeKept()
    {
        TartubeMediaObject Container(string type) => System.Text.Json.JsonSerializer.Deserialize<TartubeMediaObject>(
            $$"""{"type":"{{type}}","dbid":9,"name":"A","source":"https://www.youtube.com/@a","dl_no_db_flag":true}""")!;
        var mapper = new TartubeDataMapper();

        mapper.MapChannel(Container("channel")).DontAddVideos.Should().BeTrue();
        mapper.MapPlaylist(Container("playlist")).DontAddVideos.Should().BeTrue();
        TartubeFolderTree.Build(new() { ["9"] = Container("folder") }).Folders.Single().DontAddVideos.Should().BeTrue();
    }

    [Fact]
    public void EachFlag_ShouldMapToItsColumnWithTheImportTime()
    {
        var video = Target();
        var source = Source(s =>
        {
            s.FavFlag = true;
            s.BookmarkFlag = true;
            s.WaitingFlag = true;
            s.ArchiveFlag = true;
            s.NewFlag = true;
        });

        var kept = TartubeDataMapper.ApplyUserMarks(video, source, ImportTime, includeNew: true);

        kept.Should().Be(ImportedMarks.Favorite | ImportedMarks.Bookmark | ImportedMarks.WatchLater | ImportedMarks.Archived | ImportedMarks.New);
        video.IsFavorite.Should().BeTrue();
        video.FavoriteChangedAt.Should().Be(ImportTime);
        video.IsBookmarked.Should().BeTrue();
        video.BookmarkedAt.Should().Be(ImportTime);
        video.IsWatchLater.Should().BeTrue();
        video.WatchLaterSince.Should().Be(ImportTime);
        video.IsArchived.Should().BeTrue();
        video.ArchivedAt.Should().Be(ImportTime);
        video.IsNew.Should().BeTrue();
        video.NewSince.Should().Be(ImportTime);
    }

    [Fact]
    public void MissingFlags_ShouldGiveNoMarks()
    {
        var video = Target();

        var kept = TartubeDataMapper.ApplyUserMarks(video, Source(s => s.FavFlag = false), ImportTime, includeNew: true);

        kept.Should().Be(ImportedMarks.None);
        video.IsFavorite.Should().BeFalse();
        video.IsBookmarked.Should().BeFalse();
        video.IsWatchLater.Should().BeFalse();
        video.IsArchived.Should().BeFalse();
        video.IsNew.Should().BeFalse();
        video.FavoriteChangedAt.Should().BeNull();
    }

    [Fact]
    public void ApplyUserMarks_ShouldOnlyTurnMarksOn()
    {
        var earlier = ImportTime.AddDays(-10);
        var video = Target();
        video.IsBookmarked = true;
        video.BookmarkedAt = earlier;
        video.IsFavorite = true;
        video.FavoriteChangedAt = earlier;

        var kept = TartubeDataMapper.ApplyUserMarks(video, Source(s => s.BookmarkFlag = true), ImportTime, includeNew: true);

        kept.Should().Be(ImportedMarks.Bookmark);
        video.BookmarkedAt.Should().Be(earlier, "a mark already on keeps its time");
        video.IsFavorite.Should().BeTrue("a mark the export does not carry is never turned off");
    }

    [Fact]
    public void New_ShouldBeLeftOutWhenAsked()
    {
        var video = Target();

        var kept = TartubeDataMapper.ApplyUserMarks(video, Source(s => s.NewFlag = true), ImportTime, includeNew: false);

        kept.Should().Be(ImportedMarks.None);
        video.IsNew.Should().BeFalse();
    }

    [Fact]
    public void MapVideo_ShouldNotSetMarksByItself()
    {
        var video = new TartubeDataMapper().MapVideo(Source(s => { s.FavFlag = true; s.WaitingFlag = true; }), null);

        video.IsFavorite.Should().BeFalse();
        video.IsWatchLater.Should().BeFalse();
    }

    [Fact]
    public void WaitingVideo_ShouldGetTheSameStatusAsAnyOtherVideo()
    {
        var mapper = new TartubeDataMapper();

        var waiting = mapper.MapVideo(Source(s => s.WaitingFlag = true), null);
        var plain = mapper.MapVideo(Source(), null);

        waiting.Status.Should().Be(plain.Status, "waiting means watch later in Tartube, not download");
        waiting.ErrorMessage.Should().Be(plain.ErrorMessage);
    }

    [Fact]
    public void Summary_ShouldListEachMark()
    {
        var stats = new ImportStatistics { MarkedFavorites = 1, MarkedBookmarks = 2, MarkedWatchLater = 3, MarkedArchived = 4, MarkedNew = 5 };

        stats.MarkedVideosSummary.Should().Be("1 favourite, 2 bookmarks, 3 watch later, 4 archived, 5 new");
        stats.TotalMarked.Should().Be(15);
        new ImportStatistics().MarkedVideosSummary.Should().Be("none");
    }
}
