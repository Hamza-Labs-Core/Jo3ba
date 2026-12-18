using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.Services;

/// <summary>The addresses of a channel (all of them) or a playlist.</summary>
public sealed record SourceUrls(SourceKind Kind, int Id, string Name, IReadOnlyList<string> Urls);

/// <summary>What a search and replace makes of one channel's or playlist's addresses; Problem says why it cannot be saved.</summary>
public sealed record SourceUrlChange(SourceKind Kind, int Id, string Name, IReadOnlyList<string> Before, IReadOnlyList<string> After, string? Problem)
{
    public bool CanApply => Problem == null;
}

/// <summary>
/// Search and replace in the addresses of many channels and playlists at once, as Tartube's "Search and replace" of
/// URLs in its system preferences: plain text or a regular expression, a preview first, then one save that can be
/// undone.
/// </summary>
public sealed class SourceUrlReplace
{
    /// <summary>How long a regular expression may take on one address.</summary>
    internal static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public SourceUrlReplace(IDbContextFactory<MakeItOfflineDbContext> contextFactory, ILoggerService? logger = null)
    {
        _contextFactory = contextFactory;
        _logger = logger ?? LoggerService.ForContext<SourceUrlReplace>();
    }

    public static SourceUrlReplace Default => new(
        App.ServiceProvider?.GetService<IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory());

    /// <summary>Why the search cannot run (an empty search, a wrong regular expression), or null when it can.</summary>
    public static string? WhyCannotSearch(string? find, bool regex)
    {
        if (string.IsNullOrEmpty(find))
            return Loc.T("UrlReplace.EnterSearch");
        if (!regex)
            return null;
        try
        {
            _ = new Regex(find, RegexOptions.None, MatchTimeout);
            return null;
        }
        catch (ArgumentException ex)
        {
            return Loc.F("UrlReplace.BadRegex", ex.Message);
        }
    }

    /// <summary>Whether an address can be saved: an absolute http or https address.</summary>
    internal static bool IsWebAddress(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// What the search makes of each channel's and playlist's addresses: only those that change are listed. A change that
    /// would leave a wrong or empty address carries the reason in <see cref="SourceUrlChange.Problem"/>.
    /// </summary>
    public static IReadOnlyList<SourceUrlChange> Preview(IEnumerable<SourceUrls> sources, string find, string replace,
        bool regex, bool matchCase)
    {
        if (WhyCannotSearch(find, regex) != null)
            return [];

        replace ??= string.Empty;
        var pattern = regex
            ? new Regex(find, matchCase ? RegexOptions.None : RegexOptions.IgnoreCase, MatchTimeout)
            : new Regex(Regex.Escape(find), matchCase ? RegexOptions.None : RegexOptions.IgnoreCase, MatchTimeout);
        // Plain text: "$" in the replacement is text, not a group
        var replacement = regex ? replace : replace.Replace("$", "$$");

        var changes = new List<SourceUrlChange>();
        foreach (var source in sources)
        {
            List<string> after;
            string? problem = null;
            try
            {
                after = source.Urls.Select(url => pattern.Replace(url, replacement).Trim()).ToList();
            }
            catch (RegexMatchTimeoutException)
            {
                changes.Add(new SourceUrlChange(source.Kind, source.Id, source.Name, source.Urls, source.Urls, Loc.T("UrlReplace.TooSlow")));
                continue;
            }

            if (after.SequenceEqual(source.Urls, StringComparer.Ordinal))
                continue;

            if (after.FirstOrDefault(url => !IsWebAddress(url)) is { } wrong)
                problem = Loc.F("UrlReplace.NotAWebAddress", wrong);
            changes.Add(new SourceUrlChange(source.Kind, source.Id, source.Name, source.Urls, after, problem));
        }

        return changes;
    }

    /// <summary>The addresses of every channel and playlist.</summary>
    public async Task<IReadOnlyList<SourceUrls>> ReadAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var channels = await context.Channels.AsNoTracking().ToListAsync();
        var playlists = await context.Playlists.AsNoTracking().ToListAsync();
        return channels.Select(c => new SourceUrls(SourceKind.Channel, c.Id, c.DisplayName, c.AllUrls))
            .Concat(playlists.Select(p => new SourceUrls(SourceKind.Playlist, p.Id, p.DisplayName, [p.Url])))
            .ToList();
    }

    /// <summary>
    /// Saves the chosen changes in one go (all or none). Returns the addresses they had, for <see cref="UndoAsync"/>.
    /// A change with a problem is refused.
    /// </summary>
    public async Task<IReadOnlyList<SourceUrls>> ApplyAsync(IReadOnlyList<SourceUrlChange> changes)
    {
        if (changes.FirstOrDefault(c => !c.CanApply) is { } refused)
            throw new ArgumentException(refused.Problem, nameof(changes));

        var saved = await WriteAsync(changes.Select(c => new SourceUrls(c.Kind, c.Id, c.Name, c.After)));
        _logger.LogInformation("URL search and replace: {Count} channels and playlists changed: {@Changes}", saved.Count,
            changes.Select(c => new { c.Kind, c.Id, Before = string.Join(" | ", c.Before), After = string.Join(" | ", c.After) }));
        return saved;
    }

    /// <summary>Puts back the addresses <see cref="ApplyAsync"/> returned.</summary>
    public async Task UndoAsync(IReadOnlyList<SourceUrls> before)
    {
        await WriteAsync(before);
        _logger.LogInformation("URL search and replace undone for {Count} channels and playlists", before.Count);
    }

    /// <summary>Writes the addresses, all in one save; returns what each had before.</summary>
    private async Task<IReadOnlyList<SourceUrls>> WriteAsync(IEnumerable<SourceUrls> urls)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var before = new List<SourceUrls>();
        foreach (var item in urls)
        {
            if (item.Urls.Count == 0)
                continue;
            if (item.Kind == SourceKind.Channel)
            {
                if (await context.Channels.FirstOrDefaultAsync(c => c.Id == item.Id) is not { } channel)
                    continue;
                before.Add(new SourceUrls(SourceKind.Channel, channel.Id, channel.DisplayName, channel.AllUrls));
                channel.Url = item.Urls[0];
                channel.ExtraUrls = item.Urls.Count > 1 ? string.Join("\n", item.Urls.Skip(1)) : null;
            }
            else
            {
                if (await context.Playlists.FirstOrDefaultAsync(p => p.Id == item.Id) is not { } playlist)
                    continue;
                before.Add(new SourceUrls(SourceKind.Playlist, playlist.Id, playlist.DisplayName, [playlist.Url]));
                playlist.Url = item.Urls[0];
            }
        }

        await context.SaveChangesAsync();
        return before;
    }
}
