using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Services;
using Microsoft.EntityFrameworkCore;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Helpers;

/// <summary>
/// A download service on a library database of its own, with a fake yt-dlp whose command lines are kept as they were when
/// each run started (the service changes its options for the next run).
/// </summary>
internal sealed class DownloadHarness : IAsyncDisposable
{
    public const string Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa";
    public const string Route = "vpn";
    public const string RouteAddress = "socks5h://127.0.0.1:1080";

    private DownloadHarness(string folder)
    {
        Folder = folder;
        Factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={folder}.db;Pooling=False").Options);
        Videos = new VideoRepository(Factory);
        Settings = new AppSettings
        {
            DownloadFolder = folder,
            FFmpegPath = "ffmpeg-missing",
            DelayBetweenDownloadsMs = 0,
            VpnGateways = $"{Route}={RouteAddress}"
        };
        Settings.Download.DownloadDubs = false;
        Settings.Pacing.MaxRetries = 0;
        Details = new VideoData { ID = "aaaaaaaaaaa", Title = "Video" };
        Runner.FetchHandler = (_, options, _) =>
        {
            Fetches.Add(ProfileValidator.Tokenize(options!.ToString()));
            return Task.FromResult(new RunResult<VideoData>(true, [], Details));
        };
        Runner.DownloadHandler = (_, _, output, _, options) =>
        {
            Downloads.Add(ProfileValidator.Tokenize(options!.ToString()));
            return Task.FromResult(Download!(Downloads.Count, options, output));
        };
        Download = (_, options, _) =>
        {
            var file = options.Output!.Replace("%(title)s", "Video", StringComparison.Ordinal).Replace("%(ext)s", "mp4", StringComparison.Ordinal);
            File.WriteAllBytes(file, new byte[16]);
            return new RunResult<string>(true, [], file);
        };
    }

    public string Folder { get; }
    public TestDbContextFactory Factory { get; }
    public VideoRepository Videos { get; }
    public AppSettings Settings { get; }
    public FakeYtDlpRunner Runner { get; } = new();
    public TestLoggerService Logger { get; } = new();
    public VideoData Details { get; set; }
    public List<IReadOnlyList<string>> Fetches { get; } = [];
    public List<IReadOnlyList<string>> Downloads { get; } = [];
    public TerminalInstance Terminal { get; } = new() { Title = "Test" };

    /// <summary>What a run of yt-dlp does: its number from 1, its options and where it prints.</summary>
    public Func<int, OptionSet, IProgress<string>?, RunResult<string>> Download { get; set; }

    /// <summary>Cuts videos; none in most tests.</summary>
    public IVideoCutService? CutService { get; set; }

    /// <summary>Sees each download before it starts.</summary>
    public Action<DownloadItem>? Started { get; set; }

    public static async Task<DownloadHarness> CreateAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Harness", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var harness = new DownloadHarness(folder);
        await using var context = harness.Factory.CreateDbContext();
        await context.Database.EnsureCreatedAsync();
        return harness;
    }

    public DownloadService Service() => new(Settings, Videos, Logger, null, Runner, null)
    {
        OldCopies = new RedownloadKeeper(Factory, Videos, Logger, () => Folder),
        TartubeLibraryFolder = () => null,
        CutService = CutService
    };

    public async Task<DownloadItem> RunAsync(DownloadProfile? profile = null, string? route = null, string url = Url, string? fileName = null,
        string? sections = null, CancellationToken token = default)
    {
        if (profile is { Id: 0 })
        {
            await using var context = Factory.CreateDbContext();
            context.Add(profile);
            await context.SaveChangesAsync();
        }

        var item = new DownloadItem { Url = url, VpnRoute = route ?? VpnRoutes.Direct, FileName = fileName, DownloadSections = sections };
        Started?.Invoke(item);
        await Service().DownloadVideoAsync(item, profile, Terminal, token);
        return item;
    }

    /// <summary>The value yt-dlp ends up with for an option: the last one, by any of its spellings.</summary>
    public static string? Last(IReadOnlyList<string> arguments, params string[] spellings)
    {
        for (var index = arguments.Count - 2; index >= 0; index--)
        {
            if (spellings.Contains(arguments[index], StringComparer.Ordinal))
                return arguments[index + 1];
        }

        return null;
    }

    public static IReadOnlyList<string> All(IReadOnlyList<string> arguments, params string[] spellings) =>
        Enumerable.Range(0, Math.Max(0, arguments.Count - 1)).Where(i => spellings.Contains(arguments[i], StringComparer.Ordinal))
            .Select(i => arguments[i + 1]).ToList();

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(Folder, true);
            File.Delete(Folder + ".db");
        }
        catch (IOException)
        {
            // Still open somewhere: the test's temporary folder is removed later
        }

        return ValueTask.CompletedTask;
    }
}
