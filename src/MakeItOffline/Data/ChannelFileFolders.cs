using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>Recognizes channel folders across library roots without accessing the drives.</summary>
internal sealed class ChannelFileFolders
{
    // yt-dlp's default filename ends with the video ID in brackets.
    private static readonly Regex IdInName = new(@"\[([A-Za-z0-9_-]{6,})\]\s*$", RegexOptions.Compiled);
    private readonly Dictionary<string, HashSet<int>> _owners = new(StringComparer.OrdinalIgnoreCase);

    internal static string? IdFromFileName(string file) =>
        IdInName.Match(Path.GetFileNameWithoutExtension(file)) is { Success: true } match ? match.Groups[1].Value : null;

    public bool HasConflictingLink(string file, int channelId, string url) =>
        BelongsToAnotherChannel(file, channelId) &&
        (IdFromFileName(file) is not { } id || id != DuplicateDetectionService.ExtractId(url));

    public static async Task<ChannelFileFolders> LoadAsync(MakeItOfflineDbContext context, CancellationToken token = default)
    {
        var folders = new ChannelFileFolders();
        var channels = await context.Channels.Select(c => new { c.Id, c.Name, c.DownloadFolder }).ToListAsync(token);
        foreach (var channel in channels)
        {
            folders.Add(DownloadService.SanitizeFolderName(channel.Name), channel.Id);
            if (!string.IsNullOrWhiteSpace(channel.DownloadFolder))
                folders.Add(Path.TrimEndingDirectorySeparator(channel.DownloadFolder), channel.Id);
        }
        return folders;
    }

    private void Add(string folder, int channelId)
    {
        if (!_owners.TryGetValue(folder, out var owners))
            _owners[folder] = owners = [];
        owners.Add(channelId);
    }

    public bool BelongsToAnotherChannel(string file, int channelId)
    {
        // An explicit location takes precedence over a name. A shared folder can hold either channel.
        for (var folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            if (_owners.TryGetValue(folder, out var owners) || _owners.TryGetValue(Path.GetFileName(folder), out owners))
                return !owners.Contains(channelId);
        }
        return false;
    }
}
