using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>A sound of the livestream alarm as its list shows it.</summary>
public sealed record AlarmSoundOption(LivestreamAlarmSound Sound, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>
/// The choices of Settings → Subscriptions → Livestreams that are combo boxes, written straight into the livestream settings that
/// are saved with Save. Checkboxes and numbers bind to the settings themselves.
/// </summary>
public partial class LivestreamOptions : ShownObject
{
    // The values of the two lists below; what the lists show is translated
    public const string RecordOffLabel = "Off";
    public const string RecordAutoDownloadLabel = "Only channels with auto-download on";
    public const string RecordAllLabel = "All channels";

    public const string EndAutomaticLabel = "Download it for channels with auto-download on";
    public const string EndNothingLabel = "Do nothing";
    public const string EndDownloadLabel = "Download the finished video";
    public const string EndInterruptedLabel = "Download it only if the recording was interrupted";

    private static readonly ILoggerService Logger = LoggerService.ForContext<LivestreamOptions>();
    private readonly LivestreamSettings _settings;
    private readonly ILivestreamAlarm? _alarm;

    /// <param name="alarm">Plays the sound for "Play"; the app's own when not given.</param>
    public LivestreamOptions(LivestreamSettings settings, ILivestreamAlarm? alarm = null)
    {
        _settings = settings;
        _alarm = alarm;
        AlarmSounds =
        [
            new AlarmSoundOption(LivestreamAlarmSound.Chime, Loc.T("Settings.Subscriptions.AlarmChime")),
            new AlarmSoundOption(LivestreamAlarmSound.Bell, Loc.T("Settings.Subscriptions.AlarmBell")),
            new AlarmSoundOption(LivestreamAlarmSound.Beep, Loc.T("Settings.Subscriptions.AlarmBeep")),
            new AlarmSoundOption(LivestreamAlarmSound.File, Loc.T("Settings.Subscriptions.AlarmFile"))
        ];
    }

    /// <summary>The built-in sounds and "A sound file…", for the alarm's combo box.</summary>
    public IReadOnlyList<AlarmSoundOption> AlarmSounds { get; }

    /// <summary>The alarm's sound, as shown in its combo box.</summary>
    public AlarmSoundOption SelectedAlarmSound
    {
        get => AlarmSounds.FirstOrDefault(o => o.Sound == _settings.AlarmSound) ?? AlarmSounds[0];
        set
        {
            if (value == null || value.Sound == _settings.AlarmSound)
                return;
            _settings.AlarmSound = value.Sound;
            Logger.LogInformation("Livestream alarm sound chosen: {Sound}", value.Sound);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAlarmFile));
        }
    }

    /// <summary>A sound file is chosen: its path and Browse show.</summary>
    public bool IsAlarmFile => _settings.AlarmSound == LivestreamAlarmSound.File;

    /// <summary>Plays the chosen alarm sound now, so it can be heard before a stream starts.</summary>
    [RelayCommand]
    private void PlayAlarm()
    {
        var alarm = _alarm ?? App.ServiceProvider?.GetService<ILivestreamAlarm>();
        Logger.LogInformation("Event: UserClick, Action=PlayLivestreamAlarm, Sound={Sound}, Available={Available}", _settings.AlarmSound, alarm != null);
        alarm?.PlayChosen(_settings);
    }

    public static IReadOnlyList<FormChoice<string>> AutoRecordModes { get; } =
    [
        new(RecordOffLabel, Loc.T("Library.OffForThisStream")), new(RecordAutoDownloadLabel, Loc.T("Settings.Subscriptions.RecordAutoDownload")),
        new(RecordAllLabel, Loc.T("Settings.Subscriptions.RecordAll"))
    ];

    public static IReadOnlyList<FormChoice<string>> EndActions { get; } =
    [
        new(EndAutomaticLabel, Loc.T("Settings.Subscriptions.EndAutomatic")), new(EndNothingLabel, Loc.T("Settings.Subscriptions.EndNothing")),
        new(EndDownloadLabel, Loc.T("Settings.Subscriptions.EndDownload")), new(EndInterruptedLabel, Loc.T("Settings.Subscriptions.EndInterrupted"))
    ];

    /// <summary>"Record automatically when a stream starts", as shown in its combo box.</summary>
    public string SelectedAutoRecordMode
    {
        get => _settings.AutoRecord switch
        {
            AutoRecordMode.Off => RecordOffLabel,
            AutoRecordMode.AllChannels => RecordAllLabel,
            _ => RecordAutoDownloadLabel
        };
        set
        {
            var mode = value switch
            {
                RecordOffLabel => AutoRecordMode.Off,
                RecordAllLabel => AutoRecordMode.AllChannels,
                _ => AutoRecordMode.AutoDownloadChannels
            };
            if (mode == _settings.AutoRecord)
                return;
            _settings.AutoRecord = mode;
            Logger.LogInformation("Livestream auto-record chosen: {Mode}", mode);
            OnPropertyChanged();
        }
    }

    /// <summary>"When a stream ends", as shown in its combo box.</summary>
    public string SelectedEndAction
    {
        get => _settings.WhenStreamEnds switch
        {
            StreamEndAction.DoNothing => EndNothingLabel,
            StreamEndAction.DownloadFinished => EndDownloadLabel,
            StreamEndAction.DownloadIfInterrupted => EndInterruptedLabel,
            _ => EndAutomaticLabel
        };
        set
        {
            var action = value switch
            {
                EndNothingLabel => StreamEndAction.DoNothing,
                EndDownloadLabel => StreamEndAction.DownloadFinished,
                EndInterruptedLabel => StreamEndAction.DownloadIfInterrupted,
                _ => StreamEndAction.Automatic
            };
            if (action == _settings.WhenStreamEnds)
                return;
            _settings.WhenStreamEnds = action;
            Logger.LogInformation("Livestream end action chosen: {Action}", action);
            OnPropertyChanged();
        }
    }
}
