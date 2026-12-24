using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The comment threads in the database (DL27, Tartube's <c>store_comments_in_db</c>): one compressed row per video, as
/// some videos have tens of thousands of comments.
/// </summary>
internal static class CommentThreads
{
    /// <summary>
    /// Whether the check of a single video and Refresh metadata fetch its comments too: downloads do, or checks do. They
    /// write no file, so only when the database keeps them.
    /// </summary>
    public static bool WantedByChecks(AppSettings settings) =>
        WantedByListChecks(settings) || settings.Download is { StoreComments: true, WriteComments: true };

    /// <summary>Whether the check of a channel or playlist also gets the comments of its videos, one request each.</summary>
    public static bool WantedByListChecks(AppSettings settings) => settings.Download is { StoreComments: true, CheckComments: true };

    public static byte[] Pack(IReadOnlyList<VideoComment> comments)
    {
        using var packed = new MemoryStream();
        using (var brotli = new BrotliStream(packed, CompressionLevel.Fastest))
            JsonSerializer.Serialize(brotli, comments);
        return packed.ToArray();
    }

    public static IReadOnlyList<VideoComment> Unpack(byte[] data)
    {
        using var brotli = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<List<VideoComment>>(brotli) ?? [];
    }

    /// <summary>The kept thread of a video, or null when there is none.</summary>
    public static async Task<IReadOnlyList<VideoComment>?> LoadAsync(MakeItOfflineDbContext context, int videoId, CancellationToken cancellationToken)
    {
        var data = await context.VideoCommentThreads.AsNoTracking().Where(t => t.VideoId == videoId).Select(t => t.Data)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return data == null ? null : Unpack(data);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or JsonException)
        {
            LoggerService.ForContext<VideoCommentThread>().LogWarning("The kept comments of video {VideoId} cannot be read: {Error}", videoId, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Keeps a video's comments in place of its old ones; no comments keep the old ones, as in Tartube. Written at once
    /// and in one statement: downloads, checks and the search index can store at the same time. Returns whether there was
    /// something to keep.
    /// </summary>
    public static async Task<bool> StoreAsync(MakeItOfflineDbContext context, int videoId, IReadOnlyList<VideoComment> comments,
        CancellationToken cancellationToken)
    {
        if (comments.Count == 0)
            return false;

        return await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO VideoCommentThreads (VideoId, Data, CommentCount, StoredAt)
            SELECT {videoId}, {Pack(comments)}, {comments.Count}, {DateTime.UtcNow} WHERE EXISTS (SELECT 1 FROM Videos WHERE Id = {videoId})
            ON CONFLICT (VideoId) DO UPDATE SET Data = excluded.Data, CommentCount = excluded.CommentCount, StoredAt = excluded.StoredAt
            """, cancellationToken).ConfigureAwait(false) > 0;
    }
}
