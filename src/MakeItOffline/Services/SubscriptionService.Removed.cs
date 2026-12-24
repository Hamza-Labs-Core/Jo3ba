using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Downloaded videos that are gone from the list of their channel or playlist (LI19, Tartube's "Missing videos"): a
/// check that read the whole list marks them as missing (Settings → Subscriptions), and takes the mark away when they
/// are listed again.
/// </summary>
public partial class SubscriptionService
{
    private Task CompareWithListAsync(Channel channel, IReadOnlyCollection<VideoData> entries, string[]? errorOutput, Action<string>? log = null) =>
        CompareWithListAsync(channel.Id, null, channel.Name, PlaylistRange.For(channel), entries, errorOutput, log);

    private Task CompareWithListAsync(Playlist playlist, IReadOnlyCollection<VideoData> entries, string[]? errorOutput, Action<string>? log = null) =>
        CompareWithListAsync(null, playlist.Id, playlist.Name, PlaylistRange.For(playlist), entries, errorOutput, log);

    /// <summary>Never fails a check: a problem is logged.</summary>
    private async Task CompareWithListAsync(int? channelId, int? playlistId, string name, PlaylistRange range,
        IReadOnlyCollection<VideoData> entries, string[]? errorOutput, Action<string>? log)
    {
        try
        {
            // Part of a list says nothing about the videos that are not in it
            var whole = IsWholeList(range, errorOutput);
            if (_settings.TrackRemovedVideos && !whole)
                _logger.LogInformation("Removed videos are not looked for in {Name}: the check did not read its whole list", name);

            var listed = entries.Where(e => !string.IsNullOrEmpty(e.WebpageUrl) && !IsPlaceholder(e))
                .Select(e => SubscriptionEntries.KeyOf(e.WebpageUrl)).ToHashSet(StringComparer.Ordinal);
            DateTime? since = _settings.TrackRemovedWithinDays > 0 ? DateTime.UtcNow.Date.AddDays(-_settings.TrackRemovedWithinDays) : null;
            var (removed, back) = await _videoRepository.CompareWithListAsync(channelId, playlistId, listed,
                _settings.TrackRemovedVideos && whole && listed.Count > 0, since);
            if (removed > 0)
                log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {removed} downloaded videos are no longer listed: marked as missing (their files stay)");
            if (back > 0)
                log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {back} videos marked as missing are listed again");
            if (removed > 0 || back > 0)
                _logger.LogInformation("Compared {Name} with its list: Removed={Removed}, Back={Back}", name, removed, back);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not compare the downloaded videos of {Name} with its list", name);
        }
    }

    /// <summary>Whether a check read every item: no range, no address that failed, and no list yt-dlp gave up on.</summary>
    internal static bool IsWholeList(PlaylistRange range, string[]? errorOutput) =>
        range is { Start: null, End: null, HasItems: false } &&
        errorOutput?.Any(line => line.StartsWith("ERROR", StringComparison.Ordinal) ||
                                 line.Contains("Incomplete", StringComparison.OrdinalIgnoreCase) ||
                                 line.Contains("giving up", StringComparison.OrdinalIgnoreCase)) != true;

    /// <summary>What a playlist lists in place of a deleted or private video.</summary>
    private static bool IsPlaceholder(VideoData entry)
    {
        var title = entry.Title?.Trim();
        return string.Equals(title, "[Deleted video]", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(title, "[Private video]", StringComparison.OrdinalIgnoreCase);
    }
}
