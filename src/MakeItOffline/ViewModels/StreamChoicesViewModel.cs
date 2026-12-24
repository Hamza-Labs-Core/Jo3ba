using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>What one stream does when it starts and ends: each choice follows the settings, or is on or off for it.</summary>
public partial class StreamChoicesViewModel : ShownObject
{
    public StreamChoicesViewModel(Video video)
    {
        Video = video;
        var actions = video.LiveActions;
        _notify = IndexOf(actions.Notify);
        _alarm = IndexOf(actions.Alarm);
        _openInBrowser = IndexOf(actions.OpenInBrowser);
        _record = IndexOf(actions.Record);
        _downloadWhenEnded = IndexOf(actions.DownloadWhenEnded);
    }

    public Video Video { get; }

    /// <summary>In this order: as in Settings, on, off.</summary>
    public IReadOnlyList<ShownLabel> Options { get; } = [Loc.T("Library.AsInSettings"), Loc.T("Library.OnForThisStream"), Loc.T("Library.OffForThisStream")];

    [ObservableProperty]
    private int _notify;

    [ObservableProperty]
    private int _alarm;

    [ObservableProperty]
    private int _openInBrowser;

    [ObservableProperty]
    private int _record;

    [ObservableProperty]
    private int _downloadWhenEnded;

    public LivestreamActions ToActions() =>
        new(ChoiceOf(Notify), ChoiceOf(Alarm), ChoiceOf(OpenInBrowser), ChoiceOf(Record), ChoiceOf(DownloadWhenEnded));

    private static int IndexOf(bool? choice) => choice switch { null => 0, true => 1, false => 2 };

    private static bool? ChoiceOf(int index) => index switch { 1 => true, 2 => false, _ => null };
}
