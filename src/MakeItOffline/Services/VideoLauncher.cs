using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Plays videos outside Jo3ba's own player: in the system's default app or in the player program chosen in
/// Settings → General → Playback. The built-in player is opened by the view (<c>Views/VideoPlayback</c>).
/// </summary>
/// <remarks>
/// A successful launch marks only the first playable library video watched. Another program cannot tell
/// Jo3ba where playback stopped or whether the rest of a playlist played.
/// </remarks>
public sealed class VideoLauncher
{
    /// <summary>Title of the notice shown when a video could not be played.</summary>
    public static string ErrorTitle => Loc.T("Player.CouldNotPlayTitle");

    private readonly AppSettings _settings;
    private readonly IVideoStateService _videoState;
    private readonly ILoggerService _logger;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;
    private readonly Action<ProcessStartInfo> _start;

    public VideoLauncher(
        AppSettings settings,
        IVideoStateService videoState,
        ILoggerService? logger = null,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null,
        Action<ProcessStartInfo>? start = null)
    {
        _settings = settings;
        _videoState = videoState;
        _logger = logger ?? LoggerService.ForContext<VideoLauncher>();
        _fileExists = fileExists ?? File.Exists;
        _directoryExists = directoryExists ?? Directory.Exists;
        _start = start ?? SystemShell.Start;
    }

    /// <summary>What plays videos, as chosen in Settings.</summary>
    public VideoPlayerChoice Choice => Enum.IsDefined(_settings.VideoPlayer) ? _settings.VideoPlayer : VideoPlayerChoice.BuiltIn;

    /// <summary>At most this many files go to a player program at once.</summary>
    public const int MaxFiles = 500;

    /// <summary>The files together stay under this many characters, well below the shortest command-line limit (Windows).</summary>
    public const int MaxCommandLength = 24_000;

    /// <summary>Whether Play opens Jo3ba's own player.</summary>
    public bool UsesBuiltInPlayer => Choice == VideoPlayerChoice.BuiltIn;

    /// <summary>
    /// The files to hand to the player, in order: from <paramref name="startIndex"/> to the end of the list, or the
    /// whole list in random order for Shuffle. Videos whose file is missing are left out.
    /// </summary>
    /// <remarks>At most <see cref="MaxFiles"/> files, and fewer when their paths together pass <see cref="MaxCommandLength"/>.</remarks>
    public IReadOnlyList<string> FilesFor(IReadOnlyList<Video> videos, int startIndex, bool shuffle, Random? random = null) =>
        PrepareFiles(videos, startIndex, shuffle, random).Files;

    private (IReadOnlyList<string> Files, int FirstId) PrepareFiles(IReadOnlyList<Video> videos, int startIndex, bool shuffle, Random? random = null)
    {
        if (videos.Count == 0)
            return ([], 0);

        IEnumerable<Video> order;
        if (shuffle)
        {
            var copy = videos.ToArray();
            (random ?? Random.Shared).Shuffle(copy);
            order = copy;
        }
        else
        {
            order = videos.Skip(Math.Clamp(startIndex, 0, videos.Count - 1));
        }

        var files = new List<string>();
        var firstId = 0;
        var length = 0;
        foreach (var video in order)
        {
            var path = VideoPlayerService.ResolveVideoFilePath(video.FilePath, _settings.DownloadFolder);
            if (path == null || !_fileExists(path))
                continue;
            if (files.Count > 0 && (files.Count >= MaxFiles || length + path.Length + 3 > MaxCommandLength))
                break;
            if (files.Count == 0)
                firstId = video.Id;
            files.Add(path);
            length += path.Length + 3;
        }

        return (files, firstId);
    }

    /// <summary>
    /// Plays the videos the way Settings says, when that is not the built-in player. Play gives the video at
    /// <paramref name="startIndex"/> alone. With <paramref name="playAll"/> or <paramref name="shuffle"/> a player
    /// program gets the list, so Play All and Shuffle work in players that take several files; the default app
    /// always gets one video.
    /// </summary>
    public Task<string?> PlayAsync(IReadOnlyList<Video> videos, int startIndex = 0, bool shuffle = false, bool playAll = false) =>
        LaunchAsync(Choice, videos, startIndex, shuffle, playAll);

    /// <summary>Opens one video in the app the system uses for video files.</summary>
    public Task<string?> OpenWithDefaultAppAsync(Video video) =>
        LaunchAsync(VideoPlayerChoice.SystemDefault, [video], 0, false, false);

    private async Task<string?> LaunchAsync(VideoPlayerChoice player, IReadOnlyList<Video> videos, int startIndex, bool shuffle, bool playAll)
    {
        if (videos.Count == 0)
            return MissingFileMessage;

        var whole = playAll || shuffle;
        var list = whole ? videos : new[] { videos[Math.Clamp(startIndex, 0, videos.Count - 1)] };
        var (files, firstId) = PrepareFiles(list, whole ? startIndex : 0, shuffle);
        if (files.Count == 0)
        {
            _logger.LogWarning("Nothing to play: no video file found for {Count} video(s)", videos.Count);
            return MissingFileMessage;
        }

        var error = player switch
        {
            VideoPlayerChoice.SystemDefault => OpenFileWithDefaultApp(files[0]),
            VideoPlayerChoice.External => OpenWithPlayerProgram(files),
            _ => Loc.T("Player.BuiltInOpensInWindow")
        };
        if (error != null || firstId <= 0)
            return error;

        try
        {
            await _videoState.SetWatchedAsync([firstId], true);
        }
        catch (Exception ex)
        {
            // The player is already running. A history failure must never cause a second launch.
            _logger.LogError(ex, "Could not mark externally opened video {VideoId} watched", firstId);
        }

        return null;
    }

    private static string MissingFileMessage => Loc.T("Player.VideoFileMissing");

    private string? OpenFileWithDefaultApp(string file)
    {
        // The system runs a program or a script it is given. A path from an imported library can name one.
        if (!SystemShell.IsMediaFile(file))
        {
            _logger.LogWarning("Not opened in the default app, not a video or audio file: {Extension}", Path.GetExtension(file));
            return Loc.F("Player.NotAMediaFile", Path.GetFileName(file));
        }

        _logger.LogInformation("Opening a video in the system's default app");
        try
        {
            _start(new ProcessStartInfo { FileName = file, UseShellExecute = true });
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            _logger.LogError(ex, "The default app could not open the video");
            return Loc.F("Player.NoAppOpenedTheVideo", ex.Message);
        }
    }

    /// <summary>Starts the player program from Settings with the files, without a shell.</summary>
    public string? OpenWithPlayerProgram(IReadOnlyList<string> files)
    {
        var program = _settings.ExternalPlayerPath?.Trim().Trim('"') ?? string.Empty;
        if (program.Length == 0)
        {
            _logger.LogWarning("External player chosen but no program set");
            return Loc.T("Player.ChooseProgramInSettings");
        }

        var bundle = OperatingSystem.IsMacOS() && ExternalPlayer.IsAppBundle(program) && _directoryExists(program);
        if (!bundle && Path.IsPathFullyQualified(program) && !_fileExists(program))
        {
            _logger.LogWarning("External player not found at {Program}", program);
            return Loc.F("Player.ProgramNotFound", program);
        }

        if (ExternalPlayer.SplitArguments(_settings.ExternalPlayerArguments) == null)
        {
            _logger.LogWarning("External player arguments have a quote that is not closed");
            return Loc.T("Player.ArgsQuoteNotClosed");
        }

        var start = ExternalPlayer.BuildStartInfo(program, _settings.ExternalPlayerArguments, files, bundle);
        _logger.LogInformation("Starting external player {Program} with {Count} file(s)", Path.GetFileName(program.TrimEnd('/')), files.Count);
        _logger.LogDebug("External player command: {FileName} {Arguments}", start.FileName, string.Join(' ', start.ArgumentList));
        try
        {
            _start(start);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            _logger.LogError(ex, "External player {Program} could not start", program);
            return Loc.F("Player.ProgramCouldNotStart", Path.GetFileName(program.TrimEnd('/')), ex.Message);
        }
    }
}
