using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>The gallery is cut into rows so a virtualizing list only makes the rows on screen (LI3).</summary>
public sealed class GalleryRowsTests
{
    private static Video Make(int i) => new() { Id = i, Url = $"https://www.youtube.com/watch?v=gallery{i:D4}", Title = $"Video {i}" };

    private static ObservableCollection<Video> Videos(int count) => new(Enumerable.Range(1, count).Select(Make));

    [Theory]
    [InlineData(1000, 234, 12, 4)]
    [InlineData(234, 234, 12, 1)]
    [InlineData(480, 234, 12, 2)]
    [InlineData(100, 234, 12, 1)]
    [InlineData(0, 234, 12, 1)]
    [InlineData(double.NaN, 234, 12, 1)]
    public void Columns_ShouldBeHowManyCardsFit(double width, double card, double gap, int columns)
    {
        GalleryRows.ColumnsFor(width, card, gap).Should().Be(columns);
    }

    [Fact]
    public void Rows_ShouldHoldTheVideosInOrder_TheLastOneShort()
    {
        using var rows = new GalleryRows(Videos(10)) { Columns = 4 };

        rows.Rows.Select(r => r.Videos.Count).Should().Equal(4, 4, 2);
        rows.Rows.SelectMany(r => r.Videos).Select(v => v.Id).Should().Equal(Enumerable.Range(1, 10));
    }

    [Fact]
    public void VideosAddedAtTheEnd_ShouldFillTheLastRow_ThenAddRows_WithoutCuttingAgain()
    {
        var videos = Videos(10);
        using var rows = new GalleryRows(videos) { Columns = 4 };
        var first = rows.Rows[0];
        var resets = 0;
        rows.Rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
                resets++;
        };

        for (var i = 11; i <= 17; i++)
            videos.Add(Make(i));

        rows.Rows.Select(r => r.Videos.Count).Should().Equal(4, 4, 4, 4, 1);
        rows.Rows[0].Should().BeSameAs(first, "rows already shown keep their controls");
        resets.Should().Be(0);
    }

    [Fact]
    public void AnotherWidth_ShouldCutTheRowsAgain()
    {
        using var rows = new GalleryRows(Videos(9)) { Columns = 3 };

        rows.Columns = 2;

        rows.Rows.Select(r => r.Videos.Count).Should().Equal(2, 2, 2, 2, 1);
    }

    [Fact]
    public void AVideoReplaced_ShouldChangeOnlyItsRow()
    {
        var videos = Videos(6);
        using var rows = new GalleryRows(videos) { Columns = 3 };
        var first = rows.Rows[0];

        videos[4] = Make(99);

        rows.Rows[0].Should().BeSameAs(first);
        rows.Rows[1].Videos.Select(v => v.Id).Should().Equal(4, 99, 6);
    }

    [Fact]
    public void AVideoRemoved_OrTheListCleared_ShouldCutTheRowsAgain()
    {
        var videos = Videos(7);
        using var rows = new GalleryRows(videos) { Columns = 3 };

        videos.RemoveAt(0);
        rows.Rows.SelectMany(r => r.Videos).Select(v => v.Id).Should().Equal(2, 3, 4, 5, 6, 7);
        rows.Rows.Select(r => r.Videos.Count).Should().Equal(3, 3);

        videos.Clear();
        rows.Rows.Should().BeEmpty();
    }

    [Fact]
    public void Disposed_ShouldStopFollowingTheVideos()
    {
        var videos = Videos(3);
        var rows = new GalleryRows(videos) { Columns = 3 };

        rows.Dispose();
        videos.Add(Make(4));

        rows.Rows.Should().ContainSingle();
    }

    [Fact]
    public void ManyVideos_ShouldMakeOneRowPerColumnsVideos()
    {
        using var rows = new GalleryRows(Videos(100_000)) { Columns = 5 };

        rows.Rows.Should().HaveCount(20_000);
    }
}
