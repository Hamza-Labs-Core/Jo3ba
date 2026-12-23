using System;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Interface for video playback functionality
/// </summary>
public interface IVideoPlayerService : IDisposable
{
    /// <summary>
    /// Current playback state
    /// </summary>
    PlayerState State { get; }

    /// <summary>
    /// Current playback position in seconds
    /// </summary>
    double Position { get; }

    /// <summary>
    /// Total duration of the current media in seconds
    /// </summary>
    double Duration { get; }

    /// <summary>
    /// Current volume (0.0 to 1.0)
    /// </summary>
    double Volume { get; set; }

    /// <summary>
    /// Whether audio is muted
    /// </summary>
    bool IsMuted { get; set; }

    /// <summary>
    /// Playback speed (0.5 = half speed, 1.0 = normal, 2.0 = double speed)
    /// </summary>
    double PlaybackSpeed { get; set; }

    /// <summary>
    /// Whether the player is currently in fullscreen mode
    /// </summary>
    bool IsFullscreen { get; set; }

    /// <summary>
    /// Available audio tracks, excluding VLC's synthetic disable entry.
    /// </summary>
    string[] AudioTracks { get; }

    /// <summary>
    /// Get available subtitle tracks
    /// </summary>
    string[] SubtitleTracks { get; }

    /// <summary>
    /// Selected audio track index (-1 = default)
    /// </summary>
    int SelectedAudioTrack { get; set; }

    /// <summary>
    /// Selected subtitle track index (0 = Off, positive values select captions).
    /// </summary>
    int SelectedSubtitleTrack { get; set; }

    /// <summary>
    /// Gets whether LibVLC is available and the player is ready to use
    /// </summary>
    bool IsLibVLCAvailable { get; }

    /// <summary>
    /// Gets the initialization error message with platform-specific install instructions
    /// Returns null if LibVLC initialized successfully
    /// </summary>
    string? GetInitializationError();

    /// <summary>
    /// Fires when the playback state changes
    /// </summary>
    event EventHandler<PlayerStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Fires when the playback position changes (throttled to ~500ms)
    /// </summary>
    event EventHandler<PositionChangedEventArgs>? PositionChanged;

    /// <summary>
    /// Fires when an error occurs
    /// </summary>
    event EventHandler<PlayerErrorEventArgs>? ErrorOccurred;

    /// <summary>
    /// Fires when media has been loaded and metadata is available
    /// </summary>
    event EventHandler<MediaLoadedEventArgs>? MediaLoaded;

    /// <summary>
    /// Fires when playback reaches the end
    /// </summary>
    event EventHandler? EndReached;

    /// <summary>
    /// Raised when audio or subtitle tracks appear (they become known only after playback starts).
    /// </summary>
    event EventHandler? TracksChanged;

    /// <summary>
    /// The files the library recorded for the next video to load because they have a name or folder of their own: its
    /// subtitles are offered and its info file gives the spoken language. Read by <see cref="LoadMedia"/>.
    /// </summary>
    System.Collections.Generic.IReadOnlyList<string> SeparateFiles { get => []; set { } }

    /// <summary>
    /// Load and prepare a video file for playback
    /// </summary>
    /// <param name="filePath">Path to the video file</param>
    void LoadMedia(string filePath);

    /// <summary>Load a web stream to play while its video downloads ("Download and watch").</summary>
    void LoadStream(System.Uri streamUrl) => throw new System.NotSupportedException("This player cannot play streams.");

    /// <summary>
    /// Start or resume playback
    /// </summary>
    void Play();

    /// <summary>
    /// Pause playback
    /// </summary>
    void Pause();

    /// <summary>
    /// Stop playback and reset position
    /// </summary>
    void Stop();

    /// <summary>
    /// Seek to a specific position in seconds
    /// </summary>
    /// <param name="positionSeconds">Position to seek to</param>
    void Seek(double positionSeconds);

    /// <summary>
    /// Seek relative to current position
    /// </summary>
    /// <param name="deltaSeconds">Seconds to skip (positive = forward, negative = backward)</param>
    void SeekRelative(double deltaSeconds);

    /// <summary>
    /// Toggle play/pause
    /// </summary>
    void TogglePlayPause();

    /// <summary>
    /// Toggle mute
    /// </summary>
    void ToggleMute();

    /// <summary>
    /// Toggle fullscreen
    /// </summary>
    void ToggleFullscreen();

    /// <summary>
    /// Get the native player object for UI integration (LibVLC MediaPlayer)
    /// </summary>
    object? GetNativePlayer();
}

/// <summary>
/// Player states
/// </summary>
public enum PlayerState
{
    Idle,
    Loading,
    Playing,
    Paused,
    Stopped,
    Error
}

/// <summary>
/// Event args for state changes
/// </summary>
public class PlayerStateChangedEventArgs : EventArgs
{
    public PlayerState OldState { get; init; }
    public PlayerState NewState { get; init; }
}

/// <summary>
/// Event args for position changes
/// </summary>
public class PositionChangedEventArgs : EventArgs
{
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public double PercentComplete { get; init; }
}

/// <summary>
/// Event args for player errors
/// </summary>
public class PlayerErrorEventArgs : EventArgs
{
    public required string Message { get; init; }
    public Exception? Exception { get; init; }
}

/// <summary>
/// Event args for media loaded
/// </summary>
public class MediaLoadedEventArgs : EventArgs
{
    public double DurationSeconds { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string? Title { get; init; }
}
