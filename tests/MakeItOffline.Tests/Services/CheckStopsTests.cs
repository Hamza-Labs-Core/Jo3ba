using System;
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
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using Check = MakeItOffline.Tests.Services.SubscriptionServiceTests.ChannelCheck;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// What a check of a channel or playlist does with its profile's --break-on-existing, --break-on-reject and
/// --write-playlist-metafiles, and how videos that rules leave out count towards the known-videos limit (DL31).
/// Entries are named after what they are: "new", "kno" (in the library, not downloaded), "dow" (downloaded), "out" (new,
/// left out by a rule).
/// </summary>
public sealed class CheckStopsTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "CheckStops", Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings;
    private string[] _ids = [];
    private readonly FakeYtDlpRunner _runner;

    public CheckStopsTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(_factory);
        _playlists = new PlaylistRepository(_factory);
        _videos = new VideoRepository(_factory);
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = _folder };
        _runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "List",
                Entries = _ids.Select(id => new VideoData { ID = id, Title = id.StartsWith("out", StringComparison.Ordinal) ? $"Trailer {id}" : $"Video {id}" }).ToArray()
            }))
        };
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        Directory.Delete(_folder, true);
    }

    [Theory]
    [InlineData(true, Check.Background)]
    [InlineData(true, Check.Details)]
    [InlineData(true, Check.Streaming)]
    [InlineData(false, Check.Background)]
    [InlineData(false, Check.Details)]
    [InlineData(false, Check.Streaming)]
    public async Task BreakOnExisting_ShouldStopAtTheFirstDownloadedVideo(bool channel, Check check)
    {
        var id = await SeedAsync(channel, new DownloadProfile { Name = "Stop", BreakOnExisting = true }, "new00000001", "kno00000002", "dow00000003", "new00000004");

        var (found, output) = await CheckAsync(channel, check, id);

        found.Should().Equal("new00000001", "kno00000002");
        if (check != Check.Background)
            output.Should().Contain("Stopped at the first video that is already downloaded (download profile)");
    }

    [Theory]
    [InlineData(true, Check.Background)]
    [InlineData(true, Check.Details)]
    [InlineData(true, Check.Streaming)]
    [InlineData(false, Check.Background)]
    [InlineData(false, Check.Details)]
    [InlineData(false, Check.Streaming)]
    public async Task BreakOnReject_ShouldStopAtTheFirstVideoARuleLeavesOut(bool channel, Check check)
    {
        await AddRuleAsync();
        var id = await SeedAsync(channel, new DownloadProfile { Name = "Stop", BreakOnReject = true }, "new00000001", "dow00000002", "out00000003", "new00000004");

        var (found, output) = await CheckAsync(channel, check, id);

        found.Should().Equal("new00000001", "out00000003");
        if (check != Check.Background)
            output.Should().Contain("Stopped at the first video a rule leaves out (download profile)");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutTheOptions_ShouldReadTheWholeList(bool channel)
    {
        await AddRuleAsync();
        var id = await SeedAsync(channel, new DownloadProfile { Name = "Plain" }, "dow00000001", "out00000002", "new00000003");

        (await CheckAsync(channel, Check.Streaming, id)).Found.Should().Equal("out00000002", "new00000003");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheLimit_ShouldCountVideosThatAreKnownButNotDownloaded(bool channel)
    {
        (_settings.StopCheckAfterKnownVideos, _settings.StopPlaylistCheckAfterKnownVideos) = (2, true);
        var id = await SeedAsync(channel, null, "kno00000001", "new00000002", "kno00000003", "new00000004");

        var (found, output) = await CheckAsync(channel, Check.Streaming, id);

        found.Should().Equal("kno00000001", "new00000002", "kno00000003");
        output.Should().Contain("Stopped after 2 known videos (setting)");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task VideosARuleLeavesOut_ShouldCountOnlyWithTheSwitchOn(bool channel, bool counted)
    {
        (_settings.StopCheckAfterKnownVideos, _settings.StopPlaylistCheckAfterKnownVideos) = (2, true);
        _settings.CountFilteredVideosAsKnown = counted;
        await AddRuleAsync();
        var id = await SeedAsync(channel, null, "out00000001", "out00000002", "new00000003");

        // The second check finds the first check's videos in the library: still not counted with the switch off
        await CheckAsync(channel, Check.Streaming, id);
        var (found, _) = await CheckAsync(channel, Check.Streaming, id);

        found.Should().Equal(counted ? ["out00000001", "out00000002"] : ["out00000001", "out00000002", "new00000003"]);
    }

    [Fact]
    public async Task AnEarlierDownloadRule_ShouldKeepAVideoFromBeingLeftOut()
    {
        await AddRuleAsync(RuleEffect.Download, priority: 10);
        await AddRuleAsync(priority: 1);
        var rules = await new DownloadRuleRepository(_factory).GetEnabledAsync();

        var leftOut = CheckStops.LeftOutBy(rules, new RuleContext(null, null, DateTime.UtcNow, FoundByCheck: true));

        leftOut!(new Video { Url = "u", Title = "Trailer" }).Should().BeFalse("the first rule that matches decides, as in a check");
    }

    [Theory]
    [InlineData(true, Check.Background)]
    [InlineData(true, Check.Details)]
    [InlineData(true, Check.Streaming)]
    [InlineData(false, Check.Background)]
    [InlineData(false, Check.Details)]
    [InlineData(false, Check.Streaming)]
    public async Task WritePlaylistMetafiles_ShouldWriteTheListsOwnFilesIntoItsFolder(bool channel, Check check)
    {
        _settings.Download.WriteThumbnail = false;
        var id = await SeedAsync(channel, new DownloadProfile { Name = "Files", WritePlaylistMetafiles = true }, "new00000001");
        var folder = Path.Combine(_folder, "Own folder");
        await (channel
            ? _context.Channels.ExecuteUpdateAsync(s => s.SetProperty(c => c.DownloadFolder, folder))
            : _context.Playlists.ExecuteUpdateAsync(s => s.SetProperty(p => p.DownloadFolder, folder)));

        var (found, output) = await CheckAsync(channel, check, id);

        found.Should().Equal("new00000001");
        var options = _runner.FetchCalls.Single().Options!;
        foreach (var option in new[] { "--no-simulate", "--skip-download", "--write-playlist-metafiles", "--write-info-json", "--write-description" })
            YtDlpArgs.Count(options, option).Should().Be(1, option);
        YtDlpArgs.Count(options, "--write-thumbnail").Should().Be(0, "Settings do not save thumbnails");
        Path.GetDirectoryName(options.Output).Should().Be(folder);
        Directory.Exists(folder).Should().BeTrue();
        if (check != Check.Background)
            output.Split('\n').First().Should().Contain("--write-playlist-metafiles", "the command shown is the one that runs");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheck_ShouldWriteNoFilesWhenNotAskedOrWhenItsFolderCannotBeMade(bool blocked)
    {
        var file = Path.Combine(_folder, "a file");
        await File.WriteAllTextAsync(file, "in the way");
        var id = await SeedAsync(false, new DownloadProfile { Name = "Files", WritePlaylistMetafiles = blocked }, "new00000001");
        await _context.Playlists.ExecuteUpdateAsync(s => s.SetProperty(p => p.DownloadFolder, Path.Combine(file, "sub")));

        (await CheckAsync(false, Check.Streaming, id)).Found.Should().Equal("new00000001");

        YtDlpArgs.Count(_runner.FetchCalls.Single().Options!, "--no-simulate", "--write-playlist-metafiles", "--write-info-json").Should().Be(0);
    }

    private async Task AddRuleAsync(RuleEffect effect = RuleEffect.Skip, int priority = 1)
    {
        var rule = new DownloadRule { Name = $"Trailers {effect}", IsEnabled = true, Priority = priority, ConditionsJson = "[]", ActionsJson = "{}", CreatedAt = DateTime.UtcNow };
        rule.SetConditions([new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Trailer" }]);
        rule.SetActions(new RuleAction { Effect = effect });
        _context.Add(rule);
        await _context.SaveChangesAsync();
    }

    private async Task<int> SeedAsync(bool channel, DownloadProfile? profile, params string[] ids)
    {
        _ids = ids;
        foreach (var id in ids.Where(i => i[..3] is "kno" or "dow"))
        {
            _context.Add(new Video
            {
                Url = $"https://www.youtube.com/watch?v={id}",
                Title = id,
                Status = id.StartsWith("dow", StringComparison.Ordinal) ? DownloadStatus.Complete : DownloadStatus.Queued,
                CreatedAt = DateTime.UtcNow
            });
        }

        object source = channel
            ? new Channel { Url = "https://www.youtube.com/@stops", Name = "Stops", IsSubscribed = true, WholeListRead = true, DownloadProfile = profile, CreatedAt = DateTime.UtcNow }
            : new Playlist { Url = "https://www.youtube.com/playlist?list=stops", Name = "Stops", IsSubscribed = true, WholeListRead = true, DownloadProfile = profile, CreatedAt = DateTime.UtcNow };
        _context.Add(source);
        await _context.SaveChangesAsync();
        return source is Channel c ? c.Id : ((Playlist)source).Id;
    }

    private async Task<(string[] Found, string Output)> CheckAsync(bool channel, Check check, int id)
    {
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, _runner, ruleRepository: new DownloadRuleRepository(_factory));
        var output = new System.Collections.Generic.List<string>();
        var videos = (channel, check) switch
        {
            (true, Check.Background) => await service.CheckChannelForNewVideosAsync(id),
            (false, Check.Background) => await service.CheckPlaylistForNewVideosAsync(id),
            (true, Check.Details) => Of(await service.CheckChannelForNewVideosWithDetailsAsync(id)),
            (false, Check.Details) => Of(await service.CheckPlaylistForNewVideosWithDetailsAsync(id)),
            (true, _) => Of(await service.CheckChannelForNewVideosStreamingAsync(id, _ => { })),
            _ => Of(await service.CheckPlaylistForNewVideosStreamingAsync(id, _ => { }))
        };
        return (videos.Select(v => v.Url.Split('=')[1]).ToArray(), string.Join('\n', output));

        System.Collections.Generic.IEnumerable<Video> Of(ChannelCheckResult result)
        {
            result.ErrorMessage.Should().BeNull();
            output.AddRange(result.ToolOutput);
            return result.NewVideos;
        }
    }
}
