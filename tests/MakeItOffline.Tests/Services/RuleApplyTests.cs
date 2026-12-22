using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Rules skip or download the videos a check found (issue plan 02, story 8).</summary>
public sealed class RuleApplyTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly DownloadRuleRepository _repository;
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly DownloadRuleService _service;

    public RuleApplyTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _repository = new DownloadRuleRepository(new TestDbContextFactory(options));
        _service = new DownloadRuleService(_repository, _queue.Object) { UtcNow = () => Now };
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private async Task<DownloadRule> AddRuleAsync(string name, RuleEffect effect, int priority, params RuleCondition[] conditions)
    {
        var rule = new DownloadRule { Name = name, Priority = priority, ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetConditions(conditions.ToList());
        rule.SetActions(new RuleAction { Effect = effect });
        return await _repository.AddAsync(rule);
    }

    private static RuleCondition Title(string text) => new() { Type = RuleConditionType.TitleContains, Value = text };

    private static RuleCondition Scope(int[] channels, int[]? playlists = null) => new()
    {
        Type = RuleConditionType.ChannelIs,
        Value = JsonSerializer.Serialize(new RuleScope { ChannelIds = channels.ToList(), PlaylistIds = (playlists ?? []).ToList() })
    };

    private static Video Video(string title, DateTime? uploaded = null, int? channelId = null) =>
        new() { Url = $"https://www.youtube.com/watch?v={title.Replace(" ", "")}", Title = title, UploadDate = uploaded, ChannelId = channelId };

    [Fact]
    public async Task FileSizeAndAge_ShouldSkipBigOrAdultVideos_AndSayWhenTheyAreUnknown()
    {
        await AddRuleAsync("Not over 1 GB", RuleEffect.Skip, 0,
            new RuleCondition { Type = RuleConditionType.FileSizeRange, Value = JsonSerializer.Serialize(new FileSizeRange { MinMegabytes = 1024 }) });
        await AddRuleAsync("Not for adults", RuleEffect.Skip, 1,
            new RuleCondition { Type = RuleConditionType.AgeLimitAbove, Value = "17" });
        var big = Video("Big");
        big.ExpectedFileSizeBytes = 2L * 1024 * 1024 * 1024;
        var small = Video("Small");
        small.ExpectedFileSizeBytes = 10L * 1024 * 1024;
        small.AgeLimit = 0;
        var adult = Video("Adult");
        adult.ExpectedFileSizeBytes = 10L * 1024 * 1024;
        adult.AgeLimit = 18;
        var unknown = Video("Unknown");

        var outcome = await _service.ApplyToFoundVideosAsync([big, small, adult, unknown], 1, null);

        outcome.Skipped.Select(m => (m.Video.Title, m.Rule.Name)).Should().Equal(("Big", "Not over 1 GB"), ("Adult", "Not for adults"));
        outcome.Unmatched.Select(v => v.Title).Should().Equal("Small", "Unknown");
        outcome.Notes.Should().Contain("Rule 'Not over 1 GB': file size unknown, not applied");
    }

    [Fact]
    public void AgeLimitAbove_ShouldMatchOnlyAgeLimitsOverTheAge()
    {
        var teen = Video("Teen");
        teen.AgeLimit = 13;
        RuleEvaluator.AgeLimitIsAbove("17", teen).Should().BeFalse();
        RuleEvaluator.AgeLimitIsAbove("13", teen).Should().BeFalse();
        RuleEvaluator.AgeLimitIsAbove("12", teen).Should().BeTrue();
        RuleEvaluator.AgeLimitIsAbove("17", Video("No limit given")).Should().BeNull("an unknown age limit is never guessed");
    }

    [Fact]
    public void FileSize_ShouldUseTheDownloadedFileFirst()
    {
        var video = Video("Done");
        video.FileSizeBytes = 500L * 1024 * 1024;
        video.ExpectedFileSizeBytes = 5000L * 1024 * 1024;
        var range = JsonSerializer.Serialize(new FileSizeRange { MaxMegabytes = 1000 });

        RuleEvaluator.MatchesFileSize(range, video).Should().BeTrue();
    }

    [Fact]
    public async Task Skip_ShouldRemoveAndDownload_ShouldReturnForQueueing()
    {
        await AddRuleAsync("No shorts", RuleEffect.Skip, 0, Title("#shorts"));
        await AddRuleAsync("Tutorials", RuleEffect.Download, 0, Title("tutorial"));
        var videos = new[] { Video("Cat #shorts"), Video("Rust tutorial"), Video("Talk") };

        var outcome = await _service.ApplyToFoundVideosAsync(videos, 1, null);

        outcome.Skipped.Should().ContainSingle(m => m.Video.Title == "Cat #shorts" && m.Rule.Name == "No shorts");
        outcome.ToDownload.Should().ContainSingle(m => m.Video.Title == "Rust tutorial");
        outcome.Unmatched.Select(v => v.Title).Should().Equal("Talk");
        outcome.Notes.Should().Contain("Skipped by rule 'No shorts': Cat #shorts").And.Contain("Queued by rule 'Tutorials': Rust tutorial");
        outcome.Summary.Should().Be("1 skipped, 1 queued by rules");
        _queue.VerifyNoOtherCalls();
        (await _repository.GetAllAsync()).Should().OnlyContain(r => r.MatchCount == 1 && r.LastMatchedAt != null);
    }

    [Fact]
    public async Task HighestPriorityFirst_AndTheFirstMatchWins()
    {
        await AddRuleAsync("Download talks", RuleEffect.Download, 1, Title("talk"));
        await AddRuleAsync("Skip long titles", RuleEffect.Skip, 5, Title("very"));

        var outcome = await _service.ApplyToFoundVideosAsync([Video("A very good talk")], 1, null);

        outcome.Skipped.Should().ContainSingle().Which.Rule.Name.Should().Be("Skip long titles");
        outcome.ToDownload.Should().BeEmpty();
        (await _repository.GetAllAsync()).Single(r => r.Name == "Download talks").MatchCount.Should().Be(0);
    }

    [Fact]
    public async Task ChannelIs_ShouldLimitTheRuleToItsChannelsAndPlaylists()
    {
        await AddRuleAsync("Only here", RuleEffect.Skip, 0, Scope([7], [3]), Title("live"));

        (await _service.ApplyToFoundVideosAsync([Video("live replay")], 7, null)).Skipped.Should().ContainSingle();
        (await _service.ApplyToFoundVideosAsync([Video("live replay")], 8, null)).Skipped.Should().BeEmpty();
        (await _service.ApplyToFoundVideosAsync([Video("live replay")], null, 3)).Skipped.Should().ContainSingle("the playlist is in scope");
        (await _service.ApplyToFoundVideosAsync([Video("live replay", channelId: 7)], null, null)).Skipped.Should().ContainSingle("background checks use the video's channel");
    }

    [Fact]
    public async Task MissingData_ShouldNotMatchAndShouldBeReported()
    {
        await AddRuleAsync("Recent only", RuleEffect.Skip, 0, new RuleCondition { Type = RuleConditionType.UploadedWithinDays, Value = "7" });

        var outcome = await _service.ApplyToFoundVideosAsync([Video("No date one"), Video("No date two")], 1, null);

        outcome.Skipped.Should().BeEmpty("unknown data never skips silently");
        outcome.Unmatched.Should().HaveCount(2);
        outcome.Notes.Should().Equal("Rule 'Recent only': upload date unknown for 2 videos, not applied");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public void UploadedWithinDays_AtTheEdges(int daysAgo, bool matches)
    {
        var rule = new DownloadRule { Name = "Week", ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetConditions([new RuleCondition { Type = RuleConditionType.UploadedWithinDays, Value = "7" }]);

        RuleEvaluator.Evaluate(rule, Video("x", Now.Date.AddDays(-daysAgo).AddHours(23)), new RuleContext(null, null, Now, true))
            .Should().Be(new RuleResult(matches, null));
    }

    [Fact]
    public void AnOldRuleWithoutAnEffect_ShouldDownload()
    {
        var rule = new DownloadRule { Name = "Old", ConditionsJson = "[]", ActionsJson = "{\"DownloadProfileId\":null,\"DestinationFolderId\":4,\"TagIdsJson\":\"[1]\",\"Priority\":1}" };

        rule.GetActions().Effect.Should().Be(RuleEffect.Download);
        rule.GetActions().Priority.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadPriority.Normal);
    }

    [Fact]
    public void NewConditions_ShouldBeValidatedAndAnyShouldStillMatchWithUnknownData()
    {
        new RuleCondition { Type = RuleConditionType.UploadedWithinDays, Value = "0" }.IsValid().Should().BeFalse();
        new RuleCondition { Type = RuleConditionType.UploadedWithinDays, Value = "30" }.IsValid().Should().BeTrue();
        Scope([1]).IsValid().Should().BeTrue();
        new RuleCondition { Type = RuleConditionType.ChannelIs, Value = "{}" }.IsValid().Should().BeFalse();

        var rule = new DownloadRule { Name = "Any", LogicOperator = RuleLogicOperator.Any, ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetConditions([new RuleCondition { Type = RuleConditionType.ViewCountRange, Value = "{\"MinViews\":5}" }, Title("talk")]);
        RuleEvaluator.Evaluate(rule, Video("A talk"), new RuleContext(1, null, Now, true)).Should().Be(new RuleResult(true, null));
        RuleEvaluator.Evaluate(rule, Video("Music"), new RuleContext(1, null, Now, true)).Should().Be(new RuleResult(false, "view count"));
    }

    [Fact]
    public void Evaluation_ShouldMatchEveryVideo()
    {
        var rule = new DownloadRule { Name = "Regex", ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetConditions([new RuleCondition { Type = RuleConditionType.TitleMatchesRegex, Value = @"^(live|stream)\b.*replay$" }]);
        var context = new RuleContext(1, null, Now, true);
        var videos = Enumerable.Range(0, 2000).Select(i => Video($"live number {i} replay")).ToList();

        // How fast is measured in Performance/UnitTimingTests, which CI does not run
        videos.Should().OnlyContain(v => RuleEvaluator.Evaluate(rule, v, context).Matches);
    }

    [Fact]
    public async Task AutoDownload_ShouldSkipBySkipRulesAndQueueDownloadMatchesWithoutAutoDownload()
    {
        await AddRuleAsync("No shorts", RuleEffect.Skip, 0, Title("#shorts"));
        await AddRuleAsync("Tutorials", RuleEffect.Download, 0, Title("tutorial"));
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.GetChannelByIdAsync(1)).ReturnsAsync(new Channel { Id = 1, Name = "Auto", Url = "u", IsSubscribed = true, AutoDownload = true, VpnRoute = "West" });
        subscriptions.Setup(s => s.GetChannelByIdAsync(2)).ReturnsAsync(new Channel { Id = 2, Name = "Manual", Url = "v", IsSubscribed = true, AutoDownload = false, VpnRoute = "East" });
        var auto = new AutoDownloadService(subscriptions.Object, _queue.Object, new Mock<IPlaylistRepository>().Object, _service);

        var queued = await auto.QueueVideosForAutoDownloadAsync(
        [
            Video("Auto #shorts", channelId: 1), Video("Auto talk", channelId: 1), Video("Manual tutorial", channelId: 2), Video("Manual talk", channelId: 2)
        ]);

        queued.Should().Be(2);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=Autotalk", MakeItOffline.Avalonia.Models.DownloadPriority.Normal, "West"), Times.Once);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=Manualtutorial", MakeItOffline.Avalonia.Models.DownloadPriority.Normal, "East"), Times.Once);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=Auto#shorts", It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()), Times.Never);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=Manualtalk", It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task AutoDownload_ShouldUseRulesForAPlaylistAndLeaveStreamsToTheWatcher_AndCountEachMatchOnce()
    {
        var rule = await AddRuleAsync("From my playlist", RuleEffect.Download, 0, Scope([], [7]));
        var inPlaylist = Video("In playlist");
        var elsewhere = Video("Elsewhere");
        var stream = Video("Stream");
        (inPlaylist.Id, elsewhere.Id, stream.Id) = (1, 2, 3);
        stream.LiveStatus = VideoLiveStatus.Upcoming;
        stream.IsWaitingLivestream.Should().BeTrue();
        var playlists = new Mock<IPlaylistRepository>();
        playlists.Setup(p => p.GetPlaylistIdsOfVideosAsync(It.IsAny<IReadOnlyCollection<int>>()))
            .ReturnsAsync(new Dictionary<int, IReadOnlyCollection<int>> { [1] = [4, 7], [2] = [4], [3] = [7] });
        var auto = new AutoDownloadService(new Mock<ISubscriptionService>().Object, _queue.Object, playlists.Object, _service);

        var queued = await auto.QueueVideosForAutoDownloadAsync([inPlaylist, elsewhere, stream]);

        queued.Should().Be(1);
        _queue.Verify(q => q.AddToQueueAsync(inPlaylist.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()), Times.Once);
        _queue.Invocations.Should().ContainSingle();
        _context.ChangeTracker.Clear();
        (await _context.DownloadRules.SingleAsync(r => r.Id == rule.Id)).MatchCount.Should().Be(2, "the video and the stream each matched once");
    }

    [Fact]
    public async Task AutoDownload_WithALimit_ShouldQueueOneBatch()
    {
        await AddRuleAsync("Tutorials", RuleEffect.Download, 0, Title("tutorial"));
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.GetChannelByIdAsync(1)).ReturnsAsync(new Channel { Id = 1, Name = "Auto", Url = "u", IsSubscribed = true, AutoDownload = true });
        IReadOnlyList<PendingDownload>? batch = null;
        BatchLimits? used = null;
        _queue.Setup(q => q.AddBatchToQueueAsync(It.IsAny<IReadOnlyList<PendingDownload>>(), It.IsAny<BatchLimits>()))
            .Callback((IReadOnlyList<PendingDownload> items, BatchLimits limits) => (batch, used) = (items, limits))
            .ReturnsAsync((IReadOnlyList<PendingDownload> items, BatchLimits limits) => new DownloadBatch(limits, Now) { Queued = items.Count });
        var auto = new AutoDownloadService(subscriptions.Object, _queue.Object, new Mock<IPlaylistRepository>().Object, _service,
            new AppSettings { BatchStopAfterVideos = 5 });

        var queued = await auto.QueueVideosForAutoDownloadAsync([Video("A tutorial"), Video("Talk", channelId: 1), Video("Other")]);

        queued.Should().Be(2);
        batch!.Select(b => b.Url).Should().Equal("https://www.youtube.com/watch?v=Atutorial", "https://www.youtube.com/watch?v=Talk");
        used!.MaxVideos.Should().Be(5);
    }
}
