using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
    [AvaloniaFact]
    public void AudioAndCaptions_StayInSyncWhenCompanionTracksArrive()
    {
        var player = Substitute.For<IVideoPlayerService>();
        using var vm = new VideoPlayerViewModel(player, Substitute.For<IWatchHistoryRepository>(),
            NullLogger<VideoPlayerViewModel>.Instance);
        var view = new VideoPlayerView { DataContext = vm };
        var window = new Window { Width = 1000, Height = 600, Content = view };
        try
        {
            window.Show();
            var combos = view.GetVisualDescendants().OfType<ComboBox>().ToArray();
            var audio = combos.Single(b => AutomationProperties.GetName(b) == "Audio track");
            var subtitles = combos.Single(b => AutomationProperties.GetName(b) == "Subtitle track");
            var cc = view.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Content as string == "CC");
            player.AudioTracks.Returns(["English"]);
            player.SubtitleTracks.Returns(["Off"]);
            player.SelectedAudioTrack = 0;
            player.SelectedSubtitleTrack = 0;
            Refresh();
            audio.SelectedItem.Should().Be("English");
            audio.IsEnabled.Should().BeFalse();
            cc.IsEnabled.Should().BeFalse();

            player.AudioTracks.Returns(["Arabic · Main", "English (GB) · Dub"]);
            player.SubtitleTracks.Returns(["Off", "English"]);
            Refresh();
            audio.SelectedItem.Should().Be("Arabic · Main");
            audio.IsEnabled.Should().BeTrue();
            audio.SelectedIndex = 1;
            player.SelectedAudioTrack.Should().Be(1);
            cc.IsEnabled.Should().BeTrue();
            cc.IsChecked = true;
            player.SelectedSubtitleTrack.Should().Be(1);
            subtitles.SelectedItem.Should().Be("English");
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, Source = view });
            cc.IsChecked.Should().BeFalse();
            subtitles.SelectedItem.Should().Be("Off");
            player.SelectedSubtitleTrack.Should().Be(0);
            player.SelectedAudioTrack.Should().Be(1);
        }
        finally
        {
            window.Close();
        }

        void Refresh()
        {
            player.TracksChanged += Raise.Event<EventHandler>(player, EventArgs.Empty);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}
