using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A video a check found in a list, and the date the list gave for it, if any.</summary>
public sealed record ListedVideo(int VideoId, DateTime? Date);

/// <summary>What the library sorts a found video by. See <see cref="Video.ListedDate"/> and <see cref="Video.ListRank"/>.</summary>
public sealed record ListPlace(int VideoId, DateTime? UploadDate, DateTime? ListedDate, long? ListRank, DateTime CreatedAt);

/// <summary>
/// The order in which a site lists a channel's videos. A quick list has no exact upload dates and is stored from the
/// newest video to the oldest, so without this the library would show the videos of a check oldest first. Each
/// address of a channel (videos, streams, shorts) is a list of its own.
/// </summary>
internal sealed class ChannelListOrder
{
    /// <summary>Videos stored closer together than this were found by the same check.</summary>
    private static readonly TimeSpan SameCheck = TimeSpan.FromMinutes(1);

    private readonly PlaylistOrder _order;
    private readonly IReadOnlyList<int> _starts;
    private readonly int? _channelId;
    private readonly List<(int Index, ListedVideo Video)> _found = [];

    /// <param name="order">The order the check read the items in.</param>
    /// <param name="starts">Where the entries of each address start.</param>
    /// <param name="channelId">The channel. A video that is in another one (moved there by hand) keeps the place it has in that one's list.</param>
    public ChannelListOrder(PlaylistOrder order, IReadOnlyList<int> starts, int? channelId = null)
    {
        _channelId = channelId;
        _order = order;
        _starts = starts;
    }

    public void Found(int index, Video video, VideoData entry)
    {
        if (_channelId == null || video.ChannelId == null || video.ChannelId == _channelId)
            _found.Add((index, new ListedVideo(video.Id, DateOf(entry))));
    }

    /// <summary>The found videos of each address, newest first; nothing when the check read them in a random order.</summary>
    public IReadOnlyList<IReadOnlyList<ListedVideo>> NewestFirst()
    {
        if (_order == PlaylistOrder.Random)
            return [];
        var seen = new HashSet<int>();
        return _found
            .GroupBy(item => _starts.Count(start => start <= item.Index))
            .Select(address => address.Select(item => item.Video).Where(video => seen.Add(video.VideoId)))
            .Select(videos => (IReadOnlyList<ListedVideo>)(_order == PlaylistOrder.Reverse ? videos.Reverse() : videos).ToList())
            .Where(videos => videos.Count > 0)
            .ToList();
    }

    /// <summary>
    /// The day a list gives for a video: about when it was uploaded ("3 years ago"), or today for a stream that has
    /// not started. Null when the list says nothing, as for YouTube Shorts.
    /// </summary>
    internal static DateTime? DateOf(VideoData entry)
    {
        var date = entry.Timestamp ?? entry.ReleaseTimestamp;
        if (date is not { } found)
            return null;
        if (found.Kind == DateTimeKind.Local)
            found = found.ToUniversalTime();
        var today = DateTime.UtcNow.Date;
        return found.Date > today ? today : found.Date;
    }

    /// <summary>
    /// Places the videos of one list so that they sort in its order. Only what is missing or contradicts the list
    /// changes, so checking an unchanged list changes nothing.
    /// </summary>
    /// <param name="stored">What the library has, newest first as in the list.</param>
    /// <param name="listed">The date the list gives for each of them.</param>
    /// <param name="newestRank">A rank above every rank given before.</param>
    internal static IReadOnlyList<ListPlace> Arrange(IReadOnlyList<ListPlace> stored, IReadOnlyList<DateTime?> listed, long newestRank)
    {
        var placed = stored.ToArray();

        // From the oldest up, ranks that already rise stay; everything above them gets a new one
        var ranked = placed.Length;
        while (ranked > 0 && placed[ranked - 1].ListRank is { } rank &&
               (ranked == placed.Length || rank > placed[ranked].ListRank))
            ranked--;

        // A list sorted some other way (by popularity, say) tells nothing about the dates of its neighbours
        var known = listed.OfType<DateTime>().ToList();
        var byDate = known.Zip(known.Skip(1)).All(pair => pair.First >= pair.Second);

        DateTime? newer = null;
        for (var i = 0; i < placed.Length; i++)
        {
            var place = placed[i];
            if (place.UploadDate == null)
            {
                // A list rounds ages down, so of two dates the earlier one is closer, and no video is newer
                // than the one above it
                var date = Earlier(place.ListedDate, listed[i]);
                if (date != null && byDate)
                    date = Earlier(date, newer);
                place = place with { ListedDate = date };
            }

            newer = place.UploadDate ?? place.ListedDate ?? newer;

            if (i < ranked)
                place = place with { ListRank = newestRank - i };

            // Found by the same check, but stored later although it is older
            if (i > 0 && (stored[i].CreatedAt - stored[i - 1].CreatedAt).Duration() <= SameCheck &&
                place.CreatedAt >= placed[i - 1].CreatedAt)
                place = place with { CreatedAt = placed[i - 1].CreatedAt.AddMilliseconds(-1) };
            placed[i] = place;
        }

        return placed;
    }

    private static DateTime? Earlier(DateTime? a, DateTime? b) => a == null ? b : b == null || a < b ? a : b;
}
