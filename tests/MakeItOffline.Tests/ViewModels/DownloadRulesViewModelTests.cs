using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>Subscriptions → Rules (issue plan 02, story 9).</summary>
public sealed class DownloadRulesViewModelTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly DownloadRuleRepository _repository;
    private readonly Mock<IDownloadRuleRepository> _watched = new();
    private readonly DownloadRulesViewModel _viewModel;
    private readonly Channel _channel;

    public DownloadRulesViewModelTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _repository = new DownloadRuleRepository(factory);
        _watched.Setup(r => r.GetAllAsync()).Returns(() => _repository.GetAllAsync());
        _watched.Setup(r => r.AddAsync(It.IsAny<DownloadRule>())).Returns<DownloadRule>(r => _repository.AddAsync(r));
        _watched.Setup(r => r.UpdateAsync(It.IsAny<DownloadRule>())).Returns<DownloadRule>(r => _repository.UpdateAsync(r));
        _watched.Setup(r => r.DeleteAsync(It.IsAny<int>())).Returns<int>(id => _repository.DeleteAsync(id));

        _channel = new Channel { Name = "Seeded channel", Url = "https://www.youtube.com/@seeded", CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(_channel);
        for (var i = 1; i <= 12; i++)
        {
            _context.Videos.Add(new Video
            {
                Url = $"https://www.youtube.com/watch?v=rule{i:0000000}",
                Title = $"A seeded video {i:00}",
                Channel = i > 6 ? _channel : null,
                Duration = TimeSpan.FromMinutes(i),
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow.AddMinutes(-i)
            });
        }

        _context.SaveChanges();
        var service = new DownloadRuleService(_watched.Object, new Mock<IDownloadQueueManager>().Object);
        _viewModel = new DownloadRulesViewModel(service, new VideoRepository(factory), new ChannelRepository(factory), new PlaylistRepository(factory));
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private async Task<DownloadRule> AddRuleAsync(string name, int priority)
    {
        var rule = new DownloadRule { Name = name, Priority = priority, ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetConditions([new RuleCondition { Type = RuleConditionType.TitleContains, Value = name }]);
        return await _repository.AddAsync(rule);
    }

    [Fact]
    public async Task NothingLoads_UntilTheTabIsShown()
    {
        await AddRuleAsync("Seeded rule", 0);
        _watched.Verify(r => r.GetAllAsync(), Times.Never);

        await _viewModel.EnsureLoadedAsync();
        await _viewModel.EnsureLoadedAsync();

        _viewModel.Rules.Select(r => r.Name).Should().Equal("Seeded rule");
        _viewModel.Rules[0].Should().BeEquivalentTo(new { EffectText = "Download", ScopeText = "All channels and playlists", ConditionsText = "title contains 'Seeded rule'", MatchText = "No matches yet" });
        _viewModel.ScopeChoices.Should().ContainSingle(c => c.Label == "Channel: Seeded channel");
        _watched.Verify(r => r.GetAllAsync(), Times.Once);
    }

    [Theory]
    [InlineData(RuleConditionType.TitleContains)]
    [InlineData(RuleConditionType.UploaderMatches)]
    [InlineData(RuleConditionType.TitleMatchesRegex)]
    [InlineData(RuleConditionType.ResolutionMatches)]
    [InlineData(RuleConditionType.DurationRange)]
    [InlineData(RuleConditionType.UploadDateRange)]
    [InlineData(RuleConditionType.UploadedWithinDays)]
    [InlineData(RuleConditionType.ViewCountRange)]
    [InlineData(RuleConditionType.HasSubtitles)]
    [InlineData(RuleConditionType.FileSizeRange)]
    [InlineData(RuleConditionType.AgeLimitAbove)]
    public void EachConditionEditor_ShouldMakeAValidConditionAndOpenItAgain(RuleConditionType type)
    {
        var editor = new ConditionEditor
        {
            Type = DownloadRulesViewModel.AllConditionTypes.Single(t => t.Value == type),
            Text = type == RuleConditionType.TitleMatchesRegex ? @"^live\b" : "1080p",
            MinMinutes = 1,
            MaxMinutes = 10,
            StartDate = new DateTimeOffset(new DateTime(2026, 1, 1)),
            EndDate = new DateTimeOffset(new DateTime(2026, 6, 30)),
            Days = 30,
            MinViews = 1000,
            HasSubtitles = false,
            MaxMegabytes = 2048,
            Age = 17
        };

        var (condition, problem) = editor.ToCondition();

        problem.Should().BeNull();
        condition!.IsValid().Should().BeTrue();
        condition.Type.Should().Be(type);
        var again = ConditionEditor.From(condition).ToCondition().Condition!;
        again.Value.Should().Be(condition.Value, "it opens with what was saved");
        ConditionEditor.Describe(condition).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task AnInvalidRegex_ShouldBlockSaveWithAMessage()
    {
        await _viewModel.ShowAddRuleCommand.ExecuteAsync(null);
        _viewModel.RuleName = "Broken";
        _viewModel.ShowAdvancedConditions = true;
        _viewModel.Conditions[0].Type = DownloadRulesViewModel.AdvancedConditionTypes[0];
        _viewModel.Conditions[0].Text = "([unclosed";

        _viewModel.Conditions[0].HasRegexError.Should().BeTrue("it is checked as it is typed");
        await _viewModel.SaveRuleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().Be("Not a valid regular expression: ([unclosed");
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Add_ShouldSaveTheEffectConditionsAndScope()
    {
        await _viewModel.ShowAddRuleCommand.ExecuteAsync(null);
        _viewModel.RuleName = "No long ones here";
        _viewModel.SelectedEffect = DownloadRulesViewModel.Effects.Single(e => e.Value == RuleEffect.Skip);
        _viewModel.Conditions[0].Type = DownloadRulesViewModel.BasicConditionTypes.Single(t => t.Value == RuleConditionType.DurationRange);
        _viewModel.Conditions[0].MinMinutes = 60;
        _viewModel.ScopeChoices.Single().IsChosen = true;

        await _viewModel.SaveRuleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().BeEmpty();
        _viewModel.IsEditorOpen.Should().BeFalse();
        var saved = (await _repository.GetAllAsync()).Single();
        saved.GetActions().Effect.Should().Be(RuleEffect.Skip);
        saved.GetConditions().Select(c => c.Type).Should().Equal(RuleConditionType.DurationRange, RuleConditionType.ChannelIs);
        _viewModel.Rules.Single().Should().BeEquivalentTo(new { EffectText = "Skip", ScopeText = "Only Seeded channel", ConditionsText = "duration from 60 min" });

        _viewModel.ShowEditRuleCommand.Execute(_viewModel.Rules[0]);
        _viewModel.SelectedEffect.Value.Should().Be(RuleEffect.Skip);
        _viewModel.Conditions.Should().ContainSingle().Which.MinMinutes.Should().Be(60);
        _viewModel.ScopeChoices.Single().IsChosen.Should().BeTrue();
    }

    [Fact]
    public async Task Test_ShouldListTheMatchesAndWriteNothing()
    {
        await _viewModel.EnsureLoadedAsync();
        await _viewModel.ShowAddRuleCommand.ExecuteAsync(null);
        _viewModel.RuleName = "Video 1x";
        _viewModel.Conditions[0].Text = "video 1";

        await _viewModel.TestEditedRuleCommand.ExecuteAsync(null);

        _viewModel.TestMatches.Select(m => m.Text).Should().BeEquivalentTo("A seeded video 10", "A seeded video 11", "A seeded video 12");
        _viewModel.TestResult.Should().StartWith("Video 1x: 3 of 12 videos match and would skip.");
        (await _repository.GetAllAsync()).Should().BeEmpty("testing saves nothing");

        _viewModel.SelectedTestSource = _viewModel.TestSources.Single(s => s.Value == _channel.Id);
        await _viewModel.TestEditedRuleCommand.ExecuteAsync(null);
        _viewModel.TestResult.Should().StartWith("Video 1x: 3 of 6 videos match", "only the channel's videos are looked at");

        _viewModel.CloseTestResultCommand.Execute(null);
        _viewModel.HasTestResult.Should().BeFalse();
    }

    [Fact]
    public async Task Move_ShouldSwapAndSaveThePriorities()
    {
        await AddRuleAsync("First", 5);
        await AddRuleAsync("Second", 5);
        await AddRuleAsync("Third", 1);
        await _viewModel.EnsureLoadedAsync();
        _viewModel.Rules.Select(r => r.Name).Should().Equal("First", "Second", "Third");

        await _viewModel.MoveRuleUpCommand.ExecuteAsync(_viewModel.Rules[2]);

        _viewModel.Rules.Select(r => r.Name).Should().Equal("First", "Third", "Second");
        (await _repository.GetAllAsync()).OrderByDescending(r => r.Priority).Select(r => r.Name).Should().Equal("First", "Third", "Second");

        await _viewModel.MoveRuleDownCommand.ExecuteAsync(_viewModel.Rules[0]);
        _viewModel.Rules.Select(r => r.Name).Should().Equal("Third", "First", "Second");
    }

    [Fact]
    public async Task Delete_WithTheConfirmationTurnedOff_ShouldDeleteAtOnce()
    {
        await AddRuleAsync("Gone at once", 0);
        await _viewModel.EnsureLoadedAsync();
        _viewModel.GetSettings = () => new AppSettings { ConfirmBeforeDeleteRuleOrSchedule = false };

        await _viewModel.RequestDeleteRuleCommand.ExecuteAsync(_viewModel.Rules[0]);

        _viewModel.IsDeleteConfirmOpen.Should().BeFalse();
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAndToggle_ShouldAskAndSave()
    {
        await AddRuleAsync("Gone soon", 0);
        await _viewModel.EnsureLoadedAsync();

        await _viewModel.ToggleRuleCommand.ExecuteAsync(_viewModel.Rules[0]);
        (await _repository.GetAllAsync()).Single().IsEnabled.Should().BeFalse();

        _viewModel.RequestDeleteRuleCommand.Execute(_viewModel.Rules[0]);
        _viewModel.IsDeleteConfirmOpen.Should().BeTrue();
        _viewModel.CancelDeleteCommand.Execute(null);
        (await _repository.GetAllAsync()).Should().ContainSingle();

        _viewModel.RequestDeleteRuleCommand.Execute(_viewModel.Rules[0]);
        await _viewModel.ConfirmDeleteCommand.ExecuteAsync(null);
        (await _repository.GetAllAsync()).Should().BeEmpty();
        _viewModel.Rules.Should().BeEmpty();
    }
}
