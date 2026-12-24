using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Lists inside the list of a channel or playlist, such as the albums on an artist's page.</summary>
public partial class SubscriptionService
{
    /// <summary>
    /// The videos of one check: a list among them is read when the check comes to it, and its videos take its place.
    /// One level deep. A list that cannot be read is left out, and so is one inside such a list.
    /// </summary>
    /// <param name="starts">Where the entries of each address start; moved along when a list has more or fewer videos than one.</param>
    /// <param name="full">Whether the check takes no more new videos; asked before a list is read.</param>
    private sealed class NestedLists(
        SubscriptionService service, IReadOnlyList<VideoData> entries, int[] starts, KnownVideoLimit limit, string? vpnRoute,
        Func<bool> full, Action<string>? log, CancellationToken cancellationToken)
    {
        /// <summary>After this many lists in a row that could not be read, the others are not tried.</summary>
        private const int MaxFailures = 3;

        private readonly HashSet<VideoData> _read = [];
        private readonly List<VideoData> _videos = [];
        private HashSet<string>? _seen;
        private int _failures;

        /// <summary>The videos known to be listed.</summary>
        public IReadOnlyList<VideoData> Listed => entries.Where(entry => !SubscriptionEntries.IsList(entry)).Concat(_videos).ToList();

        /// <summary>How many entries the check goes through, as far as it is known.</summary>
        public int Total { get; private set; }

        /// <summary>The check's errors, with one more when the videos of a list are not known: they can still be listed.</summary>
        public string[]? Errors(string[]? errorOutput) =>
            entries.Any(entry => SubscriptionEntries.IsList(entry) && !_read.Contains(entry))
                ? [.. errorOutput ?? [], "ERROR: Not every list in this list was read"]
                : errorOutput;

        public async IAsyncEnumerable<VideoData> ReadAsync(int max)
        {
            var position = 0;
            Total = Math.Min(entries.Count, max);
            foreach (var entry in entries.Take(max))
            {
                if (!SubscriptionEntries.IsList(entry))
                {
                    position++;
                    yield return entry;
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<VideoData> videos = [];
                if (limit.ShouldRead(position))
                {
                    if (full())
                        yield break;
                    videos = await OpenAsync(entry);
                }

                Total += videos.Count - 1;
                for (var i = 0; i < starts.Length; i++)
                {
                    if (starts[i] > position)
                        starts[i] += videos.Count - 1;
                }

                foreach (var video in videos)
                {
                    position++;
                    yield return video;
                }
            }
        }

        /// <summary>The videos of a list; the entry itself when it is a video after all.</summary>
        private async Task<IReadOnlyList<VideoData>> OpenAsync(VideoData list)
        {
            var name = list.Title ?? list.ID ?? list.WebpageUrl;
            if (string.IsNullOrEmpty(list.WebpageUrl) || _failures >= MaxFailures)
            {
                log?.Invoke($"  Skipped list, not read: {name}");
                return [];
            }

            var fetched = await service.FetchThroughRouteAsync(list.WebpageUrl, vpnRoute,
                route => service.CreateFetchOptions(route), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!fetched.Success || fetched.Data == null)
            {
                _failures++;
                log?.Invoke($"  Skipped list, it could not be read: {name} - {GetCheckError(fetched.ErrorOutput)}");
                service._logger.LogWarning("List inside a list could not be read: Url={Url}, Error={Error}", list.WebpageUrl, GetCheckError(fetched.ErrorOutput));
                return [];
            }

            _failures = 0;
            if (fetched.Data.Entries == null || fetched.Data.ResultType == MetadataType.MultiVideo)
            {
                // The others of the same kind are videos too, so they are not read to find out
                foreach (var same in entries.Where(entry => SubscriptionEntries.IsList(entry) && KindOf(entry) == KindOf(list)).ToList())
                    same.ResultType = MetadataType.Video;
                return [list];
            }

            var found = ChannelTabLists.Of(fetched.Data).SelectMany(tab => tab).ToList();
            var inside = found.Where(SubscriptionEntries.IsList).ToList();
            foreach (var inner in inside)
                log?.Invoke($"  Skipped list inside the list {name}: {inner.Title ?? inner.ID}");
            // A video can be on the page itself, or in more than one of its lists
            _seen ??= entries.Where(entry => !SubscriptionEntries.IsList(entry)).Select(entry => SubscriptionEntries.KeyOf(entry.WebpageUrl))
                .ToHashSet(StringComparer.Ordinal);
            var videos = found.Where(entry => !SubscriptionEntries.IsList(entry) &&
                (string.IsNullOrEmpty(entry.WebpageUrl) || _seen.Add(SubscriptionEntries.KeyOf(entry.WebpageUrl)))).ToList();
            _videos.AddRange(videos);
            if (inside.Count == 0 && IsWholeList(PlaylistRange.None, fetched.ErrorOutput))
                _read.Add(list);
            log?.Invoke($"  List {name}: {videos.Count} videos");
            service._logger.LogInformation("List inside a list read: Url={Url}, Videos={Count}", list.WebpageUrl, videos.Count);
            return videos;
        }

        private static string KindOf(VideoData entry) =>
            string.IsNullOrEmpty(entry.ExtractorKey) ? new Uri(entry.WebpageUrl).Host : entry.ExtractorKey;
    }
}
