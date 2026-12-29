using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Where a check stops reading a list, and the files it writes about the list itself.</summary>
public partial class SubscriptionService
{
    private readonly IDownloadRuleRepository? _rules;

    /// <summary>Tartube's data folder, where the videos of a channel without a folder of its own may go; tests set their own.</summary>
    internal Func<string?> TartubeLibraryFolder { get; set; } = Import.TartubeLocator.FindDataDirectory;

    private async Task<KnownVideoLimit> StartLimitAsync(Channel channel, int[] starts)
    {
        if (!await StartReadingAsync(channel.ReadList, ListOf(channel), channel.LastChecked, _channelRepository.SetReadListAsync, channel.Id, channel.Name))
            return new KnownVideoLimit(0, starts);
        var limit = KnownVideoLimitFor(channel);
        return new KnownVideoLimit(limit, starts, await FindStopsAsync(channel.DownloadProfile, limit, channel.Id, null));
    }

    /// <summary>A playlist's check uses Settings' number when it is on for playlists too, else none.</summary>
    private async Task<KnownVideoLimit> StartLimitAsync(Playlist playlist)
    {
        if (!await StartReadingAsync(playlist.ReadList, ListOf(playlist), playlist.LastChecked, _playlistRepository.SetReadListAsync, playlist.Id, playlist.Name))
            return new KnownVideoLimit(0);
        var limit = _settings.StopPlaylistCheckAfterKnownVideos && !WholeListChecks.IsOn ? _settings.StopCheckAfterKnownVideos : 0;
        return new KnownVideoLimit(limit, null, await FindStopsAsync(playlist.DownloadProfile, limit, null, playlist.Id));
    }

    /// <summary>
    /// Marks the list as being read. Returns whether this check may stop early: only when an earlier one got through
    /// this same list. Otherwise videos it never reached could be behind known ones (saved by a check that was cancelled,
    /// or found in another list), and every later check would stop before them too.
    /// </summary>
    private async Task<bool> StartReadingAsync(string? read, string list, DateTime? lastChecked, Func<int, string, Task> save, int id, string name)
    {
        var mayStop = read == null ? lastChecked != null : read == list;
        if (!mayStop)
            _logger.LogInformation("Check reads the whole list, no earlier one got through it: Source={Name}, SourceId={SourceId}", name, id);
        if (read != string.Empty)
            await save(id, string.Empty);
        return mayStop;
    }

    /// <summary>Marks the list as read, unless this check left some of it: its most new videos, or an error on the way.</summary>
    private async Task FinishReadingAsync(Channel channel, int newCount, string[]? errorOutput)
    {
        if (GotThrough(PlaylistRange.For(channel), newCount, errorOutput))
            await _channelRepository.SetReadListAsync(channel.Id, ListOf(channel));
    }

    private async Task FinishReadingAsync(Playlist playlist, int newCount, string[]? errorOutput)
    {
        if (GotThrough(PlaylistRange.For(playlist), newCount, errorOutput))
            await _playlistRepository.SetReadListAsync(playlist.Id, ListOf(playlist));
    }

    private static bool GotThrough(PlaylistRange range, int newCount, string[]? errorOutput) => !range.ReachedMax(newCount) &&
        errorOutput?.Any(line => line.StartsWith("ERROR", StringComparison.Ordinal)) != true;

    private static string ListOf(Channel channel) => ListOf(channel.AllUrls, PlaylistRange.For(channel), PlaylistOrders.For(channel));

    private static string ListOf(Playlist playlist) => ListOf([playlist.Url], PlaylistRange.For(playlist), PlaylistOrders.For(playlist));

    private static string ListOf(IEnumerable<string> urls, PlaylistRange range, PlaylistOrder order) =>
        $"{range.Start}-{range.End};{range.Items};{order};{string.Join(' ', urls)}";

    private async Task<CheckStops> FindStopsAsync(DownloadProfile? profile, int limit, int? channelId, int? playlistId)
    {
        var onDownloaded = profile?.BreakOnExisting == true;
        var onLeftOut = profile?.BreakOnReject == true;
        // The rules matter only to a check that counts videos or stops at one they leave out
        if (_rules == null || (limit <= 0 && !onLeftOut))
            return new CheckStops(onDownloaded);

        var leftOut = CheckStops.LeftOutBy(await _rules.GetEnabledAsync(), new RuleContext(channelId, playlistId, DateTime.UtcNow, FoundByCheck: true));
        return new CheckStops(onDownloaded, onLeftOut, _settings.CountFilteredVideosAsKnown, leftOut);
    }

    /// <summary>Counts the entry a playlist check just read: true when the check stops reading here.</summary>
    private bool StopsPlaylistCheck(KnownVideoLimit limit, Video video, VideoData entry, bool downloaded, bool known, Playlist playlist, Action<string>? output)
    {
        if (!(downloaded ? limit.Downloaded() : limit.NotDownloaded(video, known, ChannelListOrder.DateOf(entry))))
            return false;
        _logger.LogInformation("Check of playlist {PlaylistName} (ID: {PlaylistId}) does not read the rest: {Reason}",
            playlist.Name, playlist.Id, limit.StoppedMessage);
        output?.Invoke($"[{DateTime.Now:HH:mm:ss}] {limit.StoppedMessage}");
        return true;
    }

    /// <summary>
    /// Counts a video the check added to the library. Gives the run's limit when the check stops reading there. It did not
    /// get through its list then, so the next check reads on past these videos.
    /// </summary>
    private string? StopsAtRunLimit(Func<string?>? countFound, string name, Action<string>? output)
    {
        if (countFound?.Invoke() is not { } reached)
            return null;
        _logger.LogInformation("Check of {Name} does not read the rest: the run reached its limit ({Limit})", name, reached);
        output?.Invoke($"[{DateTime.Now:HH:mm:ss}] Stopped after {reached} (limit)");
        return reached;
    }

    /// <summary>The files a check writes about the channel itself; null when its profile does not ask for them.</summary>
    private async Task<PlaylistFiles?> PlaylistFilesAsync(Channel channel)
    {
        if (channel.DownloadProfile?.WritePlaylistMetafiles != true)
            return null;
        try
        {
            // The folder found is saved with the channel, as its first download does
            if (string.IsNullOrWhiteSpace(channel.DownloadFolder))
                channel.DownloadFolder = await _videoRepository.GetChannelFolderAsync(channel.Id, DownloadFolder, TartubeLibraryFolder());
        }
        catch (Exception ex)
        {
            _logger.LogWarning("The folder of channel {ChannelId} was not found for its own files: {Error}", channel.Id, ex.Message);
            return null;
        }

        return PlaylistFilesIn(channel.Name, channel.DownloadFolder, null, channel.FileNameRules, channel.DownloadProfile);
    }

    private PlaylistFiles? PlaylistFilesOf(Playlist playlist) => playlist.DownloadProfile?.WritePlaylistMetafiles == true
        ? PlaylistFilesIn(playlist.Channel?.Name, playlist.Channel?.DownloadFolder, playlist.DownloadFolder, playlist.FileNameRules, playlist.DownloadProfile)
        : null;

    /// <summary>
    /// The files in the folder downloads of the list go into, or in the folders set for them, with the names set for them.
    /// A file whose folder cannot be made (its drive is not connected) is left out: yt-dlp would end without the list.
    /// </summary>
    private PlaylistFiles? PlaylistFilesIn(string? channelName, string? channelFolder, string? playlistFolder, FileNameRules? ownNames, DownloadProfile? profile)
    {
        var folder = Path.GetDirectoryName(DownloadService.OrganizeOutputPath(
            Path.Combine(DownloadFolder, "list"), DownloadFolder, channelName, channelFolder, playlistFolder));
        if (string.IsNullOrEmpty(folder))
            return null;
        var rules = FileNameTemplate.Resolve(ownNames, profile?.GetFileNameRules(), _settings.Download?.FileNames).Rules;
        return PlaylistFiles.For(folder, _settings.Download, rules, CanWriteIn);
    }

    private bool CanWriteIn(string folder)
    {
        try
        {
            if (DisconnectedDrive.Holds(folder))
            {
                _logger.LogWarning("The list's own files are not written, the drive of their folder is not connected: {Folder}", folder);
                return false;
            }

            Directory.CreateDirectory(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning("The list's own files are not written, their folder is not available: {Folder}, Error={Error}", folder, ex.Message);
            return false;
        }
    }
}
