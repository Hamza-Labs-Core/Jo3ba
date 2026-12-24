using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>Which channels' streams are recorded on their own when they start.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AutoRecordMode>))]
public enum AutoRecordMode
{
    /// <summary>Streams are only recorded when asked.</summary>
    Off,

    /// <summary>Streams of channels with auto-download on.</summary>
    AutoDownloadChannels,

    /// <summary>Streams of every channel.</summary>
    AllChannels
}

/// <summary>What happens when a stream that was watched has ended.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StreamEndAction>))]
public enum StreamEndAction
{
    /// <summary>Download the finished video for channels with auto-download on; nothing for the others.</summary>
    Automatic,

    /// <summary>Nothing: the stream stays in the library as a finished video.</summary>
    DoNothing,

    /// <summary>Download the finished video.</summary>
    DownloadFinished,

    /// <summary>Download the finished video only when its recording was stopped or failed.</summary>
    DownloadIfInterrupted
}

/// <summary>The sound of the livestream alarm.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LivestreamAlarmSound>))]
public enum LivestreamAlarmSound
{
    /// <summary>Two rising notes.</summary>
    Chime,

    /// <summary>A struck bell, ringing out.</summary>
    Bell,

    /// <summary>Three short beeps.</summary>
    Beep,

    /// <summary>A sound file the person chose (<see cref="LivestreamSettings.AlarmSoundFile"/>).</summary>
    File
}

/// <summary>
/// Settings → Subscriptions → Livestreams: watching upcoming and live streams, notifications and recording.
/// </summary>
public partial class LivestreamSettings : ObservableObject
{
    public const int DefaultCheckIntervalMinutes = 5;
    public const int DefaultGiveUpHours = 24;
    public const int DefaultFeedDays = 7;
    public const int DefaultMaxConcurrentRecordings = 2;
    public const double DefaultInactivityMinutes = 3;
    public const double MinInactivityMinutes = 1;

    /// <summary>Watch upcoming and live streams for when they start and end.</summary>
    [ObservableProperty]
    private bool _watch = true;

    /// <summary>How often the watched streams are checked, in minutes (1-60).</summary>
    [ObservableProperty]
    private int _checkIntervalMinutes = DefaultCheckIntervalMinutes;

    [ObservableProperty]
    private bool _notifyOnStart = true;

    [ObservableProperty]
    private bool _openInBrowserOnStart;

    [ObservableProperty]
    private bool _notifyOnEnd = true;

    /// <summary>Sound an alarm when a watched stream starts, beside the notification (Tartube's livestream alarm).</summary>
    [ObservableProperty]
    private bool _alarmOnStart;

    [ObservableProperty]
    private LivestreamAlarmSound _alarmSound = LivestreamAlarmSound.Chime;

    /// <summary>The sound file played when <see cref="AlarmSound"/> is <see cref="LivestreamAlarmSound.File"/>.</summary>
    [ObservableProperty]
    private string? _alarmSoundFile;

    /// <summary>A stream that has not started this many hours after its scheduled time is no longer watched.</summary>
    [ObservableProperty]
    private int _giveUpHours = DefaultGiveUpHours;

    /// <summary>
    /// After a check, the feed of the channel or playlist is read for streams the check did not list, posted in the last
    /// this many days (Tartube's livestream_max_days). 0 reads no feeds.
    /// </summary>
    [ObservableProperty]
    private int _feedDays = DefaultFeedDays;

    [ObservableProperty]
    private AutoRecordMode _autoRecord = AutoRecordMode.AutoDownloadChannels;

    /// <summary>Record from the start of the stream (<c>--live-from-start</c>) instead of from now.</summary>
    [ObservableProperty]
    private bool _recordFromStart = true;

    /// <summary>Recordings run beside downloads, up to this many at once.</summary>
    [ObservableProperty]
    private int _maxConcurrentRecordings = DefaultMaxConcurrentRecordings;

    /// <summary>
    /// A recording that receives nothing for this many minutes is ended and saved, like one whose stream ended
    /// (Tartube's livestream_dl_timeout). Parts of a minute count; at least <see cref="MinInactivityMinutes"/>.
    /// </summary>
    [ObservableProperty]
    private double _inactivityMinutes = DefaultInactivityMinutes;

    [ObservableProperty]
    private StreamEndAction _whenStreamEnds = StreamEndAction.Automatic;
}
