using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views.Controls;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Views;

/// <summary>
/// Video player view with keyboard shortcuts
/// </summary>
public partial class VideoPlayerView : UserControl
{
    private bool _isDraggingSlider;
    private VideoPlayerViewModel? _subscribedViewModel;

    public VideoPlayerView()
    {
        InitializeComponent();

        // The keys are read from the window the player is in, not from this view: see OnAttachedToVisualTree
        // Where each press lands, on the way down: shows whether a click on the native video reached the player
        AddHandler(PointerPressedEvent, (_, e) => Serilog.Log.Debug("Pointer pressed in the player on {Control} at {Point}",
            e.Source?.GetType().Name, e.GetPosition(this)), RoutingStrategies.Tunnel, handledEventsToo: true);

        // The Slider marks pointer events handled itself, so plain handlers never ran and clicking the bar
        // did not seek. Listen to handled events too: press starts scrubbing, release seeks.
        ProgressSlider.AddHandler(PointerPressedEvent, OnProgressSliderPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        ProgressSlider.AddHandler(PointerReleasedEvent, OnProgressSliderReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        // Alt-Tab or a lost capture mid-drag must not leave the bar frozen
        ProgressSlider.AddHandler(PointerCaptureLostEvent, OnProgressSliderCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
        // Arrow, Page and Home/End keys on the focused bar change its value without a pointer; seek to it
        ProgressSlider.AddHandler(KeyUpEvent, OnProgressSliderKeyUp, RoutingStrategies.Bubble, handledEventsToo: true);

        this.AttachedToLogicalTree += OnLoaded;
        this.DataContextChanged += OnDataContextChanged;
        this.DetachedFromLogicalTree += OnDetached;
    }

    private TopLevel? _keyWindow;

    /// <summary>
    /// The player's keys are read on the way down from its window, so they work wherever the keyboard focus is in it.
    /// Read from this view, they reached the player only while the focus was inside it, and on macOS the focus went
    /// back to the window itself now and then after a click on the video or a change of fullscreen: Space, F or Esc
    /// then did nothing (seen with the real keys in the video-clicks job of the pull request checks). The view is
    /// always alone in its window (the player window, or the screen tour's host).
    /// </summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _keyWindow?.RemoveHandler(KeyDownEvent, OnKeyDown);
        _keyWindow = TopLevel.GetTopLevel(this);
        _keyWindow?.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _keyWindow?.RemoveHandler(KeyDownEvent, OnKeyDown);
        _keyWindow = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLoaded(object? sender, LogicalTreeAttachmentEventArgs e)
    {
        AttachViewModel();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        AttachViewModel();
    }

    private void OnDetached(object? sender, LogicalTreeAttachmentEventArgs e)
    {
        UnsubscribeViewModel();
    }

    private void AttachViewModel()
    {
        if (DataContext is not VideoPlayerViewModel viewModel)
        {
            UnsubscribeViewModel();
            return;
        }

        if (!ReferenceEquals(_subscribedViewModel, viewModel))
        {
            UnsubscribeViewModel();
            _subscribedViewModel = viewModel;
            _subscribedViewModel.CloseRequested += OnCloseRequested;
            _subscribedViewModel.FullscreenRequested += OnFullscreenRequested;
        }

        var videoView = this.FindControl<VideoView>("VideoView");
        if (videoView != null && viewModel.PlayerService != null)
        {
            var mediaPlayer = viewModel.PlayerService.GetNativePlayer() as MediaPlayer;
            if (mediaPlayer != null && !ReferenceEquals(videoView.MediaPlayer, mediaPlayer))
            {
                videoView.MediaPlayer = mediaPlayer;
            }
        }
    }

    private void UnsubscribeViewModel()
    {
        if (_subscribedViewModel != null)
        {
            _subscribedViewModel.CloseRequested -= OnCloseRequested;
            _subscribedViewModel.FullscreenRequested -= OnFullscreenRequested;
            _subscribedViewModel = null;
        }
    }

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.Close();
        }
    }

    private WindowState _stateBeforeFullscreen = WindowState.Normal;

    /// <summary>Fullscreen is a window state: the embedded video surface cannot go fullscreen by itself.</summary>
    private void OnFullscreenRequested(object? sender, bool fullscreen)
    {
        if (TopLevel.GetTopLevel(this) is not Window window)
            return;
        if (fullscreen)
        {
            _stateBeforeFullscreen = window.WindowState == WindowState.FullScreen ? WindowState.Normal : window.WindowState;
            window.WindowState = WindowState.FullScreen;
        }
        else
        {
            window.WindowState = _stateBeforeFullscreen;
        }
    }

    private async void OnVideoAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not VideoPlayerViewModel viewModel || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;

        // The keys are read on the way down to the focused control: keep the focus inside the player so Space,
        // arrows and F still work after a click on the video took it from a button or the window
        Focus(NavigationMethod.Pointer);
        TakeKeysBackFromTheVideo();

        // The view model pairs the clicks itself, with the double-click time of the system, not with the click
        // count of the event: the count goes on rising for a third click, and the wait must match the pairing
        if (TopLevel.GetTopLevel(this)?.PlatformSettings is { } platform)
            viewModel.DoubleClickTime = platform.GetDoubleTapTime(e.Pointer.Type);

        try
        {
            await viewModel.VideoAreaClickedAsync(TimeSpan.FromMilliseconds(e.Timestamp));
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not handle a click on the video");
        }
    }

    /// <summary>
    /// On macOS a click on the video makes VLC's view the window's first responder, which gets every key after it and
    /// drops them: give the keys back to the player window's own view (see <see cref="MacKeyboardResponder"/>).
    /// </summary>
    private void TakeKeysBackFromTheVideo()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        try
        {
            var holder = MacKeyboardResponder.TakeKeysBack(TopLevel.GetTopLevel(this)?.TryGetPlatformHandle(),
                MacKeyboardResponder.ObjectiveC.Instance);
            if (holder != null)
                Serilog.Log.Debug("Took the keys back from {Responder} after a click on the video", holder);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not give the keys back to the player after a click on the video");
        }
    }

    public void DetachPlayer()
    {
        UnsubscribeViewModel();
        // NativeControlHost can destroy its handle after the window has closed.
        VideoView.MediaPlayer = null;
    }

    private MenuFlyout? _openMenu;

    private void OpenPlayerMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not VideoPlayerViewModel vm)
            return;

        // The presenter takes its items when shown. Build the current choices before opening it.
        var menu = new MenuFlyout
        {
            Placement = PlacementMode.Top,
            FlyoutPresenterTheme = (ControlTheme)Resources["TrackMenu"]!
        };
        if (button == SpeedButton)
        {
            foreach (var speed in VideoPlayerViewModel.Speeds)
                AddChoice(VideoPlayerViewModel.FormatSpeed(speed), vm.PlaybackSpeed == speed, () => vm.SetSpeedCommand.Execute(speed));
        }
        else
        {
            var audio = button == AudioButton;
            var tracks = audio ? vm.AvailableAudioTracks : vm.AvailableSubtitleTracks;
            var selected = audio ? vm.SelectedAudioTrack : vm.SelectedSubtitleTrack;
            for (var i = 0; i < tracks.Count; i++)
            {
                var index = i;
                AddChoice(tracks[i], i == selected, () =>
                {
                    if (audio)
                        vm.SelectedAudioTrack = index;
                    else
                        vm.SelectedSubtitleTrack = index;
                });
            }
        }

        _openMenu = menu;
        FlyoutBase.SetAttachedFlyout(button, menu);
        FlyoutBase.ShowAttachedFlyout(button);

        void AddChoice(string name, bool selected, Action choose)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, IsChecked = selected };
            item.Click += (_, _) => choose();
            menu.Items.Add(item);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not VideoPlayerViewModel viewModel)
            return;
        if (_openMenu?.IsOpen == true)
            return;
        // Leave typing, drop-downs and shortcuts with modifiers (Alt+F, Ctrl+Left...) to the focused control
        if (e.KeyModifiers != KeyModifiers.None || e.Source is TextBox or ComboBox ||
            (e.Source is Slider && e.Key is Key.Left or Key.Right or Key.Up or Key.Down))
            return;
        // A focused control of the window outside the player, such as a title bar button, keeps its own keys
        if (e.Source is InputElement { Focusable: true } outside && outside is not TopLevel && outside != this &&
            !this.IsVisualAncestorOf(outside))
            return;

        var handled = true;

        switch (e.Key)
        {
            case Key.Space:
                viewModel.TogglePlayPauseCommand.Execute(null);
                break;

            case Key.Left:
                viewModel.SeekBackward10Command.Execute(null);
                break;

            case Key.Right:
                viewModel.SeekForward10Command.Execute(null);
                break;

            case Key.Up:
                viewModel.Volume = Math.Clamp(viewModel.Volume + 0.05, 0, 1);
                break;

            case Key.Down:
                viewModel.Volume = Math.Clamp(viewModel.Volume - 0.05, 0, 1);
                break;

            case Key.C when viewModel.HasSubtitleChoice:
                viewModel.CaptionsEnabled = !viewModel.CaptionsEnabled;
                break;

            case Key.M:
                viewModel.ToggleMuteCommand.Execute(null);
                break;

            case Key.F:
                viewModel.ToggleFullscreenCommand.Execute(null);
                break;

            case Key.N:
                if (viewModel.PlayNextCommand.CanExecute(null))
                    viewModel.PlayNextCommand.Execute(null);
                break;

            case Key.P:
                if (viewModel.PlayPreviousCommand.CanExecute(null))
                    viewModel.PlayPreviousCommand.Execute(null);
                break;

            case Key.S:
                viewModel.ToggleShuffleCommand.Execute(null);
                break;

            case Key.R:
                viewModel.CycleRepeatModeCommand.Execute(null);
                break;

            case Key.Escape:
                if (viewModel.IsFullscreen)
                {
                    viewModel.ToggleFullscreenCommand.Execute(null);
                }
                else
                {
                    handled = false;
                }
                break;

            case Key.D0:
            case Key.NumPad0:
                SeekToPercent(viewModel, 0);
                break;

            case Key.D1:
            case Key.NumPad1:
                SeekToPercent(viewModel, 10);
                break;

            case Key.D2:
            case Key.NumPad2:
                SeekToPercent(viewModel, 20);
                break;

            case Key.D3:
            case Key.NumPad3:
                SeekToPercent(viewModel, 30);
                break;

            case Key.D4:
            case Key.NumPad4:
                SeekToPercent(viewModel, 40);
                break;

            case Key.D5:
            case Key.NumPad5:
                SeekToPercent(viewModel, 50);
                break;

            case Key.D6:
            case Key.NumPad6:
                SeekToPercent(viewModel, 60);
                break;

            case Key.D7:
            case Key.NumPad7:
                SeekToPercent(viewModel, 70);
                break;

            case Key.D8:
            case Key.NumPad8:
                SeekToPercent(viewModel, 80);
                break;

            case Key.D9:
            case Key.NumPad9:
                SeekToPercent(viewModel, 90);
                break;

            default:
                handled = false;
                break;
        }

        if (handled)
        {
            Serilog.Log.Debug("Player key {Key} on {Control}", e.Key, e.Source?.GetType().Name);
            e.Handled = true;
        }
    }

    private void SeekToPercent(VideoPlayerViewModel viewModel, double percent)
    {
        var position = (percent / 100.0) * viewModel.Duration;
        viewModel.SeekToPositionCommand.Execute(position);
    }

    private void OnProgressSliderKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End &&
            DataContext is VideoPlayerViewModel viewModel)
        {
            viewModel.SeekToPositionCommand.Execute(ProgressSlider.Value);
        }
    }

    private void OnProgressSliderCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isDraggingSlider)
            return;
        _isDraggingSlider = false;
        if (DataContext is VideoPlayerViewModel viewModel)
            viewModel.IsScrubbing = false;
    }

    private void OnProgressSliderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ProgressSlider).Properties.IsLeftButtonPressed)
            return;
        _isDraggingSlider = true;
        if (DataContext is VideoPlayerViewModel viewModel)
            viewModel.IsScrubbing = true;
    }

    private void OnProgressSliderReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingSlider)
            return;
        _isDraggingSlider = false;

        if (DataContext is VideoPlayerViewModel viewModel)
        {
            viewModel.IsScrubbing = false;
            viewModel.SeekToPositionCommand.Execute(ProgressSlider.Value);
        }
    }
}
