using System;
using System.IO;
using System.Linq;
using System.Threading;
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
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "CheckStops", Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings;
    private string[] _ids = [];
    private string[] _errors = [];
    private readonly FakeYtDlpRunner _runner;

    public CheckStopsTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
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
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, _errors, new VideoData
            {
                Title = "List",
                Entries = _ids.Select(id => new VideoData { ID = id, Title = id.StartsWith("out", StringComparison.Ordinal) ? $"Trailer {id}" : $"Video {id}", Timestamp = id.StartsWith("old", StringComparison.Ordinal) ? new DateTime(2015, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null }).ToArray()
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheLimit_ShouldNotBeUsedWhileWholeListsAreRead(bool channel)
    {
        (_settings.StopCheckAfterKnownVideos, _settings.StopPlaylistCheckAfterKnownVideos) = (1, true);
        var id = await SeedAsync(channel, null, "dow00000001", "dow00000002", "new00000003");

        using (WholeListChecks.Begin())
        {
            var (found, output) = await CheckAsync(channel, Check.Streaming, id);
            found.Should().Equal("new00000003");
            output.Should().NotContain("known videos");
        }

        (await CheckAsync(channel, Check.Streaming, id)).Output.Should().Contain("Stopped after 1 known videos (setting)");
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

        leftOut!(new Video { Url = "u", Title = "Trailer" }, null).Should().BeFalse("the first rule that matches decides, as in a check");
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
        var outputs = YtDlpArgs.Values(options, "--output");
        foreach (var type in new[] { "infojson", "description" })
        {
            outputs.Should().Contain($"pl_{type}:{Path.Combine(folder, "%(title)s [%(id)s].%(ext)s")}");
            outputs.Should().Contain(type + ":", "a list with whole videos in it would write a file for each of them");
        }
        foreach (var option in new[] { "--no-simulate", "--skip-download", "--write-playlist-metafiles", "--write-info-json", "--write-description" })
            YtDlpArgs.Count(options, option).Should().Be(1, option);
        YtDlpArgs.Count(options, "--write-thumbnail").Should().Be(0, "Settings do not save thumbnails");
        Directory.Exists(folder).Should().BeTrue();
        if (check != Check.Background)
            output.Split('\n').First().Should().Contain("--write-playlist-metafiles", "the command shown is the one that runs");
    }

    [Fact]
    public async Task WritePlaylistMetafiles_ShouldUseTheNamesAndFoldersSetForItsTypes()
    {
        var blocked = Path.Combine(_folder, "a file");
        await File.WriteAllTextAsync(blocked, "in the way");
        var full = Path.Combine(_folder, "100% texts");
        _settings.Download.FileNames = new FileNameRules
        {
            TypeTemplates = new() { ["pl_infojson"] = "%(playlist_title)s.%(ext)s" },
            TypeFolders = new() { ["pl_infojson"] = "lists", ["pl_description"] = full, ["pl_thumbnail"] = Path.Combine(blocked, "sub") }
        };
        var id = await SeedAsync(false, new DownloadProfile { Name = "Files", WritePlaylistMetafiles = true }, "new00000001");
        var folder = Path.Combine(_folder, "Own folder");
        await _context.Playlists.ExecuteUpdateAsync(s => s.SetProperty(p => p.DownloadFolder, folder));

        (await CheckAsync(false, Check.Streaming, id)).Found.Should().Equal("new00000001");

        var options = _runner.FetchCalls.Single().Options!;
        YtDlpArgs.Values(options, "--output").Should().BeEquivalentTo(
            "pl_infojson:" + Path.Combine(folder, "lists", "%(playlist_title)s.%(ext)s"), "infojson:",
            "pl_description:" + Path.Combine(_folder, "100%% texts", "%(title)s [%(id)s].%(ext)s"), "description:");
        YtDlpArgs.Count(options, "--write-thumbnail").Should().Be(0, "its folder cannot be made, and yt-dlp would end without the list");
        Directory.Exists(full).Should().BeTrue();
    }

    // ===== No early stop before a check got through the list =====

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AfterACancelledCheck_TheNextOne_ShouldFindTheRest(bool channel, bool first)
    {
        (_settings.StopCheckAfterKnownVideos, _settings.StopPlaylistCheckAfterKnownVideos) = (3, true);
        var ids = Enumerable.Range(1, 20).Select(i => $"new{i:D8}").ToArray();
        var id = await SeedAsync(!first, channel, null, ids);

        var act = () => CancelAfterAsync(channel, id, "new00000010");
        await act.Should().ThrowAsync<OperationCanceledException>();
        (await _videos.GetTotalCountAsync()).Should().Be(10);

        (await CheckAsync(channel, Check.Streaming, id)).Found.Should().Equal(ids);
        (await CheckAsync(channel, Check.Streaming, id)).Found.Should().HaveCount(3, "that check got through the list");
    }

    [Theory]
    [InlineData(true, Check.Background)]
    [InlineData(true, Check.Details)]
    [InlineData(true, Check.Streaming)]
    [InlineData(false, Check.Background)]
    [InlineData(false, Check.Details)]
    [InlineData(false, Check.Streaming)]
    public async Task TheFirstCheck_ShouldReadPastKnownAndDownloadedVideos(bool channel, Check check)
    {
        (_settings.StopCheckAfterKnownVideos, _settings.StopPlaylistCheckAfterKnownVideos) = (2, true);
        var id = await SeedAsync(false, channel, new DownloadProfile { Name = "Stop", BreakOnExisting = true },
            ["dow00000001", "kno00000002", "kno00000003", "new00000004"]);

        (await CheckAsync(channel, check, id)).Found.Should().Equal("kno00000002", "kno00000003", "new00000004");
        (await CheckAsync(channel, check, id)).Found.Should().BeEmpty("the list was read once, so it stops at the first downloaded video");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheckThatDidNotGetThroughTheList_ShouldNotLetTheNextOneStop(bool channel)
    {
        (_settings.StopCheckAfterKnownVideos, _settings.StopPlaylistCheckAfterKnownVideos) = (2, true);
        var id = await SeedAsync(false, channel, null, ["new00000001", "new00000002"]);

        // The list broke off on the site
        _errors = ["ERROR: [youtube:tab] HTTP Error 503"];
        await CheckAsync(channel, Check.Streaming, id);
        _errors = [];
        _ids = ["new00000001", "new00000002", "new00000003", "new00000004"];

        (await CheckAsync(channel, Check.Streaming, id)).Found.Should().Equal(_ids);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatTheMostNewVideosOrARangeLeft_ShouldBeFoundByLaterChecks(bool channel)
    {
        (_settings.StopCheckAfterKnownVideos, _settings.StopPlaylistCheckAfterKnownVideos) = (2, true);
        var id = await SeedAsync(false, channel, null, ["new00000001", "new00000002", "new00000003", "new00000004", "new00000005"]);
        await SetRangeAsync(new PlaylistRange(null, null, 3));
        (await CheckAsync(channel, Check.Streaming, id)).Found.Should().HaveCount(3);
        await _context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, DownloadStatus.Complete));
        (await CheckAsync(channel, Check.Streaming, id)).Found.Should().Equal("new00000004", "new00000005");

        _ids = ["new00000001", "new00000002", "new00000003", "new00000004", "new00000005", "new00000006"];
        await SetRangeAsync(new PlaylistRange(null, 4, null));
        await CheckAsync(channel, Check.Streaming, id);
        await SetRangeAsync(PlaylistRange.None);
        (await CheckAsync(channel, Check.Streaming, id)).Found.Should().Contain("new00000006", "no check read this far yet");

        Task SetRangeAsync(PlaylistRange range) => channel ? _channels.SetPlaylistRangeAsync(id, range) : _playlists.SetPlaylistRangeAsync(id, range);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SavingTheSource_ShouldNotChangeWhatWasRead(bool channel)
    {
        var id = await SeedAsync(false, channel, null, ["new00000001"]);
        object stale = channel ? (await _channels.GetByIdAsync(id))! : (await _playlists.GetByIdAsync(id))!;
        await CheckAsync(channel, Check.Streaming, id);

        if (stale is Channel c)
            await _channels.UpdateAsync(c);
        else
            await _playlists.UpdateAsync((Playlist)stale);

        (channel ? (await _channels.GetByIdAsync(id))!.ReadList : (await _playlists.GetByIdAsync(id))!.ReadList).Should().NotBeNullOrEmpty();
    }

    // ===== Lists that give a day but no upload date =====

    [Theory]
    [InlineData(true, RuleConditionType.UploadDateRange, "{\"EndDate\":\"2020-01-01T00:00:00\"}")]
    [InlineData(false, RuleConditionType.UploadDateRange, "{\"EndDate\":\"2020-01-01T00:00:00\"}")]
    [InlineData(true, RuleConditionType.UploadedWithinDays, "100000")]
    public async Task ADateRule_ShouldUseTheDayTheListGives(bool channel, RuleConditionType type, string value)
    {
        await AddRuleAsync(condition: new RuleCondition { Type = type, Value = value });
        var id = await SeedAsync(channel, new DownloadProfile { Name = "Stop", BreakOnReject = true }, "new00000001", "old00000002", "new00000003");

        (await CheckAsync(channel, Check.Streaming, id)).Found.Should().Equal("new00000001", "old00000002");

        (await _context.Videos.AsNoTracking().SingleAsync(v => v.Url.EndsWith("old00000002"))).UploadDate.Should().BeNull("the day is about right only");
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

    private async Task AddRuleAsync(RuleEffect effect = RuleEffect.Skip, int priority = 1, RuleCondition? condition = null)
    {
        var rule = new DownloadRule { Name = $"Trailers {effect}", IsEnabled = true, Priority = priority, ConditionsJson = "[]", ActionsJson = "{}", CreatedAt = DateTime.UtcNow };
        rule.SetConditions([condition ?? new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Trailer" }]);
        rule.SetActions(new RuleAction { Effect = effect });
        _context.Add(rule);
        await _context.SaveChangesAsync();
    }

    /// <summary>A channel or playlist whose list an earlier check got through.</summary>
    private Task<int> SeedAsync(bool channel, DownloadProfile? profile, params string[] ids) => SeedAsync(true, channel, profile, ids);

    private async Task<int> SeedAsync(bool read, bool channel, DownloadProfile? profile, string[] ids)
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
            ? new Channel { Url = "https://www.youtube.com/@stops", Name = "Stops", IsSubscribed = true, WholeListRead = true, DownloadProfile = profile, LastChecked = read ? DateTime.UtcNow : null, ReadList = read ? null : string.Empty, CreatedAt = DateTime.UtcNow }
            : new Playlist { Url = "https://www.youtube.com/playlist?list=stops", Name = "Stops", IsSubscribed = true, WholeListRead = true, DownloadProfile = profile, LastChecked = read ? DateTime.UtcNow : null, ReadList = read ? null : string.Empty, CreatedAt = DateTime.UtcNow };
        _context.Add(source);
        await _context.SaveChangesAsync();
        return source is Channel c ? c.Id : ((Playlist)source).Id;
    }

    private SubscriptionService Service() =>
        new(_channels, _playlists, _videos, _settings, _runner, ruleRepository: new DownloadRuleRepository(_factory));

    /// <summary>A check cancelled once it has read <paramref name="lastId"/>, as the Cancel button does.</summary>
    private async Task CancelAfterAsync(bool channel, int id, string lastId)
    {
        using var cancel = new CancellationTokenSource();
        void Output(string line)
        {
            if (line.Contains(lastId, StringComparison.Ordinal))
                cancel.Cancel();
        }

        if (channel)
            await Service().CheckChannelForNewVideosStreamingAsync(id, Output, cancel.Token);
        else
            await Service().CheckPlaylistForNewVideosStreamingAsync(id, Output, cancel.Token);
    }

    private async Task<(string[] Found, string Output)> CheckAsync(bool channel, Check check, int id)
    {
        var service = Service();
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
