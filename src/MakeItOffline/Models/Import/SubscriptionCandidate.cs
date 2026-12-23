using System.Collections.Generic;

namespace MakeItOffline.Avalonia.Models.Import;

/// <summary>Whether a subscription is a channel or a playlist.</summary>
public enum SubscriptionKind
{
    Channel,
    Playlist
}

/// <summary>
/// One channel or playlist read from a subscription list or pasted into + Add.
/// </summary>
/// <param name="Kind">Channel or playlist.</param>
/// <param name="Url">Its address; YouTube channel addresses are in their canonical form.</param>
/// <param name="ChannelId">The YouTube channel ID (<c>UC…</c>) when known.</param>
/// <param name="Title">The name the list gives it, when it gives one.</param>
/// <param name="LineNumber">The line of the list it was read from; 0 when it did not come from a file.</param>
public sealed record SubscriptionCandidate(
    SubscriptionKind Kind,
    string Url,
    string? ChannelId = null,
    string? Title = null,
    int LineNumber = 0)
{
    /// <summary>The name the user gives it, shown instead of the site's; null keeps the site's.</summary>
    public string? CustomName { get; init; }

    /// <summary>The library folder it is put into; null puts it in none.</summary>
    public int? LibraryFolderId { get; init; }
}

/// <summary>A line of a subscription list that is neither a channel nor a playlist.</summary>
public sealed record UnreadableLine(int LineNumber, string Text);

/// <summary>What a subscription list holds: the channels and playlists, and the lines that could not be read.</summary>
public sealed record SubscriptionList(IReadOnlyList<SubscriptionCandidate> Candidates, IReadOnlyList<UnreadableLine> Unreadable);
