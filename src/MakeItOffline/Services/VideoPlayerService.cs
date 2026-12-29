using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Video player service implementation using LibVLC
/// Provides video playback functionality with hardware acceleration support
/// </summary>
public class VideoPlayerService : IVideoPlayerService
{
    /// <summary>
    /// Extra LibVLC options, separated by spaces, added to the app's own. Unset in normal use; tests on machines
    /// without a sound card or video acceleration set it, for example to software decoding and output.
    /// </summary>
    public const string ExtraOptionsVariable = "MAKEITOFFLINE_VLC_OPTIONS";

    internal static IReadOnlyList<string> ParseExtraOptions(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static readonly object SharedLibVlcLock = new();
    private static LibVLC? _sharedLibVLC;
    private static string? _sharedInitializationError;
    private static readonly object WarmUpLock = new();
    private static Task? _warmUp;

    private readonly ILoggerService? _logger;
    private LibVLC? _libVLC;
    private MediaPlayer? _mediaPlayer;
    private Media? _currentMedia;
    private PlayerState _state = PlayerState.Idle;
    private volatile bool _isDisposed;
    private long _lastReportedTimeMs = -1;

    /// <summary>
    /// The length LibVLC last reported through LengthChanged. Time events use it instead of asking the player: a LibVLC
    /// call from its own event thread deadlocks with a Stop on another thread, which waits for that event thread.
    /// </summary>
    private long _eventLengthMs;
    private DateTime _lastPositionReport = DateTime.MinValue;
    private double? _pendingSeekSeconds;
    private string? _currentPath;
    private volatile bool _isStream;
    private CancellationTokenSource? _loadWatchdog;

    /// <summary>A file that has not started playing after this long is reported as unplayable.</summary>
    internal static TimeSpan LoadTimeout { get; set; } = TimeSpan.FromSeconds(20);
    private bool _libVLCAvailable;
    private string? _initializationError;

    /// <summary>
    /// Resolves a stored video file path against the configured download folder when relative.
    /// Returns null when the input path is null or whitespace.
    /// </summary>
    public static string? ResolveVideoFilePath(string? filePath, string? downloadFolder)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        if (Path.IsPathRooted(filePath))
            return filePath;

        if (!string.IsNullOrWhiteSpace(downloadFolder))
            return Path.Combine(downloadFolder, filePath);

        return filePath;
    }

    /// <summary>
    /// The file to play: the recorded one, or when that is gone the one file next to it with the same name and another
    /// media extension, such as one converted in another program (as Tartube does). Null when there is neither.
    /// </summary>
    internal static string? FindPlayableFile(string? filePath, string? downloadFolder, Func<string, bool>? fileExists = null,
        Func<string, IReadOnlyList<string>?>? listFolder = null)
    {
        if (ResolveVideoFilePath(filePath, downloadFolder) is not { } path)
            return null;
        return (fileExists ?? File.Exists)(path)
            ? path
            : MissingVideoDetector.FindRenamedFile(path, null, listFolder ?? MissingVideoDetector.ListFolder);
    }

    public PlayerState State
    {
        get => _state;
        private set
        {
            var oldState = _state;
            _state = value;
            if (oldState != value)
            {
                _logger?.LogDebug("Player state changed: {OldState} -> {NewState}", oldState, value);
                StateChanged?.Invoke(this, new PlayerStateChangedEventArgs
                {
                    OldState = oldState,
                    NewState = value
                });
            }
        }
    }

    public double Position => SafeGet(() => Math.Max(0, _mediaPlayer?.Time ?? 0) / 1000.0);

    public double Duration => SafeGet(() => Math.Max(0, _mediaPlayer?.Length ?? 0) / 1000.0);

    private double SafeGet(Func<double> read)
    {
        if (_isDisposed)
            return 0;
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or NullReferenceException)
        {
            return 0;
        }
    }

    public double Volume
    {
        get => _mediaPlayer?.Volume / 100.0 ?? 0.5;
        set
        {
            if (_mediaPlayer != null)
            {
                _mediaPlayer.Volume = (int)Math.Clamp(value * 100, 0, 100);
                _logger?.LogDebug("Volume set to {Volume}%", _mediaPlayer.Volume);
            }
        }
    }

    public bool IsMuted
    {
        get => _mediaPlayer?.Mute ?? false;
        set
        {
            if (_mediaPlayer != null)
            {
                _mediaPlayer.Mute = value;
                _logger?.LogDebug("Mute set to {IsMuted}", value);
            }
        }
    }

    public double PlaybackSpeed
    {
        get => _mediaPlayer?.Rate ?? 1.0f;
        set
        {
            if (_mediaPlayer != null)
            {
                var clampedSpeed = (float)Math.Clamp(value, 0.25, 4.0);
                _mediaPlayer.SetRate(clampedSpeed);
                _logger?.LogDebug("Playback speed set to {Speed}x", clampedSpeed);
            }
        }
    }

    /// <summary>Tracked here; the player window applies it (an embedded video surface cannot go fullscreen itself).</summary>
    public bool IsFullscreen { get; set; }

    private PlayerAudioMenu _audioMenu = new(new(null, []), []);

    // VLC adds a synthetic "Disable" entry with ID -1. Use the same filtered order for
    // presentation, selection and changes. Mute is a separate control.
    private LibVLCSharp.Shared.Structures.TrackDescription[] AudioChoices =>
        _mediaPlayer?.AudioTrackDescription?.Where(t => t.Id != -1).ToArray() ?? [];

    private LibVLCSharp.Shared.Structures.TrackDescription[] SubtitleChoices =>
        _mediaPlayer?.SpuDescription?.Where(t => t.Id != -1).ToArray() ?? [];

    public string[] AudioTracks => _audioMenu.Names(AudioChoices);

    public string[] SubtitleTracks =>
        ["Off", .. PlayerTrackLabels.Distinguish(SubtitleChoices.Select((t, i) => PlayerTrackLabels.Label(t.Name, i, "Subtitle")).ToArray())];

    /// <summary>Index into <see cref="AudioTracks"/> (VLC's own ids are not list positions).</summary>
    public int SelectedAudioTrack
    {
        get => _audioMenu.Selected(AudioChoices, _mediaPlayer?.AudioTrack);
        set
        {
            if (!_isDisposed && _mediaPlayer is { } player && State is PlayerState.Playing or PlayerState.Paused)
                _audioMenu.Select(AudioChoices, value, player);
        }
    }

    /// <summary>Index zero is always Off, regardless of VLC's track IDs and list order.</summary>
    public int SelectedSubtitleTrack
    {
        get => IndexOfTrack(SubtitleChoices, _mediaPlayer?.Spu) + 1;
        set
        {
            if (value == 0 && !_isDisposed)
                _mediaPlayer?.SetSpu(-1);
            else if (value > 0)
                SetTrackByIndex(SubtitleChoices, value - 1, id => _mediaPlayer?.SetSpu(id), "Subtitle");
        }
    }

    private int IndexOfTrack(LibVLCSharp.Shared.Structures.TrackDescription[]? tracks, int? id)
    {
        if (_isDisposed || tracks == null || id == null)
            return -1;
        return Array.FindIndex(tracks, track => track.Id == id);
    }

    private void SetTrackByIndex(LibVLCSharp.Shared.Structures.TrackDescription[]? tracks, int index, Func<int, bool?> select, string kind)
    {
        if (_isDisposed || tracks == null || index < 0 || index >= tracks.Length)
            return;
        select(tracks[index].Id);
        _logger?.LogDebug("{Kind} track set to {Name} (id {Id})", kind, tracks[index].Name ?? "", tracks[index].Id);
    }

    public event EventHandler<PlayerStateChangedEventArgs>? StateChanged;
    public event EventHandler<PositionChangedEventArgs>? PositionChanged;
    public event EventHandler<PlayerErrorEventArgs>? ErrorOccurred;
    public event EventHandler<MediaLoadedEventArgs>? MediaLoaded;
    public event EventHandler? EndReached;
    public event EventHandler? TracksChanged;

    public VideoPlayerService(ILoggerService? logger = null)
    {
        _logger = logger;
        _logger?.LogInformation("Initializing VideoPlayerService with LibVLC");

        try
        {
            _libVLC = GetOrCreateSharedLibVLC(_logger, out var initError);
            if (_libVLC == null)
            {
                _libVLCAvailable = false;
                _initializationError = initError;
                return;
            }

            _mediaPlayer = new MediaPlayer(_libVLC)
            {
                // The app handles clicks and keys on the video (play/pause, fullscreen, shortcuts); VLC's own
                // window must not take them first. On X11 a window that asks for button events keeps the click,
                // so with mouse input on, clicks on the video would never reach the player window.
                EnableMouseInput = false,
                EnableKeyInput = false
            };

            AttachEventHandlers();

            _libVLCAvailable = true;
            _logger?.LogInformation("VideoPlayerService initialized successfully. LibVLC version: {Version}",
                _libVLC.Version);
        }
        catch (Exception ex)
        {
            _libVLCAvailable = false;
            _initializationError = GetLibVLCInstallInstructions(ex);
            _logger?.LogError(ex, "Failed to initialize VideoPlayerService: {Error}", _initializationError);

            // Don't throw - allow the service to be created but in a non-functional state
            // The UI can check IsLibVLCAvailable and show appropriate messaging
        }
    }

    /// <summary>
    /// Loads LibVLC on a background thread. Without a plugin cache, LibVLC scans its ~300 plugins on first
    /// use, which took 15 s; on the UI thread that froze the window. Await this before creating the player.
    /// Repeated calls share one load.
    /// </summary>
    public static Task WarmUpAsync(ILoggerService? logger)
    {
        lock (WarmUpLock)
        {
            return _warmUp ??= Task.Run(() =>
            {
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                var libVlc = GetOrCreateSharedLibVLC(logger, out _);
                logger?.LogInformation("LibVLC warm-up finished in {Elapsed} ms (available: {Available})",
                    stopwatch.ElapsedMilliseconds, libVlc != null);
            });
        }
    }

    /// <summary>The app's one LibVLC, loaded on first use; null when it cannot be loaded. The livestream alarm plays with it.</summary>
    internal static LibVLC? SharedLibVlc(ILoggerService? logger) => GetOrCreateSharedLibVLC(logger, out _);

    /// <summary>The version of LibVLC once the player has loaded it, without loading it; null before.</summary>
    internal static string? LoadedLibVlcVersion
    {
        get
        {
            lock (SharedLibVlcLock)
                return _sharedLibVLC?.Version;
        }
    }

    /// <summary>The LibVLC folder shipped with Jo3ba, or null when the system's VLC is used.</summary>
    internal static string? BundledLibVlcDirectory => GetBundledLibVlcDirectory();

    private static LibVLC? GetOrCreateSharedLibVLC(ILoggerService? logger, out string? initError)
    {
        lock (SharedLibVlcLock)
        {
            if (_sharedLibVLC != null)
            {
                initError = null;
                return _sharedLibVLC;
            }

            // A failed load is not remembered: the next open tries again

            try
            {
                var libvlcDir = GetBundledLibVlcDirectory();
                if (libvlcDir != null)
                {
                    logger?.LogInformation("Initializing LibVLC from bundled directory: {LibVlcDirectory}", libvlcDir);
                    try
                    {
                        Core.Initialize(libvlcDir);
                    }
                    catch (Exception bundledEx)
                    {
                        logger?.LogWarning("Bundled LibVLC initialization from {LibVlcDirectory} failed ({Error}); falling back to default discovery",
                            libvlcDir, bundledEx.Message);
                        Core.Initialize();
                    }
                }
                else
                {
                    logger?.LogInformation("Initializing LibVLC with default library discovery");
                    Core.Initialize();
                }

                var options = new List<string>
                {
                    "--file-caching=2000",
                    "--network-caching=2000",
                    // LibVLC matches subtitle files by name using only Latin letters, so in a folder of Arabic
                    // titles every subtitle "matches" every video. Subtitles are attached explicitly instead.
                    "--no-sub-autodetect-file"
                };

                if (OperatingSystem.IsLinux())
                {
                    options.Insert(0, "--no-xlib");
                }

                // Without plugins.dat LibVLC scans all ~300 plugins on every start (15 s on Windows, over a minute
                // on Intel Macs under Rosetta). The first start writes the cache so later starts are fast.
                if (NeedsPluginCache(libvlcDir, out var pluginFolder))
                {
                    options.Add("--reset-plugins-cache");
                    logger?.LogInformation("Building the LibVLC plugin cache in {PluginFolder} (one-time, slower start)", pluginFolder);
                }

                // Machines without a sound card or video acceleration, such as CI runners, pass their own
                var extraOptions = ParseExtraOptions(Environment.GetEnvironmentVariable(ExtraOptionsVariable));
                if (extraOptions.Count > 0)
                {
                    options.AddRange(extraOptions);
                    logger?.LogInformation("Extra LibVLC options from {Variable}: {Options}", ExtraOptionsVariable, string.Join(' ', extraOptions));
                }

                _sharedLibVLC = new LibVLC(enableDebugLogs: false, options.ToArray());
                _sharedInitializationError = null;
                initError = null;

                logger?.LogInformation("Shared LibVLC instance initialized. Version: {Version}", _sharedLibVLC.Version);
                return _sharedLibVLC;
            }
            catch (Exception ex)
            {
                _sharedInitializationError = GetLibVLCInstallInstructions(ex);
                initError = _sharedInitializationError;
                logger?.LogError(ex, "Failed to initialize shared LibVLC instance: {Error}", _sharedInitializationError);
                return null;
            }
        }
    }

    /// <summary>
    /// True when the bundled plugin folder has no plugins.dat yet and the app may write it there.
    /// </summary>
    internal static bool NeedsPluginCache(string? libvlcDir, out string? pluginFolder)
    {
        pluginFolder = null;
        if (string.IsNullOrEmpty(libvlcDir))
            return false;
        // Windows bundles plugins next to libvlc.dll; macOS and Linux one level up from lib/
        var candidates = new[] { Path.Combine(libvlcDir, "plugins"), Path.Combine(Path.GetDirectoryName(libvlcDir) ?? libvlcDir, "plugins") };
        pluginFolder = candidates.FirstOrDefault(Directory.Exists);
        if (pluginFolder == null || File.Exists(Path.Combine(pluginFolder, "plugins.dat")))
            return false;
        try
        {
            var probe = Path.Combine(pluginFolder, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? GetBundledLibVlcDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            var rid = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "win-arm64",
                Architecture.X86 => "win-x86",
                _ => "win-x64"
            };
            return FindBundledLibVlcDirectory(AppContext.BaseDirectory, rid, "libvlc.dll");
        }

        if (OperatingSystem.IsMacOS())
        {
            var rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? "osx-arm64"
                : "osx-x64";
            return FindBundledLibVlcDirectory(AppContext.BaseDirectory, rid, "libvlc.dylib");
        }

        return null;
    }

    internal static string? FindBundledLibVlcDirectory(string baseDirectory, string rid, string libraryFileName)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(rid) || string.IsNullOrWhiteSpace(libraryFileName))
            return null;

        var ridRoot = Path.Combine(baseDirectory, "libvlc", rid);
        string[] candidates =
        [
            Path.Combine(ridRoot, "lib"),
            ridRoot
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(Path.Combine(candidate, libraryFileName)))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Gets whether LibVLC is available and the player is ready to use
    /// </summary>
    public bool IsLibVLCAvailable => _libVLCAvailable;

    /// <summary>
    /// Gets the initialization error message with platform-specific install instructions
    /// </summary>
    public string? GetInitializationError() => _initializationError;

    /// <summary>
    /// Generates platform-specific installation instructions for LibVLC
    /// </summary>
    private static string GetLibVLCInstallInstructions(Exception ex)
    {
        var platform = Environment.OSVersion.Platform;
        var instructions = "LibVLC is not installed or could not be initialized.\n\n";

        if (OperatingSystem.IsWindows())
        {
            instructions += "Windows Installation:\n" +
                           "1. The VideoLAN.LibVLC.Windows package should install automatically via NuGet\n" +
                           "2. If missing, download VLC from: https://www.videolan.org/vlc/\n" +
                           "3. Ensure libvlc.dll and libvlccore.dll are in your application directory\n\n";
        }
        else if (OperatingSystem.IsMacOS())
        {
            instructions += "macOS Installation:\n" +
                           "1. Install via Homebrew: brew install --cask vlc\n" +
                           "2. Or download from: https://www.videolan.org/vlc/\n" +
                           "3. The VideoLAN.LibVLC.Mac package provides the necessary libraries\n\n";
        }
        else if (OperatingSystem.IsLinux())
        {
            instructions += "Linux Installation:\n" +
                           "Ubuntu/Debian: sudo apt-get install vlc libvlc-dev\n" +
                           "Fedora/RHEL: sudo dnf install vlc vlc-devel\n" +
                           "Arch: sudo pacman -S vlc\n\n";
        }

        instructions += $"Technical Details:\n{ex.Message}";
        return instructions;
    }

    private void AttachEventHandlers()
    {
        if (_mediaPlayer == null) return;
        _mediaPlayer.Playing += OnPlaying;
        _mediaPlayer.Paused += OnPaused;
        _mediaPlayer.Stopped += OnStopped;
        _mediaPlayer.EndReached += OnEndReached;
        _mediaPlayer.EncounteredError += OnEncounteredError;
        _mediaPlayer.LengthChanged += OnLengthChanged;
        _mediaPlayer.TimeChanged += OnTimeChanged;
        _mediaPlayer.SeekableChanged += OnSeekableChanged;
        _mediaPlayer.ESAdded += OnTracksChanged;
        _mediaPlayer.ESDeleted += OnTracksChanged;
        _mediaPlayer.ESSelected += OnTracksChanged;
    }

    private void DetachEventHandlers()
    {
        if (_mediaPlayer == null) return;
        _mediaPlayer.Playing -= OnPlaying;
        _mediaPlayer.Paused -= OnPaused;
        _mediaPlayer.Stopped -= OnStopped;
        _mediaPlayer.EndReached -= OnEndReached;
        _mediaPlayer.EncounteredError -= OnEncounteredError;
        _mediaPlayer.LengthChanged -= OnLengthChanged;
        _mediaPlayer.TimeChanged -= OnTimeChanged;
        _mediaPlayer.SeekableChanged -= OnSeekableChanged;
        _mediaPlayer.ESAdded -= OnTracksChanged;
        _mediaPlayer.ESDeleted -= OnTracksChanged;
        _mediaPlayer.ESSelected -= OnTracksChanged;
    }

    /// <summary>
    /// Runs a LibVLC event handler safely. These run on LibVLC's own thread: an exception there would end the
    /// app, and events can still arrive while the player is being disposed. Never call Stop/Dispose from here.
    /// </summary>
    private void Guarded(string name, Action handler)
    {
        if (_isDisposed)
            return;
        try
        {
            handler();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Player event {Event} failed", name);
        }
    }

    private void OnPlaying(object? sender, EventArgs e) => Guarded("Playing", () =>
    {
        // For HTTP the decoder can announce Playing after reading just the MP4 header.
        if (!_isStream)
            _loadWatchdog?.Cancel();
        State = PlayerState.Playing;
        ApplyPendingSeek();
    });

    private void OnPaused(object? sender, EventArgs e) => Guarded("Paused", () =>
    {
        _loadWatchdog?.Cancel();
        State = PlayerState.Paused;
    });

    private void OnStopped(object? sender, EventArgs e) => Guarded("Stopped", () =>
    {
        if (State == PlayerState.Error)
            return;
        if ((State == PlayerState.Loading && Duration <= 0) || WaitingForStreamData)
        {
            ReportUnplayable("it stopped before playing");
            return;
        }
        State = PlayerState.Stopped;
    });

    private void OnEndReached(object? sender, EventArgs e) => Guarded("EndReached", () =>
    {
        // A file that failed to demux can "end" at once; that is a failure, not a finished video
        if (State == PlayerState.Error)
            return;
        if (State == PlayerState.Loading || Duration <= 0 || WaitingForStreamData)
        {
            ReportUnplayable("it ended before playing");
            return;
        }
        State = PlayerState.Stopped;
        EndReached?.Invoke(this, EventArgs.Empty);
    });

    private void OnEncounteredError(object? sender, EventArgs e) => Guarded("EncounteredError", () =>
        ReportUnplayable("the player reported an error"));

    private void OnLengthChanged(object? sender, MediaPlayerLengthChangedEventArgs e) => Guarded("LengthChanged", () =>
    {
        _logger?.LogDebug("MediaPlayer event: LengthChanged - {Length}ms", e.Length);
        Interlocked.Exchange(ref _eventLengthMs, e.Length);
        OnMediaLoaded();
        ApplyPendingSeek();
    });

    private void OnSeekableChanged(object? sender, MediaPlayerSeekableChangedEventArgs e) => Guarded("SeekableChanged", ApplyPendingSeek);

    private void OnTracksChanged(object? sender, EventArgs e) => Guarded("TracksChanged", () =>
    {
        // Playing refreshes the complete list. Avoid asking the UI to enumerate
        // partially created streams or streams that VLC is tearing down.
        if (State is PlayerState.Playing or PlayerState.Paused)
            TracksChanged?.Invoke(this, EventArgs.Empty);
    });

    private void OnTimeChanged(object? sender, MediaPlayerTimeChangedEventArgs e) => Guarded("TimeChanged", () =>
    {
        // Report at most 4 times a second, and every change after a seek
        var now = DateTime.UtcNow;
        if (e.Time == _lastReportedTimeMs || now - _lastPositionReport < TimeSpan.FromMilliseconds(250))
            return;
        // On LibVLC's event thread: never call into the player here (see _eventLengthMs)
        ReportPosition(e.Time / 1000.0, Math.Max(0, Interlocked.Read(ref _eventLengthMs)) / 1000.0);
    });

    private void ReportPosition(double positionSeconds, double duration)
    {
        var previous = Interlocked.Exchange(ref _lastReportedTimeMs, (long)(positionSeconds * 1000));
        if (_isStream && positionSeconds > 0 && previous <= 0)
            _loadWatchdog?.Cancel();
        _lastPositionReport = DateTime.UtcNow;
        PositionChanged?.Invoke(this, new PositionChangedEventArgs
        {
            PositionSeconds = positionSeconds,
            DurationSeconds = duration,
            PercentComplete = duration > 0 ? Math.Clamp(positionSeconds / duration * 100, 0, 100) : 0
        });
    }

    private bool WaitingForStreamData => AwaitingStreamProgress(_isStream, State, Interlocked.Read(ref _lastReportedTimeMs));

    internal static bool AwaitingStreamProgress(bool stream, PlayerState state, long timeMs) =>
        stream && state is (PlayerState.Loading or PlayerState.Playing) && timeMs <= 0;

    private void ReportUnplayable(string reason)
    {
        _loadWatchdog?.Cancel();
        if (State == PlayerState.Error)
            return;
        var name = Path.GetFileName(_currentPath ?? "");
        _logger?.LogError("Cannot play {Path}: {Reason}", _currentPath ?? "", reason);
        State = PlayerState.Error;
        ErrorOccurred?.Invoke(this, new PlayerErrorEventArgs
        {
            Message = _isStream ? reason :
                $"This video could not be played: {name}. The file may be incomplete or damaged; try downloading it again."
        });
    }

    /// <summary>Reports the file as unplayable if it has not started within <see cref="LoadTimeout"/>.</summary>
    private void StartLoadWatchdog()
    {
        _loadWatchdog?.Cancel();
        var watchdog = new CancellationTokenSource();
        _loadWatchdog = watchdog;
        _ = Task.Delay(LoadTimeout, watchdog.Token).ContinueWith(task =>
        {
            if (!task.IsCanceled && ReferenceEquals(watchdog, _loadWatchdog) && !watchdog.IsCancellationRequested
                && (State == PlayerState.Loading || WaitingForStreamData))
                Guarded("LoadTimeout", () => ReportUnplayable($"it did not start within {LoadTimeout.TotalSeconds:F0} seconds"));
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Loads a web address to play while the video is still downloading ("Download and watch"): LibVLC reads the
    /// stream itself. No companion subtitles or dubbed audio are looked for.
    /// </summary>
    public void LoadStream(Uri streamUrl)
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(VideoPlayerService));
        ArgumentNullException.ThrowIfNull(streamUrl);

        if (!_libVLCAvailable || _libVLC == null)
        {
            var error = "Cannot load the stream - LibVLC is not available. " + (_initializationError ?? "");
            _logger?.LogError(error);
            throw new InvalidOperationException(error);
        }

        // The address can carry a signature: the log keeps the host only
        _loadWatchdog?.Cancel();
        _isStream = true;
        _currentPath = streamUrl.Host;
        _logger?.LogInformation("Loading stream from {Host}", streamUrl.Host);
        try
        {
            _pendingSeekSeconds = null;
            _lastReportedTimeMs = -1;
            Interlocked.Exchange(ref _eventLengthMs, 0);
            State = PlayerState.Stopped;

            var previous = _currentMedia;
            _currentMedia = new Media(_libVLC, streamUrl.AbsoluteUri, FromType.FromLocation);
            // Some sites refuse a stream without a browser-like client name
            _currentMedia.AddOption(":http-user-agent=Mozilla/5.0");
            _audioMenu = new PlayerAudioMenu(new(null, []), []);

            if (_mediaPlayer != null)
                _mediaPlayer.Media = _currentMedia;
            previous?.Dispose();
        }
        catch (Exception ex)
        {
            _logger?.LogError("Failed to load the stream from {Host}. {Reason}", streamUrl.Host, DownloadAndWatch.SafeError(ex.Message));
            State = PlayerState.Error;
            ErrorOccurred?.Invoke(this, new PlayerErrorEventArgs
            {
                Message = $"Failed to load the stream from {streamUrl.Host}",
                Exception = ex
            });
            throw;
        }
    }

    public void LoadMedia(string filePath)
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(VideoPlayerService));

        if (!_libVLCAvailable || _libVLC == null)
        {
            var error = "Cannot load media - LibVLC is not available. " + (_initializationError ?? "");
            _logger?.LogError(error);
            throw new InvalidOperationException(error);
        }

        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentNullException(nameof(filePath));

        var fullPath = Path.GetFullPath(filePath);
        _loadWatchdog?.Cancel();
        _isStream = false;
        _currentPath = fullPath;
        _logger?.LogInformation("Loading media: {FilePath}", fullPath);

        try
        {
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Video file not found: {fullPath}", fullPath);

            _pendingSeekSeconds = null;
            _lastReportedTimeMs = -1;
            Interlocked.Exchange(ref _eventLengthMs, 0);
            // Ready, not loading: VLC only opens the file when playback starts (see Play)
            State = PlayerState.Stopped;

            var previous = _currentMedia;
            _currentMedia = new Media(_libVLC, ToVlcPath(fullPath), FromType.FromPath);
            var separate = SeparateFiles;
            SeparateFiles = [];
            foreach (var subtitle in FindSubtitleFiles(fullPath, separate))
            {
                // Offer companion subtitles without forcing them on when the file opens.
                _currentMedia.AddSlave(MediaSlaveType.Subtitle, 0, new Uri(subtitle).AbsoluteUri);
                _logger?.LogDebug("Attached subtitle {Subtitle}", Path.GetFileName(subtitle));
            }
            var dubs = FindDubbedAudioFiles(fullPath);
            // With external audio, VLC 3's Matroska demuxer can lose the playback clock
            // on seek. Use avformat for these files only, keeping all dubs selectable.
            if (dubs.Count > 0 && Path.GetExtension(fullPath).ToLowerInvariant() is ".webm" or ".mkv")
                _currentMedia.AddOption(":demux=avformat,any");
            _audioMenu = new PlayerAudioMenu(PlayerTrackLabels.Read(fullPath, dubs, separate), dubs);

            if (_mediaPlayer != null)
            {
                _mediaPlayer.Media = _currentMedia;
                _logger?.LogInformation("Media loaded successfully: {FilePath}", fullPath);
            }
            previous?.Dispose();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to load media: {FilePath}", fullPath);
            State = PlayerState.Error;
            ErrorOccurred?.Invoke(this, new PlayerErrorEventArgs
            {
                Message = $"Failed to load media: {Path.GetFileName(fullPath)}",
                Exception = ex
            });
            throw;
        }
    }

    /// <summary>
    /// Paths of 260 characters or more (common with long Arabic titles) only open with the \\?\ prefix.
    /// </summary>
    internal static string ToVlcPath(string fullPath) =>
        OperatingSystem.IsWindows() && fullPath.Length >= 260 && !fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? (fullPath.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + fullPath[2..] : @"\\?\" + fullPath)
            : fullPath;


    /// <summary>
    /// Dubbed audio saved next to the video as "Title.lang.ext" (e.g. Title.es.webm), offered as extra
    /// audio tracks. Leftover download parts (Title.f251.webm, Title.temp.webm) are not dubs.
    /// </summary>
    internal static IReadOnlyList<string> FindDubbedAudioFiles(string videoPath) =>
        FindCompanionFiles(videoPath, Data.LanguageFiles.AudioExtensions, requireLanguage: true);

    private static readonly string[] SubtitleExtensions = [".srt", ".vtt", ".ass", ".ssa", ".sub"];

    /// <summary>
    /// Subtitle files that belong to this video: "Title.srt" or "Title.lang.vtt" next to it (yt-dlp and
    /// Tartube naming). Only an exact title match counts, so other videos' subtitles are never attached.
    /// When both .srt and .vtt exist for a language, one is enough.
    /// </summary>
    internal static IReadOnlyList<string> FindSubtitleFiles(string videoPath) =>
        FindCompanionFiles(videoPath, SubtitleExtensions, requireLanguage: false);

    /// <summary>The same, and the subtitles recorded with a name or folder of their own (<see cref="Data.SeparateFiles"/>).</summary>
    internal static IReadOnlyList<string> FindSubtitleFiles(string videoPath, IReadOnlyList<string> separate) =>
        FindSubtitleFiles(videoPath)
            .Union(separate.Where(f => SubtitleExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase) && File.Exists(f)),
                StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <inheritdoc />
    public IReadOnlyList<string> SeparateFiles { get; set; } = [];

    private static IReadOnlyList<string> FindCompanionFiles(string videoPath, string[] extensions, bool requireLanguage)
    {
        var folder = Path.GetDirectoryName(videoPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return [];
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Subtitles can also be in the .subs sub-folder (Settings → Downloads → Saved with each video)
        HashSet<string>? companions = null;
        var subtitleFolder = Path.Combine(folder, CompanionFilePlacer.SubtitleFolder);
        IEnumerable<string> files = Data.FolderFiles.StartingWith(folder, stem + ".");
        if (!requireLanguage)
            files = files.Concat(Data.FolderFiles.StartingWith(subtitleFolder, stem + "."));
        foreach (var file in files)
        {
            if (string.Equals(file, videoPath, StringComparison.OrdinalIgnoreCase))
                continue;
            var extension = Path.GetExtension(file);
            var rank = Array.FindIndex(extensions, candidate => candidate.Equals(extension, StringComparison.OrdinalIgnoreCase));
            if (rank < 0)
                continue;
            var middle = Path.GetFileNameWithoutExtension(file);
            if (!middle.Equals(stem, StringComparison.Ordinal) && !middle.StartsWith(stem + ".", StringComparison.Ordinal))
                continue;
            var language = middle.Length > stem.Length ? middle[(stem.Length + 1)..] : string.Empty;
            if (!requireLanguage && language.StartsWith(FileTypeNames.SubtitleMarker, StringComparison.OrdinalIgnoreCase))
            {
                // Respect longer video names sharing this prefix, just as moving and deleting files do.
                companions ??= Data.MisplacedVideoMover.CompanionFiles(videoPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!companions.Contains(file))
                    continue;
                language = Data.LanguageFiles.SubtitleTag(language);
            }
            // "ar", "en-US", "ar-orig"; anything else is another video's title or a download part like f251
            if (language.Length == 0 ? requireLanguage : !Data.LanguageFiles.IsLanguageTag(language))
                continue;
            if (!found.TryGetValue(language, out var existing) ||
                rank < Array.FindIndex(extensions, candidate => candidate.Equals(Path.GetExtension(existing), StringComparison.OrdinalIgnoreCase)))
            {
                found[language] = file;
            }
        }
        return found.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => pair.Value).ToList();
    }

    public void Play()
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(VideoPlayerService));

        if (!_libVLCAvailable)
        {
            _logger?.LogWarning("Cannot play - LibVLC is not available");
            return;
        }

        if (_mediaPlayer == null || _currentMedia == null)
        {
            _logger?.LogWarning("Cannot play - no media loaded");
            return;
        }

        _logger?.LogDebug("Starting playback");
        if (State is PlayerState.Loading or PlayerState.Playing)
            return;
        if (State == PlayerState.Paused)
        {
            _mediaPlayer.SetPause(false);
            return;
        }
        // Opening happens now; a file that never starts is reported instead of spinning forever
        if (_mediaPlayer.State is VLCState.NothingSpecial or VLCState.Stopped or VLCState.Ended or VLCState.Error)
        {
            _audioMenu = _audioMenu.ForReplay(_currentMedia);
            _lastReportedTimeMs = -1;
            State = PlayerState.Loading;
            StartLoadWatchdog();
        }
        _mediaPlayer.Play();
    }

    public void Pause()
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(VideoPlayerService));

        if (_mediaPlayer == null)
            return;

        _logger?.LogDebug("Pausing playback");
        _mediaPlayer.SetPause(true);
    }

    public void Stop()
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(VideoPlayerService));

        if (_mediaPlayer == null)
            return;

        _logger?.LogDebug("Stopping playback");
        _loadWatchdog?.Cancel();
        _pendingSeekSeconds = null;
        State = PlayerState.Stopped;
        _mediaPlayer.Stop();
    }

    public void Seek(double positionSeconds)
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(VideoPlayerService));

        if (_mediaPlayer == null)
            return;

        var duration = Duration;
        if (duration <= 0 || !_mediaPlayer.IsSeekable)
        {
            // Many downloaded files report their length only after playback starts; apply the seek then
            _pendingSeekSeconds = Math.Max(0, positionSeconds);
            _logger?.LogDebug("Seek to {Position:F2}s queued until the video is seekable", positionSeconds);
            return;
        }

        var target = Math.Clamp(positionSeconds, 0, Math.Max(0, duration - 0.5));
        _logger?.LogDebug("Seeking to {Position:F2}s of {Duration:F2}s", target, duration);
        _mediaPlayer.Time = (long)(target * 1000);
        // Update the position at once: while paused no time events arrive
        ReportPosition(target, duration);
    }

    private void ApplyPendingSeek()
    {
        if (_pendingSeekSeconds is not { } pending || _mediaPlayer == null || Duration <= 0 || !_mediaPlayer.IsSeekable)
            return;
        _pendingSeekSeconds = null;
        Seek(pending);
    }

    public void SeekRelative(double deltaSeconds)
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(VideoPlayerService));

        var newPosition = Position + deltaSeconds;
        Seek(newPosition);
    }

    public void TogglePlayPause()
    {
        if (State == PlayerState.Playing)
            Pause();
        else
            Play();
    }

    public void ToggleMute()
    {
        IsMuted = !IsMuted;
    }

    public void ToggleFullscreen()
    {
        IsFullscreen = !IsFullscreen;
    }

    public object? GetNativePlayer()
    {
        return _mediaPlayer;
    }

    private void OnMediaLoaded()
    {
        if (_mediaPlayer == null)
            return;

        var duration = Duration;
        if (duration <= 0)
            return;

        _logger?.LogInformation("Media metadata loaded - Duration: {Duration:F2}s", duration);

        MediaLoaded?.Invoke(this, new MediaLoadedEventArgs
        {
            DurationSeconds = duration,
            Width = 0,
            Height = 0,
            Title = SafeTitle()
        });
    }

    private string? SafeTitle()
    {
        try
        {
            return _currentMedia?.Meta(MetadataType.Title);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _logger?.LogInformation("Disposing VideoPlayerService");
        _isDisposed = true;
        _loadWatchdog?.Cancel();
        DetachEventHandlers();

        var player = _mediaPlayer;
        var media = _currentMedia;
        _currentMedia = null;
        _mediaPlayer = null;
        _libVLC = null;
        // Do NOT dispose the shared LibVLC instance: it is reused across player windows.

        // Stopping can block for a long time when the file's drive has gone away; never on the UI thread
        _ = Task.Run(() =>
        {
            try
            {
                player?.Stop();
                player?.Dispose();
                media?.Dispose();
                _logger?.LogInformation("VideoPlayerService disposed");
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to release the video player");
            }
        });
    }

}
