using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace MakeItOffline.UI.Tests.Views;

public class PlayerTrackControlTests
{
    [AvaloniaTheory]
    [InlineData(1000, 1)]
    [InlineData(785, 1.5)]
    [InlineData(480, 2)]
    public void PlayerMenus_OpenAboveTheControlsAndFollowTrackSelection(int width, double scale)
    {
        var player = Substitute.For<IVideoPlayerService>();
        using var vm = new VideoPlayerViewModel(player, Substitute.For<IWatchHistoryRepository>(),
            NullLogger<VideoPlayerViewModel>.Instance);
        var view = new VideoPlayerView { DataContext = vm };
        var window = new Window
        {
            Width = width * scale,
            Height = 600 * scale,
            Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(scale, scale), Child = view }
        };
        try
        {
            window.Show();
            var audio = view.FindControl<Button>("AudioButton")!;
            var cc = view.FindControl<Button>("CaptionsButton")!;
            var speed = view.FindControl<Button>("SpeedButton")!;
            vm.PositionText = "01:13:20";
            vm.DurationText = "01:35:44";
            player.AudioTracks.Returns(["English"]);
            player.SubtitleTracks.Returns(["Off"]);
            player.SelectedAudioTrack = 0;
            player.SelectedSubtitleTrack = 0;
            Refresh();
            ToolTip.GetTip(audio).Should().Be("Audio · English");
            audio.IsEnabled.Should().BeFalse();
            cc.IsEnabled.Should().BeFalse();

            player.AudioTracks.Returns(["Arabic · Main", "English (GB) · Dub", .. Enumerable.Range(3, 20).Select(i => $"Language {i}")]);
            player.SubtitleTracks.Returns(["Off", "English"]);
            Refresh();
            ToolTip.GetTip(audio).Should().Be("Audio · Arabic · Main");
            audio.IsEnabled.Should().BeTrue();
            var controls = view.GetVisualDescendants().OfType<Control>()
                .Where(c => (c is Button or Slider or CheckBox) && c.IsEffectivelyVisible &&
                    c.FindAncestorOfType<Slider>() == null).ToArray();
            var bounds = controls.Select(c => new Rect(c.TranslatePoint(default, view)!.Value, c.Bounds.Size)).ToArray();
            for (var i = 0; i < bounds.Length; i++)
            {
                bounds[i].Left.Should().BeGreaterThanOrEqualTo(-1);
                bounds[i].Right.Should().BeLessThanOrEqualTo(view.Bounds.Width + 1);
                bounds.Skip(i + 1).Should().NotContain(r => r.Intersects(bounds[i]));
            }
            Select(speed, 6, 3);
            player.PlaybackSpeed.Should().Be(1.25);
            Select(audio, 22, 21);
            player.SelectedAudioTrack.Should().Be(21);
            Select(audio, 22, 1);
            player.SelectedAudioTrack.Should().Be(1);
            cc.IsEnabled.Should().BeTrue();
            Select(cc, 2, 1);
            player.SelectedSubtitleTrack.Should().Be(1);
            ToolTip.GetTip(cc).Should().Be("Closed captions (C) · English");
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, Source = view });
            ToolTip.GetTip(cc).Should().Be("Closed captions (C) · Off");
            player.SelectedSubtitleTrack.Should().Be(0);
            player.SelectedAudioTrack.Should().Be(1);
        }
        finally
        {
            window.Close();
        }

        void Select(Button button, int count, int index)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var flyout = (MenuFlyout)FlyoutBase.GetAttachedFlyout(button)!;
            flyout.Placement.Should().Be(PlacementMode.Top);
            Dispatcher.UIThread.RunJobs();
            flyout.IsOpen.Should().BeTrue();
            var popup = (Control)((IPopupHostProvider)flyout).PopupHost!;
            popup.UpdateLayout();
            var items = popup.GetVisualDescendants().OfType<MenuItem>().ToArray();
            items.Should().HaveCount(count);
            items.Count(i => i.IsChecked).Should().Be(1);
            if (count == 22)
            {
                var scroll = items[0].GetVisualAncestors().OfType<ScrollViewer>().First();
                scroll.Viewport.Height.Should().BePositive().And.BeLessThan(scroll.Extent.Height);
                items[index].BringIntoView();
                popup.UpdateLayout();
                if (index == count - 1)
                    scroll.Offset.Y.Should().BePositive();
            }
            items[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
        }

        void Refresh()
        {
            player.TracksChanged += Raise.Event<EventHandler>(player, EventArgs.Empty);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}
