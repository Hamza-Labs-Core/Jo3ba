using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What started a check. It is shown in the operation's title.</summary>
public enum CheckTrigger
{
    /// <summary>The user pressed a check button.</summary>
    User,

    /// <summary>A schedule came due, or the user ran a schedule now.</summary>
    Schedule,

    /// <summary>The app checked when it started.</summary>
    Startup,

    /// <summary>A "Check only" schedule: nothing is downloaded, not even what a Download rule chose.</summary>
    CheckOnlySchedule,

    /// <summary>
    /// The user pressed a button that downloads what the check finds. Used for a channel or playlist that adds no
    /// videos to the library, which is only read when something downloads (<see cref="UnlistedDownloads"/>).
    /// </summary>
    UserDownload
}

/// <summary>One check: the operation it shows in the Queue and what it found.</summary>
public sealed record ChannelCheckRun(OperationHistoryEntry Operation, ChannelCheckResult Result);

/// <summary>
/// Checks one channel or playlist as its own operation, with its live output in a terminal and the videos it finds
/// kept on the operation for its Download All button. Does not need the UI thread.
/// </summary>
public interface IChannelCheckRunner
{
    Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger);

    Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger, CancellationToken cancellationToken)
        => CheckChannelAsync(channelId, trigger);

    /// <summary>Checks it as part of a run whose limits all its checks and downloads share.</summary>
    Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger, LimitedRun run, CancellationToken cancellationToken)
        => CheckChannelAsync(channelId, trigger, cancellationToken);

    Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger);

    Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger, CancellationToken cancellationToken)
        => CheckPlaylistAsync(playlistId, trigger);

    /// <summary>Checks it as part of a run whose limits all its checks and downloads share.</summary>
    Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger, LimitedRun run, CancellationToken cancellationToken)
        => CheckPlaylistAsync(playlistId, trigger, cancellationToken);
}

/// <summary>Live output of one check.</summary>
public interface ICheckTerminal
{
    void Write(string line);

    void Finish(bool success);

    /// <summary>Ties the terminal to the check's operation, for "Show terminal" and the way back.</summary>
    void LinkTo(Models.OperationHistoryEntry operation)
    {
    }
}
