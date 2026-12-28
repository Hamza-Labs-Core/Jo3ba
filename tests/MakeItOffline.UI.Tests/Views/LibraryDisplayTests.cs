using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>
/// What the Library's list and gallery show for a video, as chosen in Settings → General: its nickname or the name
/// the site has (SU22), a frame around it, and its marks (LI2). A change reaches a Library that is open at once.
/// </summary>
public class LibraryDisplayTests : AvaloniaTestBase
{
    private static readonly Video Renamed = new()
    {
        Id = 1,
        Title = "My nickname",
        OriginalTitle = "Name on the site",
        Url = "https://example.com/1",
        Status = DownloadStatus.Complete,
        IsNew = true,
        IsWatched = true,
        IsWatchLater = true,
        IsBookmarked = true,
        IsArchived = true,
        LiveStatus = VideoLiveStatus.Live,
        ErrorMessage = "WARNING: something"
    };

    private static readonly Video Plain = new()
    {
        Id = 2,
        Title = "An ordinary video",
        Url = "https://example.com/2",
        Status = DownloadStatus.Complete
    };

    private Window _window = null!;
    private LibraryView _view = null!;
    private LibraryViewModel _viewModel = null!;
    private AppSettings _settings = null!;

    /// <summary>Shows the Library with the two videos, in the list or the gallery, and closes it when done.</summary>
    private void Show(bool gallery, Action check, double width = 1400)
    {
        _settings = new AppSettings();
        _viewModel = new LibraryViewModel(settings: _settings);
        // The first load reads in the background and clears the list
        for (var i = 0; i < 1000 && _viewModel.IsBusy; i++)
        {
            WaitForIdle();
            Thread.Sleep(10);
        }
        _viewModel.IsBusy.Should().BeFalse();
        _viewModel.Videos.Add(Renamed);
        _viewModel.Videos.Add(Plain);
        if (gallery)
            _viewModel.SetGridViewModeCommand.Execute(null);

        _window = RunOnUIThread(() =>
        {
            var window = new Window { Width = width, Height = 900, Content = new LibraryView { DataContext = _viewModel } };
            window.Show();
            return window;
        });
        _view = (LibraryView)_window.Content!;
        try
        {
            WaitForIdle();
            check();
        }
        finally
        {
            RunOnUIThread(() => _window.Close());
        }
    }

    private static IEnumerable<Control> Inside(Control control) => control.GetVisualDescendants().OfType<Control>();

    private static T Named<T>(Control root, string name) where T : Control => Inside(root).OfType<T>().Single(c => c.Name == name);

    private ListBoxItem Row(Video video) =>
        _view.FindControl<ListBox>("VideoListBox")!.ContainerFromItem(video).Should().BeOfType<ListBoxItem>().Subject;

    private Border Card(Video video) => Inside(Row(video)).OfType<Border>().First(b => b.Classes.Contains("Card"));

    /// <summary>The card of a video in the gallery.</summary>
    private Border GalleryCard(Video video) =>
        _view.FindControl<ItemsControl>("GalleryRowsControl")!.GetVisualDescendants().OfType<Border>()
            .First(b => b.Classes.Contains("VaultCard") && ReferenceEquals(b.DataContext, video));

    /// <summary>Everything a video shows in: its card, title and the panels of its marks.</summary>
    private (Border Card, TextBlock Title, List<Control> Marks) Shown(Video video, bool gallery)
    {
        var card = gallery ? GalleryCard(video) : Card(video);
        return (card, Named<TextBlock>(card, gallery ? "GalleryVideoTitle" : "ListVideoTitle"),
            Inside(card).Where(c => c.Classes.Contains("Marks")).ToList());
    }

    private static TextBlock Warning(Border card) => Inside(card).OfType<TextBlock>().Single(t => t.Text == "⚠");

    private static Button Favourite(Border card) =>
        Inside(card).OfType<Button>().Single(b => Equals(ToolTip.GetTip(b), Loc.T("Library.ToggleFavorite2")));

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Title_ShouldBeTheNickname_OrTheNameOnTheSite(bool gallery)
    {
        Show(gallery, () =>
        {
            var renamed = Shown(Renamed, gallery);
            var plain = Shown(Plain, gallery);
            renamed.Title.Text.Should().Be("My nickname");
            plain.Title.Text.Should().Be("An ordinary video", "a video that was not renamed has one name");

            // The tooltip keeps both names, whichever is shown
            ToolTip.GetTip(renamed.Title).Should().Be(Renamed.TitleTooltip);
            ToolTip.GetTip(plain.Title).Should().Be("An ordinary video");

            _settings.ShowNicknames = false;
            WaitForIdle();

            renamed.Title.Text.Should().Be("Name on the site");
            plain.Title.Text.Should().Be("An ordinary video");
            ToolTip.GetTip(renamed.Title).Should().Be(Renamed.TitleTooltip, "the other name stays one hover away");

            _settings.ShowNicknames = true;
            WaitForIdle();

            renamed.Title.Text.Should().Be("My nickname");
        });
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Frames_ShouldFollowTheSetting_WhileASelectedRowStaysMarked(bool gallery)
    {
        Show(gallery, () =>
        {
            var renamed = Shown(Renamed, gallery);
            var plain = Shown(Plain, gallery);
            renamed.Card.BorderThickness.Should().Be(new Thickness(1));
            plain.Card.BorderThickness.Should().Be(new Thickness(1));

            if (!gallery)
                RunOnUIThread(() => _viewModel.SelectedVideo = Renamed);
            WaitForIdle();

            _settings.LibraryShowFrames = false;
            WaitForIdle();

            plain.Card.BorderThickness.Should().Be(new Thickness(0), "a video has no frame");
            if (gallery)
                renamed.Card.BorderThickness.Should().Be(new Thickness(0));
            else
                renamed.Card.BorderThickness.Should().Be(new Thickness(2), "the selected row stays marked");

            _settings.LibraryShowFrames = true;
            WaitForIdle();

            plain.Card.BorderThickness.Should().Be(new Thickness(1));
            renamed.Card.BorderThickness.Should().Be(gallery ? new Thickness(1) : new Thickness(2));
        });
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Marks_ShouldHideAndShowAsOne_WhileTheButtonsStay(bool gallery)
    {
        Show(gallery, () =>
        {
            var renamed = Shown(Renamed, gallery);
            renamed.Marks.Should().NotBeEmpty().And.OnlyContain(m => m.IsVisible);
            Warning(renamed.Card).IsEffectivelyVisible.Should().BeTrue();
            // Only the panel is hidden: each badge keeps its own state
            renamed.Marks.SelectMany(Inside).OfType<Border>().Count(b => b.IsVisible).Should().BeGreaterThanOrEqualTo(3,
                "new, watched and live are on the video");

            _settings.LibraryShowMarks = false;
            WaitForIdle();

            renamed.Marks.Should().OnlyContain(m => !m.IsVisible);
            Warning(renamed.Card).IsEffectivelyVisible.Should().BeFalse();
            renamed.Marks.SelectMany(Inside).OfType<Border>().Any(b => b.IsVisible).Should().BeTrue("the badges themselves are not touched");
            Favourite(renamed.Card).IsVisible.Should().BeTrue("the favourite button stays");
            Named<Button>(renamed.Card, gallery ? "GalleryPlayButton" : "ListRowPlayButton").IsVisible.Should().BeTrue("the play button stays");

            _settings.LibraryShowMarks = true;
            WaitForIdle();

            renamed.Marks.Should().OnlyContain(m => m.IsVisible);
        });
    }

    [AvaloniaFact]
    public void Marks_ShouldWrapInANarrowWindow_InsteadOfBeingCutOff()
    {
        Show(gallery: false, () =>
        {
            var row = Shown(Renamed, gallery: false);
            var info = row.Title.GetVisualAncestors().OfType<StackPanel>().First();
            info.Bounds.Width.Should().BeGreaterThan(0);
            foreach (var mark in row.Marks)
                (mark.TranslatePoint(new Point(mark.Bounds.Width, 0), info)!.Value.X).Should().BeLessThanOrEqualTo(info.Bounds.Width);
        }, width: 1100);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwitchingBetweenListAndGallery_ShouldKeepTheSettings(bool galleryFirst)
    {
        Show(galleryFirst, () =>
        {
            _settings.ShowNicknames = false;
            _settings.LibraryShowFrames = false;
            _settings.LibraryShowMarks = false;
            WaitForIdle();

            RunOnUIThread(() =>
            {
                if (galleryFirst)
                    _viewModel.SetListViewModeCommand.Execute(null);
                else
                    _viewModel.SetGridViewModeCommand.Execute(null);
            });
            WaitForIdle();

            var other = Shown(Renamed, !galleryFirst);
            other.Title.Text.Should().Be("Name on the site");
            other.Card.BorderThickness.Should().Be(new Thickness(0));
            other.Marks.Should().OnlyContain(m => !m.IsVisible);
        });
    }
}
