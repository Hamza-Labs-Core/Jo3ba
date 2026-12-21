using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Plays one sound file. The app plays with LibVLC; tests give their own, so nothing ever sounds in a test.</summary>
public interface IAlarmSoundPlayer
{
    /// <summary>Starts playing <paramref name="file"/> and returns; false when it could not start.</summary>
    bool Play(string file);
}

/// <summary>
/// The livestream alarm: a sound when a watched stream starts (Tartube's "sound an alarm when a livestream starts"),
/// beside the notification. Settings → Subscriptions → Livestreams chooses a built-in sound or a sound file, or turns
/// it off.
/// </summary>
public interface ILivestreamAlarm
{
    /// <summary>Sounds the alarm for a stream that has just started, once per stream, when the settings say so.</summary>
    /// <returns>True when a sound was started.</returns>
    bool StreamStarted(int videoId, LivestreamSettings settings, bool? alarmOverride = null);

    /// <summary>Plays the chosen sound now, for "Play" in Settings, whether the alarm is on or not.</summary>
    bool PlayChosen(LivestreamSettings settings);
}

public sealed class LivestreamAlarm : ILivestreamAlarm
{
    private readonly IAlarmSoundPlayer _player;
    private readonly Func<string> _soundFolder;
    private readonly ILoggerService _logger;
    private readonly HashSet<int> _sounded = [];
    private readonly object _lock = new();

    public LivestreamAlarm()
        : this(new LibVlcAlarmPlayer(), null)
    {
    }

    internal LivestreamAlarm(IAlarmSoundPlayer player, Func<string>? soundFolder)
    {
        _player = player;
        _soundFolder = soundFolder ?? (() => Path.Combine(AppPaths.LocalDataFolder, "sounds"));
        _logger = LoggerService.ForContext<LivestreamAlarm>();
    }

    public bool StreamStarted(int videoId, LivestreamSettings settings, bool? alarmOverride = null)
    {
        if (!(alarmOverride ?? settings.AlarmOnStart))
        {
            _logger.LogDebug("No alarm for stream {VideoId}: the alarm is off", videoId);
            return false;
        }

        lock (_lock)
        {
            // A stream that goes live, drops back and goes live again is one stream: one alarm
            if (!_sounded.Add(videoId))
            {
                _logger.LogInformation("No alarm for stream {VideoId}: it already sounded for this stream", videoId);
                return false;
            }
        }

        _logger.LogInformation("Livestream alarm for stream {VideoId}: Sound={Sound}", videoId, settings.AlarmSound);
        return PlayChosen(settings);
    }

    public bool PlayChosen(LivestreamSettings settings)
    {
        try
        {
            var file = SoundFile(settings);
            if (file == null)
                return false;

            var started = _player.Play(file);
            if (started)
                _logger.LogInformation("Alarm sound started: {Sound}", settings.AlarmSound);
            else
                _logger.LogWarning("Alarm sound could not be played: {Sound}", settings.AlarmSound);
            return started;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Alarm sound failed: {Sound}", settings.AlarmSound);
            return false;
        }
    }

    /// <summary>The file to play: the chosen file, or the built-in sound written once into the data folder.</summary>
    internal string? SoundFile(LivestreamSettings settings)
    {
        if (settings.AlarmSound == LivestreamAlarmSound.File)
        {
            if (!string.IsNullOrWhiteSpace(settings.AlarmSoundFile) && File.Exists(settings.AlarmSoundFile))
                return settings.AlarmSoundFile;
            _logger.LogWarning("Alarm sound file not found, the chime plays instead: {File}", settings.AlarmSoundFile ?? "(none)");
            return BuiltIn(LivestreamAlarmSound.Chime);
        }

        return BuiltIn(settings.AlarmSound);
    }

    private string BuiltIn(LivestreamAlarmSound sound)
    {
        var folder = _soundFolder();
        var file = Path.Combine(folder, $"alarm-{sound.ToString().ToLowerInvariant()}.wav");
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(file, AlarmSounds.Wave(sound));
            _logger.LogInformation("Built-in alarm sound written: {File}", file);
        }

        return file;
    }
}

/// <summary>
/// The built-in alarm sounds, made from tones when first needed instead of shipped as files: a WAV file
/// (16-bit, mono, 22,050 samples a second) of about one to two seconds.
/// </summary>
public static class AlarmSounds
{
    public const int SampleRate = 22050;

    private readonly record struct Tone(double StartSeconds, double Seconds, double Hz, double Decay);

    private static IReadOnlyList<Tone> TonesOf(LivestreamAlarmSound sound) => sound switch
    {
        // Three short beeps
        LivestreamAlarmSound.Beep => [new(0, 0.15, 1000, 2), new(0.25, 0.15, 1000, 2), new(0.5, 0.15, 1000, 2)],
        // One struck note with its overtones, ringing out
        LivestreamAlarmSound.Bell => [new(0, 1.8, 660, 3), new(0, 1.8, 1320, 4.5), new(0, 1.2, 1980, 6)],
        // Two rising notes
        _ => [new(0, 0.6, 880, 5), new(0.3, 0.9, 1318.5, 4)]
    };

    public static byte[] Wave(LivestreamAlarmSound sound)
    {
        var tones = TonesOf(sound);
        var seconds = 0.0;
        foreach (var tone in tones)
            seconds = Math.Max(seconds, tone.StartSeconds + tone.Seconds);
        var samples = new double[(int)(seconds * SampleRate)];
        foreach (var tone in tones)
        {
            var start = (int)(tone.StartSeconds * SampleRate);
            var length = Math.Min((int)(tone.Seconds * SampleRate), samples.Length - start);
            for (var i = 0; i < length; i++)
            {
                var t = (double)i / SampleRate;
                // A short fade in avoids a click; the decay makes it ring
                var envelope = Math.Min(1, i / (0.005 * SampleRate)) * Math.Exp(-tone.Decay * t);
                samples[start + i] += Math.Sin(2 * Math.PI * tone.Hz * t) * envelope;
            }
        }

        var peak = 0.0;
        foreach (var sample in samples)
            peak = Math.Max(peak, Math.Abs(sample));
        var scale = peak > 0 ? 0.6 * short.MaxValue / peak : 0;

        using var stream = new MemoryStream(44 + samples.Length * 2);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length * 2);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // mono
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (var sample in samples)
            writer.Write((short)Math.Round(sample * scale));
        writer.Flush();
        return stream.ToArray();
    }
}

/// <summary>
/// Plays the alarm with the app's LibVLC, on every system. Never plays when the app runs for tests or on CI
/// (<see cref="SystemShell.IsSuppressed"/>, or a <c>CI</c> variable): it only logs.
/// </summary>
public sealed class LibVlcAlarmPlayer : IAlarmSoundPlayer
{
    private readonly ILoggerService _logger = LoggerService.ForContext<LibVlcAlarmPlayer>();
    private MediaPlayer? _playing;

    public static bool IsQuiet => SystemShell.IsSuppressed || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"));

    public bool Play(string file)
    {
        if (IsQuiet)
        {
            _logger.LogInformation("Alarm not played: the app runs for tests or on CI ({File})", Path.GetFileName(file));
            return true;
        }

        // LibVLC loads in the background; the check that found the stream does not wait for the sound
        _ = Task.Run(() => PlayWithLibVlc(file));
        return true;
    }

    private void PlayWithLibVlc(string file)
    {
        try
        {
            var libVlc = VideoPlayerService.SharedLibVlc(_logger);
            if (libVlc == null)
            {
                _logger.LogWarning("Alarm not played: LibVLC is not available");
                return;
            }

            using var media = new Media(libVlc, VideoPlayerService.ToVlcPath(Path.GetFullPath(file)), FromType.FromPath);
            media.AddOption(":no-video");
            var player = new MediaPlayer(media);
            player.EndReached += (_, _) => ThreadPool.QueueUserWorkItem(_ => Release(player));
            player.EncounteredError += (_, _) =>
            {
                _logger.LogWarning("Alarm sound could not be played by LibVLC: {File}", Path.GetFileName(file));
                ThreadPool.QueueUserWorkItem(_ => Release(player));
            };
            var previous = Interlocked.Exchange(ref _playing, player);
            if (previous != null)
                Release(previous);
            if (!player.Play())
                _logger.LogWarning("LibVLC did not start the alarm sound: {File}", Path.GetFileName(file));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Alarm sound failed: {File}", Path.GetFileName(file));
        }
    }

    private void Release(MediaPlayer player)
    {
        Interlocked.CompareExchange(ref _playing, null, player);
        try
        {
            player.Stop();
            player.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Releasing the alarm player: {Error}", ex.Message);
        }
    }
}
