using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models.Import;

/// <summary>What adding one channel or playlist of a list did.</summary>
public enum AddOutcome
{
    /// <summary>A new subscription.</summary>
    Added,
    /// <summary>Its address was added to a channel already in the library.</summary>
    Merged,
    /// <summary>A channel or playlist in the library that was unsubscribed is subscribed again.</summary>
    Resubscribed,
    /// <summary>Already subscribed; nothing changed.</summary>
    AlreadySubscribed,
    /// <summary>Not a web address.</summary>
    Invalid,
    /// <summary>Could not be added.</summary>
    Failed
}

/// <summary>What adding would do to one channel or playlist of a list, before anything is added.</summary>
public enum MatchState
{
    New,
    Merge,
    Resubscribe,
    AlreadySubscribed,
    Invalid
}

/// <summary>One line of the result: the channel or playlist, what happened, and the words for it.</summary>
public sealed record AddManyLine(SubscriptionCandidate Candidate, AddOutcome Outcome, string Message, int? ChannelId = null, int? PlaylistId = null);

/// <summary>What adding a list would do to one of its channels or playlists.</summary>
/// <param name="ExistingName">The channel or playlist in the library it matches.</param>
/// <param name="PossibleDuplicateOf">A channel in the library with the same name that it is not merged with.</param>
public sealed record SubscriptionMatch(SubscriptionCandidate Candidate, MatchState State, string? ExistingName = null, string? PossibleDuplicateOf = null);

/// <summary>
/// The result of adding many channels and playlists at once.
/// </summary>
public sealed class AddManyResult
{
    public AddManyResult(IReadOnlyList<AddManyLine> lines, bool wasCancelled, Task? metadataFetch = null)
    {
        Lines = lines;
        WasCancelled = wasCancelled;
        MetadataFetch = metadataFetch ?? Task.CompletedTask;
    }

    public IReadOnlyList<AddManyLine> Lines { get; }

    /// <summary>The list was stopped before its end; what was added before stays.</summary>
    public bool WasCancelled { get; }

    /// <summary>Fetching the names and pictures of the new channels and playlists, which goes on after this result.</summary>
    public Task MetadataFetch { get; }

    public int Added => Count(AddOutcome.Added);
    public int Merged => Count(AddOutcome.Merged);
    public int Resubscribed => Count(AddOutcome.Resubscribed);
    public int AlreadySubscribed => Count(AddOutcome.AlreadySubscribed);
    public int Invalid => Count(AddOutcome.Invalid);
    public int Failed => Invalid + Count(AddOutcome.Failed);

    /// <summary>The new channels, in the order of the list.</summary>
    public IReadOnlyList<int> AddedChannelIds =>
        Lines.Where(l => l.Outcome == AddOutcome.Added && l.ChannelId != null).Select(l => l.ChannelId!.Value).ToList();

    /// <summary>One line, e.g. "12 added, 2 merged into existing channels, 1 already subscribed, 1 not a valid URL".</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Added > 0) parts.Add(Loc.F("AddMany.Added", Added));
            if (Merged > 0) parts.Add(Loc.F("AddMany.MergedIntoExistingChannels", Merged));
            if (Resubscribed > 0) parts.Add(Loc.F("AddMany.SubscribedAgain", Resubscribed));
            if (AlreadySubscribed > 0) parts.Add(Loc.F("AddMany.AlreadySubscribed", AlreadySubscribed));
            if (Invalid > 0) parts.Add(Loc.F("AddMany.NotAValidURL", Invalid));
            if (Count(AddOutcome.Failed) > 0) parts.Add(Loc.F("AddMany.Failed", Count(AddOutcome.Failed)));
            var summary = parts.Count == 0 ? Loc.T("AddMany.NothingAdded") : Loc.Join(", ", parts);
            return WasCancelled ? Loc.Together(summary, Loc.T("AddMany.Stopped")) : summary;
        }
    }

    /// <summary>One line per channel or playlist.</summary>
    public string Details => string.Join(Environment.NewLine, Lines.Select(l => l.Message));

    private int Count(AddOutcome outcome) => Lines.Count(l => l.Outcome == outcome);
}
