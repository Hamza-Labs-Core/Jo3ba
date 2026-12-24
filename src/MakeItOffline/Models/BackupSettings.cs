using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// When the app copies its database, as Tartube does when it saves its own.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<BackupMode>))]
public enum BackupMode
{
    /// <summary>No automatic backups. A backup is still kept before a restore replaces the database.</summary>
    Off,

    /// <summary>One copy, replaced at every start.</summary>
    KeepOne,

    /// <summary>One copy a day, keeping the newest <see cref="BackupSettings.KeepCount"/>.</summary>
    Daily,

    /// <summary>A copy at every start, keeping the newest <see cref="BackupSettings.KeepCount"/>.</summary>
    EveryStart
}

/// <summary>
/// Automatic database backups.
/// </summary>
public partial class BackupSettings : ShownObject
{
    public const int DefaultKeepCount = 5;

    [ObservableProperty]
    private BackupMode _mode = BackupMode.KeepOne;

    /// <summary>How many backups Daily and EveryStart keep.</summary>
    [ObservableProperty]
    private int _keepCount = DefaultKeepCount;
}
