using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// The order in which a check reads the items of a channel or playlist, like Tartube's playlist_reverse and
/// playlist_random. The order is chosen in the download profile of the channel or playlist. yt-dlp first takes the
/// items of the playlist range (<see cref="PlaylistRange"/>), then puts them in this order, so "at most N new
/// videos per check" takes the oldest ones with <see cref="Reverse"/> and any of them with <see cref="Random"/>.
/// </summary>
public enum PlaylistOrder
{
    /// <summary>As the site lists them: the newest video of a channel first.</summary>
    Normal = 0,

    /// <summary>Last item first (yt-dlp --playlist-reverse): the oldest video of a channel first.</summary>
    Reverse = 1,

    /// <summary>In a random order (yt-dlp --playlist-random).</summary>
    Random = 2
}

/// <summary>Reads and applies <see cref="PlaylistOrder"/>.</summary>
public static class PlaylistOrders
{
    /// <summary>The order of a profile; Normal without one.</summary>
    public static PlaylistOrder Of(DownloadProfile? profile) => profile?.PlaylistOrder ?? PlaylistOrder.Normal;

    /// <summary>The order a check of the channel uses: its download profile's.</summary>
    public static PlaylistOrder For(Channel channel) => Of(channel.DownloadProfile);

    /// <summary>The order a check of the playlist uses: its download profile's.</summary>
    public static PlaylistOrder For(Playlist playlist) => Of(playlist.DownloadProfile);

    /// <summary>The yt-dlp option of the order, or null for <see cref="PlaylistOrder.Normal"/>.</summary>
    public static string? Flag(PlaylistOrder order) => order switch
    {
        PlaylistOrder.Reverse => "--playlist-reverse",
        PlaylistOrder.Random => "--playlist-random",
        _ => null
    };

    /// <summary>Asks yt-dlp for the items in this order. Normal adds nothing.</summary>
    public static void ApplyTo(OptionSet options, PlaylistOrder order)
    {
        if (Flag(order) is { } flag)
            options.AddCustomOption(flag, true);
    }

    /// <summary>
    /// The "stop after N known videos" limit a check of a channel uses: it counts on the newest videos coming first,
    /// so it is off (0) when the items come in another order.
    /// </summary>
    public static int KnownVideoLimit(int setting, PlaylistOrder order) => order == PlaylistOrder.Normal ? setting : 0;

    /// <summary>The order in the interface language.</summary>
    public static string Label(PlaylistOrder order) => order switch
    {
        PlaylistOrder.Reverse => Loc.T("PlaylistOrder.Reverse"),
        PlaylistOrder.Random => Loc.T("PlaylistOrder.Random"),
        _ => Loc.T("PlaylistOrder.Normal")
    };
}

/// <summary>A playlist order as the profile editor lists it.</summary>
public sealed record PlaylistOrderOption(PlaylistOrder Order, string Label) : ShownRecord
{
    public override string ToString() => Label;
}
