using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data.Repositories;

public partial class VideoRepository
{
    public async Task<bool> HasCommentsAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.VideoCommentThreads.AnyAsync(t => t.VideoId == videoId);
    }

    public async Task<bool> AreCommentsReadAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos.AnyAsync(v => v.Id == videoId && (v.CommentsReadAt != null || context.VideoCommentThreads.Any(t => t.VideoId == v.Id)));
    }

    public async Task<IReadOnlyList<VideoComment>?> GetCommentsAsync(int videoId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await CommentThreads.LoadAsync(context, videoId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SaveCommentsAsync(int videoId, IReadOnlyList<VideoComment> comments, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await context.Videos.Where(v => v.Id == videoId)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.CommentsReadAt, DateTime.UtcNow), cancellationToken).ConfigureAwait(false);
        if (!await CommentThreads.StoreAsync(context, videoId, comments, cancellationToken).ConfigureAwait(false))
            return false;
        // "Search in comments" finds them at once, also for a video without a file
        await CommentSearchIndex.SaveAsync(context, videoId, comments, null, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
