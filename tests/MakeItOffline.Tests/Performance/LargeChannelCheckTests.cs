using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Abstractions;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Performance;

/// <summary>How long a check takes to go through the list of a very large channel that is already in the library.</summary>
public sealed class LargeChannelCheckTests(ITestOutputHelper output)
{
    private const int Count = 5000;

    [Fact]
    public async Task Check_OfAKnownChannel_ShouldGoThroughItsListQuickly()
    {
        var folder = Directory.CreateTempSubdirectory("jo3ba-check-").FullName;
        var path = Path.Combine(folder, "library.db");
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={path}").Options;
        try
        {
            var factory = new TestDbContextFactory(options);
            var channel = new Channel { Url = "https://www.youtube.com/@large/videos", Name = "Large", IsSubscribed = true };
            await using (var context = factory.CreateDbContext())
            {
                await context.Database.EnsureCreatedAsync();
                await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                context.Channels.Add(channel);
                await context.SaveChangesAsync();
                context.Videos.AddRange(Enumerable.Range(0, Count).Select(i => new Video
                {
                    Url = $"https://www.youtube.com/watch?v=v{i:0000000000}",
                    Title = $"Video number {i}",
                    Description = string.Concat(Enumerable.Repeat("Some words of a description. ", 20)),
                    ChannelId = channel.Id,
                    Status = i % 5 == 0 ? DownloadStatus.Queued : DownloadStatus.Complete,
                    FilePath = i % 5 == 0 ? null : Path.Combine(folder, "Large", $"Video number {i}.mp4"),
                    CreatedAt = DateTime.UtcNow
                }));
                await context.SaveChangesAsync();
                await new LibraryIndexSetup(context).RunAsync();
            }

            var entries = Enumerable.Range(0, Count).Select(i => new VideoData
            {
                ID = $"v{i:0000000000}",
                Title = $"Video number {i}",
                WebpageUrl = $"https://www.youtube.com/watch?v=v{i:0000000000}",
                Duration = 60
            }).ToArray();
            var service = new SubscriptionService(new ChannelRepository(factory), new PlaylistRepository(factory), new VideoRepository(factory),
                new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = folder }, new FakeYtDlpRunner
                {
                    FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { ID = "large", Title = "Large", Entries = entries }))
                });

            var watch = Stopwatch.StartNew();
            var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });
            var each = watch.Elapsed.TotalMilliseconds / Count;

            output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s for {Count} videos, {each:F2} ms each");
            result.ErrorMessage.Should().BeNull();
            result.ExistingVideosSkipped.Should().Be(Count * 4 / 5);

            // The first check also gives every video its place in the list; the next ones find it there
            watch.Restart();
            await service.CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });
            output.WriteLine($"The next check: {watch.Elapsed.TotalSeconds:F1} s, {watch.Elapsed.TotalMilliseconds / Count:F2} ms each");
            each.Should().BeLessThan(5);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, true);
        }
    }
}
