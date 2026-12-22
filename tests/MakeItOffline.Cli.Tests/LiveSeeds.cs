using System;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Livestreams and channels that tests put into the scratch database, and the fake streams' states.
/// </summary>
internal static class LiveSeeds
{
    /// <summary>Moves a fake stream on, e.g. to "is_live" or "was_live".</summary>
    public static async Task SetLiveStateAsync(AppFixture app, string id, string state)
    {
        var lines = File.Exists(app.LiveStateFile)
            ? (await File.ReadAllLinesAsync(app.LiveStateFile)).Where(l => !l.StartsWith(id + "=", StringComparison.Ordinal)).ToList()
            : [];
        lines.Add($"{id}={state}");
        await File.WriteAllLinesAsync(app.LiveStateFile, lines);
    }

    /// <summary>A video the library knows as a livestream, without a channel. Returns its title.</summary>
    public static async Task<string> AddLivestreamAsync(AppFixture app, string id, VideoLiveStatus status, Action<Video>? change = null)
    {
        await using var context = app.OpenDatabase();
        var title = $"Fake video {id}";
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = title,
            Status = DownloadStatus.Queued,
            LiveStatus = status,
            LiveStatusChangedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        change?.Invoke(video);
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return title;
    }

    /// <summary>A subscribed channel, checked just now, with one video that is not downloaded.</summary>
    public static async Task AddChannelWithVideoAsync(AppFixture app, string channelName, string videoId)
    {
        await using var context = app.OpenDatabase();
        var channel = new Channel
        {
            Url = $"https://www.youtube.com/@{videoId}",
            Name = channelName,
            IsSubscribed = true,
            LastChecked = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        context.Channels.Add(channel);
        context.Videos.Add(new Video
        {
            Url = $"https://www.youtube.com/watch?v={videoId}",
            Title = $"Video of {channelName}",
            Channel = channel,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }

    /// <summary>Removes the videos whose address contains the text, and their files.</summary>
    public static async Task ForgetVideosAtAsync(AppFixture app, string text)
    {
        await using var context = app.OpenDatabase();
        var videos = await context.Videos.Where(v => v.Url.Contains(text)).ToListAsync();
        foreach (var file in videos.Select(v => v.FilePath).Where(f => !string.IsNullOrEmpty(f) && File.Exists(f)))
            File.Delete(file!);
        await context.Videos.Where(v => v.Url.Contains(text)).ExecuteDeleteAsync();
    }

    /// <summary>
    /// Stops watching the upcoming and live streams of the channels whose address contains the text, so the watcher
    /// leaves them alone in later tests.
    /// </summary>
    public static async Task StopWatchingAsync(AppFixture app, string channelText)
    {
        await using var context = app.OpenDatabase();
        await context.Videos
            .Where(v => v.Channel != null && v.Channel.Url.Contains(channelText)
                        && (v.LiveStatus == VideoLiveStatus.Upcoming || v.LiveStatus == VideoLiveStatus.Live || v.LiveStatus == VideoLiveStatus.PostLive))
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.LiveStatus, VideoLiveStatus.NotLive));
    }

    /// <summary>The video at this ID, from the scratch database.</summary>
    public static async Task<Video?> FindAsync(AppFixture app, string id)
    {
        await using var context = app.OpenDatabase();
        return await context.Videos.AsNoTracking().Include(v => v.Channel).FirstOrDefaultAsync(v => v.Url.EndsWith("v=" + id));
    }
}
